using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Engine.Simulation;

namespace Engine.Persistence;

/// <param name="Game">The loaded game; null when anything is wrong.</param>
/// <param name="Issues">Everything that is wrong.</param>
public sealed record LoadResult<TGame>(TGame? Game, IReadOnlyList<PersistenceIssue> Issues)
    where TGame : class;

/// <summary>Loads a save into a newly composed game.</summary>
public static class SavedGame
{
    /// <summary>
    /// Composes a new game and puts the saved state into it. No command is replayed, no removal hook runs and
    /// observers see nothing. On any issue the new game is dropped; nothing else was touched.
    /// </summary>
    /// <param name="compose">Registers stores, queues and systems and creates no entity.</param>
    public static LoadResult<TGame> Load<TGame>(string path, Func<TGame> compose)
        where TGame : class, IPersistentGame
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(compose);
        List<PersistenceIssue> issues = [];
        var content = SaveContent.Read(path, issues);
        if (content is null)
        {
            return new(null, issues);
        }

        var game = compose();
        var world = game.Clock.World;
        if (world.EntityCount != 0 || game.Clock.Now != SimulationInstant.Zero ||
            world.Stores.Any(s => s.Shape.Kind is StoreKind.Relationship or StoreKind.Request && !s.IsEmpty))
        {
            issues.Add(new("world.populated", "Composing must not create state; a new game populates after it."));
            return new(null, issues);
        }

        var composition = Composition.Build(game, issues);
        if (issues.Count == 0)
        {
            new Loader(content, composition, issues).Run(game);
        }

        return new(issues.Count == 0 ? game : null, issues);
    }
}

/// <summary>One load: identities first, then every row, translated by name.</summary>
internal sealed class Loader
{
    private readonly SaveContent _content;
    private readonly Composition _composition;
    private readonly List<PersistenceIssue> _issues;
    private readonly HashSet<(string Code, string? Store, string? Name)> _reported = [];
    private readonly Dictionary<SavedStore, Part> _matches = [];

    // The entity table as saved, by index.
    private (uint Generation, uint Issued, bool Alive)[] _saved = [];
    private EntityId[] _live = [];
    private readonly Dictionary<(int Index, uint Generation), EntityId> _dead = [];

    private readonly Dictionary<(int Queue, int Slot), uint> _issuedSlots = [];
    private readonly Dictionary<(int Queue, int Slot), (uint Generation, RequestHandle Handle)> _requests = [];
    private readonly Dictionary<(int Queue, int Slot, uint Generation), RequestHandle> _deadRequests = [];

    // Runs that ended in a graph that has changed since: their records are not loaded.
    private readonly List<(GraphEntry Graph, int Entity)> _ended = [];
    private readonly HashSet<(Store Store, int Entity)> _dropped = [];
    private readonly HashSet<(string Group, int Entity)> _endedActors = [];

    private Frame _frame = null!;

    public Loader(SaveContent content, Composition composition, List<PersistenceIssue> issues)
    {
        _content = content;
        _composition = composition;
        _issues = issues;
    }

    private SaveDeclaration Save => _composition.Save;

    public void Run(IPersistentGame game)
    {
        CompareMaps();
        var periodic = ReadPeriodic();
        ReadEntities();
        Match();
        FindEndedRuns();
        CheckStores();

        var clock = _composition.Clock;
        var world = _composition.World;
        clock.RestoreClock(_content.Now);
        foreach (var source in clock.Sources)
        {
            if (source is PeriodicSystem system)
            {
                if (periodic.TryGetValue(system.Name, out var saved))
                {
                    system.Restore(saved.Next, saved.Last, saved.Exhausted);
                }
                else
                {
                    system.Join(_content.Now);
                }
            }
        }

        var silenced = world.Silence();
        try
        {
            clock.Setup(context =>
            {
                _frame = context.Frame;

                // The undo record of this scope is as large as the state; its frame is not kept.
                _frame.Discard = true;
                Identities();
                Rows();
                return _issues.Count == 0 ? 0 : throw new Refused();
            });
        }
        catch (Refused)
        {
            return;
        }
        catch (SimulationException exception)
        {
            // An invariant, or content that contradicts itself.
            Report("state.invalid", exception.Message);
            return;
        }
        finally
        {
            world.Resume(silenced);
        }

        Finish(game);
    }

    private sealed class Refused : Exception;

    private void Report(string code, string message, string? store = null, string? name = null)
    {
        if (_reported.Add((code, store, name ?? (store is null ? message : null))))
        {
            _issues.Add(new(code, message, store, name));
        }
    }

    private void Damaged(string message, string? store = null) => Report("file.damaged", message, store);

    private void CompareMaps()
    {
        var saved = _content.Meta.Keys.Where(k => k.StartsWith("map:", StringComparison.Ordinal)).Select(k => k[4..]);
        foreach (var name in saved.Union(Save.Maps.Keys, StringComparer.Ordinal).ToArray())
        {
            var was = _content.Meta.GetValueOrDefault("map:" + name) as string;
            if (was != Save.Maps.GetValueOrDefault(name))
            {
                Report("content.map", $"The map '{name}' is not the one of the save.", name: name);
            }
        }
    }

    private Dictionary<string, (SimulationInstant Next, SimulationInstant Last, bool Exhausted)> ReadPeriodic()
    {
        var result = new Dictionary<string, (SimulationInstant, SimulationInstant, bool)>(StringComparer.Ordinal);
        ReadOnlySpan<byte> data = _content.Periodic;
        var count = BinaryPrimitives.ReadInt32LittleEndian(data);
        data = data[4..];
        for (var i = 0; i < count; i++)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(data);
            var name = Encoding.UTF8.GetString(data.Slice(4, length));
            data = data[(4 + length)..];
            result[name] = (
                new(BinaryPrimitives.ReadInt64LittleEndian(data)),
                new(BinaryPrimitives.ReadInt64LittleEndian(data[8..])),
                data[16] != 0);
            data = data[17..];
        }

        return result;
    }

    private void ReadEntities()
    {
        var table = _content.Stores.Values.FirstOrDefault(s => s.Name == Format.Entities);
        if (table is null)
        {
            Damaged("The entity table is missing.");
            return;
        }

        var rows = new List<(int Index, uint Generation, uint Issued, bool Alive)>();
        foreach (var (_, data) in table.Blocks)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(data);
            for (var i = 0; i < count; i++)
            {
                var row = data.AsSpan(4 + (i * 13), 13);
                rows.Add((
                    BinaryPrimitives.ReadInt32LittleEndian(row),
                    BinaryPrimitives.ReadUInt32LittleEndian(row[4..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(row[8..]),
                    row[12] != 0));
            }
        }

        _saved = new (uint, uint, bool)[rows.Count == 0 ? 0 : rows.Max(r => r.Index) + 1];
        foreach (var row in rows)
        {
            _saved[row.Index] = (row.Generation, row.Issued, row.Alive);
        }

        _live = new EntityId[_saved.Length];
    }

    private void Match()
    {
        var byName = _composition.Parts.Where(p => p.Store is not null && !p.Scratch).ToDictionary(p => p.Name, StringComparer.Ordinal);
        foreach (var saved in _content.Stores.Values)
        {
            if (byName.TryGetValue(saved.Name, out var part) && part.Shape.Kind == saved.Kind &&
                Format.Compatible(saved.Layout, part.Layout))
            {
                _matches.Add(saved, part);
            }
        }
    }

    // What the save uses has to exist with the same fields.
    private void CheckStores()
    {
        foreach (var saved in _content.Stores.Values)
        {
            if (saved.Name == Format.Entities || _matches.ContainsKey(saved) || saved.Rows == 0 || AllOfEndedRuns(saved))
            {
                continue;
            }

            if (_composition.Parts.Any(p => p.Name == saved.Name && !p.Scratch))
            {
                Report("content.layout", $"The fields of '{saved.Name}' have changed.", saved.Name);
            }
            else
            {
                Report("content.store", $"The save uses the store '{saved.Name}', which does not exist.", saved.Name);
            }
        }
    }

    private bool AllOfEndedRuns(SavedStore saved)
    {
        if (saved.Kind != StoreKind.Component || _endedActors.Count == 0)
        {
            return false;
        }

        foreach (var (_, data) in saved.Blocks)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(data);
            for (var i = 0; i < count; i++)
            {
                var index = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4 + (i * saved.RowSize)));
                if (!_endedActors.Any(e => e.Entity == index && saved.Name.StartsWith(e.Group + ".", StringComparison.Ordinal)))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private void FindEndedRuns()
    {
        foreach (var roots in Save.Graphs.GroupBy(g => g.Roots))
        {
            var match = _matches.FirstOrDefault(m => m.Value.Store == roots.Key);
            if (match.Key is null)
            {
                continue;
            }

            var reference = Save.StoreReferences[roots.Key].First(r => r.Field == "Activity");
            var current = Save.Lists[reference.List];
            var status = roots.Key.Leaves.First(f => f.Name == "Status");
            var group = reference.List["activity.".Length..];
            if (!_content.Lists.TryGetValue(reference.List, out var savedActivities))
            {
                continue;
            }

            foreach (var (_, data) in match.Key.Blocks)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(data);
                for (var i = 0; i < count; i++)
                {
                    var row = data.AsSpan(4 + (i * match.Key.RowSize), match.Key.RowSize);
                    var entity = BinaryPrimitives.ReadInt32LittleEndian(row);
                    var number = BinaryPrimitives.ReadInt32LittleEndian(row[(4 + EncodedOffset(match.Value.Shape.Parts[0], reference.Offset))..]);
                    if (!savedActivities.TryGetValue(number - current.First, out var activity) &&
                        !savedActivities.TryGetValue(number, out activity))
                    {
                        continue;
                    }

                    var index = IndexOf(current.Names, activity.Name);
                    var graph = roots.FirstOrDefault(g => g.Number == current.First + index);
                    if (index < 0 || graph is null || SameGraph(graph))
                    {
                        continue;
                    }

                    var state = BinaryPrimitives.ReadInt32LittleEndian(row[(4 + EncodedOffset(match.Value.Shape.Parts[0], status.Offset))..]);
                    if (graph.InProgress(state))
                    {
                        Report(
                            "content.graph",
                            $"The activity '{activity.Name}' of '{group}' has changed and an actor is in the middle of it.",
                            match.Key.Name,
                            activity.Name);
                        continue;
                    }

                    _ended.Add((graph, entity));
                    _endedActors.Add((group, entity));
                    foreach (var store in graph.Branches.Concat(graph.GroupSlots))
                    {
                        _dropped.Add((store, entity));
                    }
                }
            }
        }
    }

    private bool SameGraph(GraphEntry graph) =>
        _content.Lists.TryGetValue(graph.List, out var saved) &&
        saved.OrderBy(e => e.Key).Select(e => e.Value.Name).SequenceEqual(Save.Lists[graph.List].Names, StringComparer.Ordinal);

    private static int EncodedOffset(RowPart part, int offset)
    {
        var at = 0;
        foreach (var field in part.Fields)
        {
            if (field.Offset == offset)
            {
                return at;
            }

            at += Format.EncodedSize(field);
        }

        throw new InvalidOperationException("The field is not in the layout.");
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (names[i] == name)
            {
                return i;
            }
        }

        return -1;
    }

    // Everything that can be referred to, before any value is written.
    private void Identities()
    {
        for (var index = 0; index < _saved.Length; index++)
        {
            if (_saved[index].Alive)
            {
                _live[index] = _frame.CreateEntity();
            }
        }

        foreach (var saved in _content.Stores.Values.Where(s => s.Kind == StoreKind.Request).OrderBy(s => s.Id))
        {
            _matches.TryGetValue(saved, out var part);
            foreach (var (_, data) in saved.Blocks)
            {
                var count = BinaryPrimitives.ReadInt32LittleEndian(data);
                for (var i = 0; i < count; i++)
                {
                    var row = data.AsSpan(4 + (i * saved.RowSize));
                    var slot = BinaryPrimitives.ReadInt32LittleEndian(row);
                    var generation = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
                    _issuedSlots[(saved.Id, slot)] = generation;
                    if (part is not null && BinaryPrimitives.ReadInt64LittleEndian(row[8..]) >= 0)
                    {
                        _requests[(saved.Id, slot)] = (generation, part.Store!.RestoreSlot(live: true));
                    }
                }
            }
        }
    }

    private void Rows()
    {
        var restored = _matches.OrderBy(m => m.Value.Id).ToArray();
        foreach (var (saved, part) in restored)
        {
            var translation = new Translation(this, part);
            foreach (var (block, data) in saved.Blocks)
            {
                Block(saved, part, translation, block, data);
            }
        }

        // The records a changed graph attaches, with default values.
        foreach (var (graph, entity) in _ended)
        {
            var actor = _live[entity];
            foreach (var store in graph.Branches.Take(graph.BranchCount).Concat(graph.Slots))
            {
                if (!actor.IsNone && !store.Has(actor.Index))
                {
                    store.RestoreRow(_frame, actor, actor.Index, 0, new byte[store.Shape.Parts[0].Size]);
                }
            }
        }
    }

    private void Block(SavedStore saved, Part part, Translation translation, int block, byte[] data)
    {
        var store = part.Store!;
        var shape = part.Shape;
        var count = BinaryPrimitives.ReadInt32LittleEndian(data);
        var at = 4;
        for (var row = 0; row < count; row++)
        {
            var head = data.AsSpan(at, shape.HeaderSize);
            at += shape.HeaderSize;
            var owner = default(EntityId);
            var key = 0;
            long extra = 0;
            var items = 1;
            var skip = false;
            switch (shape.Kind)
            {
                case StoreKind.Component or StoreKind.Sequence:
                    var entity = BinaryPrimitives.ReadInt32LittleEndian(head);
                    if ((uint)entity >= (uint)_saved.Length || !_saved[entity].Alive)
                    {
                        Damaged($"'{saved.Name}' has a row of an entity that does not exist.", saved.Name);
                        return;
                    }

                    owner = _live[entity];
                    key = owner.Index;
                    skip = _dropped.Contains((store, entity));
                    if (shape.Kind == StoreKind.Sequence)
                    {
                        extra = head[4];
                        items = BinaryPrimitives.ReadInt32LittleEndian(head[5..]);
                    }

                    break;
                case StoreKind.Dense:
                    key = (block << saved.Shift) + row;
                    if (key >= store.KeyCapacity)
                    {
                        Report("content.layout", $"The size of '{saved.Name}' has changed.", saved.Name);
                        return;
                    }

                    break;
                case StoreKind.Request:
                    extra = BinaryPrimitives.ReadInt64LittleEndian(head[8..]);
                    skip = extra < 0;
                    key = skip ? 0 : _requests[(saved.Id, BinaryPrimitives.ReadInt32LittleEndian(head))].Handle.Slot;
                    break;
            }

            var encoded = items * shape.Parts.Sum(Format.EncodedSize);
            if (!skip)
            {
                var raw = translation.Decode(data.AsSpan(at, encoded), items);
                if (_issues.Count == 0)
                {
                    store.RestoreRow(_frame, owner, key, extra, raw);
                }
            }

            at += encoded;
        }
    }

    private void Finish(IPersistentGame game)
    {
        var clock = _composition.Clock;
        var world = _composition.World;
        var read = AccessSet.Of([.. world.Stores.Select(Access.Read)]);
        var operation = Operation.Define<Action<SimContext>, bool>("persistence.after-load", read, static (context, body) =>
        {
            body(context);
            return true;
        });

        foreach (var check in Save.Checks)
        {
            clock.Execute(operation, context =>
            {
                foreach (var finding in check(context))
                {
                    Report("state.invalid", finding);
                }
            });
        }

        if (_issues.Count != 0)
        {
            return;
        }

        // Nothing can be written while the game refills its lists.
        clock.Persist(() => clock.IsHeld = true);
        try
        {
            clock.Execute(operation, game.AfterLoad);
        }
        finally
        {
            clock.Persist(() => clock.IsHeld = false);
        }
    }

    private EntityId Entity(int index, uint generation, string store)
    {
        if (generation == 0)
        {
            return default;
        }

        if ((uint)index < (uint)_saved.Length)
        {
            var saved = _saved[index];
            if (saved.Alive && saved.Generation == generation)
            {
                return _live[index];
            }

            if (generation <= saved.Issued)
            {
                if (!_dead.TryGetValue((index, generation), out var dead))
                {
                    _dead.Add((index, generation), dead = _frame.CreateRetired());
                }

                return dead;
            }
        }

        Damaged($"'{store}' refers to an entity that never existed.", store);
        return default;
    }

    private RequestHandle Handle(int slot, uint generation, int queue, string store)
    {
        if (generation == 0)
        {
            return default;
        }

        if (!_content.Stores.TryGetValue(queue, out var saved) || saved.Kind != StoreKind.Request)
        {
            Damaged($"'{store}' refers to a request queue that the file does not have.", store);
            return default;
        }

        if (!_matches.TryGetValue(saved, out var part))
        {
            Report("content.store", $"'{store}' holds a request of the queue '{saved.Name}', which does not exist.", saved.Name);
            return default;
        }

        if (_requests.TryGetValue((queue, slot), out var live) && live.Generation == generation)
        {
            return live.Handle;
        }

        if (_issuedSlots.TryGetValue((queue, slot), out var issued) && generation <= issued)
        {
            if (!_deadRequests.TryGetValue((queue, slot, generation), out var dead))
            {
                _deadRequests.Add((queue, slot, generation), dead = part.Store!.RestoreSlot(live: false));
            }

            return dead;
        }

        Damaged($"'{store}' refers to a request that never existed.", store);
        return default;
    }

    /// <summary>The number in this build of what a saved number of a list named.</summary>
    private int Number(string list, int number, string store)
    {
        if (!Save.Lists.TryGetValue(list, out var current))
        {
            Report("content.name", $"'{store}' uses the list '{list}', which does not exist.", store, list);
            return number;
        }

        if (number == current.None)
        {
            return number;
        }

        if (!_content.Lists.TryGetValue(list, out var saved) || !saved.TryGetValue(number, out var entry))
        {
            Report("content.name", $"'{store}' holds the number {number}, which '{list}' did not name.", store, $"{list} {number}");
            return number;
        }

        var index = IndexOf(current.Names, entry.Name);
        int found;
        if (index >= 0)
        {
            found = current.First + index;
        }
        else if (current.Intern is { } intern)
        {
            found = intern(entry.Name);
        }
        else
        {
            Report("content.name", $"'{store}' uses '{entry.Name}' of '{list}', which does not exist.", store, entry.Name);
            return number;
        }

        if (_composition.Fact(list, found) != entry.Fact)
        {
            Report("content.fact", $"A value that the state of '{store}' was calculated from has changed for '{entry.Name}'.", store, entry.Name);
        }

        return found;
    }

    /// <summary>Decodes the values of one store's rows and replaces what only meant something where it was saved.</summary>
    private sealed class Translation
    {
        private readonly Loader _loader;
        private readonly Part _part;
        private readonly int[] _starts;
        private readonly int _size;
        private readonly Dictionary<int, (NumberReference Reference, Type Type)> _references = [];
        private readonly List<(int Offset, ValueTranslator Translator)> _translators = [];
        private readonly ValueReset? _reset;
        private readonly LoadNames _names;

        public Translation(Loader loader, Part part)
        {
            _loader = loader;
            _part = part;
            var save = loader.Save;
            var parts = part.Shape.Parts;
            _starts = new int[parts.Length];
            var value = part.Shape.Kind == StoreKind.Relationship ? 2 : 0;
            for (var i = 0; i < parts.Length; i++)
            {
                _starts[i] = _size;
                foreach (var nested in parts[i].Nested)
                {
                    if (save.TypeReferences.TryGetValue(nested.Type, out var references))
                    {
                        foreach (var reference in references)
                        {
                            Add(i, _size + nested.Offset + reference.Offset, reference);
                        }
                    }

                    if (save.Translators.TryGetValue(nested.Type, out var translator))
                    {
                        _translators.Add((_size + nested.Offset, translator));
                    }
                }

                _size += parts[i].Size;
            }

            if (save.StoreReferences.TryGetValue(part.Store!, out var own))
            {
                foreach (var reference in own)
                {
                    var at = _starts[value] + reference.Offset;
                    _references.Remove(at);
                    Add(value, at, reference);
                }
            }

            _reset = save.Resets.GetValueOrDefault(part.Store!);
            _names = new((list, number) => _loader.Number(list, number, _part.Name));

            void Add(int index, int at, NumberReference reference)
            {
                var field = parts[index].Fields.First(f => f.Offset == at - _starts[index]);
                _references.TryAdd(at, (reference, field.ValueType));
            }
        }

        public byte[] Decode(ReadOnlySpan<byte> encoded, int items)
        {
            var repeats = _part.Shape.Kind == StoreKind.Sequence;
            var raw = new byte[repeats ? checked(items * _size) : _size];
            for (var item = 0; item < (repeats ? items : 1); item++)
            {
                var value = repeats ? raw.AsSpan(item * _size, _size) : raw;

                // Identities first, then declared fields, then types from the innermost to the outermost.
                for (var i = 0; i < _part.Shape.Parts.Length; i++)
                {
                    encoded = Fields(_part.Shape.Parts[i], encoded, value[_starts[i]..]);
                }

                foreach (var (at, (reference, type)) in _references)
                {
                    var field = value.Slice(at, reference.Size);
                    Write(field, _loader.Number(reference.List, Read(field, type), _part.Name));
                }

                foreach (var (at, translator) in _translators)
                {
                    translator.Apply(value.Slice(at, translator.Size), _names);
                }

                _reset?.Apply(value);
            }

            return raw;
        }

        private static int Read(ReadOnlySpan<byte> field, Type type) => Type.GetTypeCode(type) switch
        {
            TypeCode.Byte => field[0],
            TypeCode.SByte => (sbyte)field[0],
            TypeCode.Int16 => BinaryPrimitives.ReadInt16LittleEndian(field),
            TypeCode.UInt16 => BinaryPrimitives.ReadUInt16LittleEndian(field),
            _ => BinaryPrimitives.ReadInt32LittleEndian(field),
        };

        private static void Write(Span<byte> field, int number)
        {
            switch (field.Length)
            {
                case 1:
                    field[0] = (byte)number;
                    break;
                case 2:
                    BinaryPrimitives.WriteInt16LittleEndian(field, (short)number);
                    break;
                default:
                    BinaryPrimitives.WriteInt32LittleEndian(field, number);
                    break;
            }
        }

        private ReadOnlySpan<byte> Fields(RowPart part, ReadOnlySpan<byte> encoded, Span<byte> into)
        {
            foreach (var field in part.Fields)
            {
                var target = into.Slice(field.Offset, field.Size);
                if (field.ValueType == typeof(EntityId))
                {
                    var id = _loader.Entity(
                        BinaryPrimitives.ReadInt32LittleEndian(encoded),
                        BinaryPrimitives.ReadUInt32LittleEndian(encoded[4..]),
                        _part.Name);
                    MemoryMarshal.Write(target, in id);
                    encoded = encoded[8..];
                }
                else if (field.ValueType == typeof(RequestHandle))
                {
                    var handle = _loader.Handle(
                        BinaryPrimitives.ReadInt32LittleEndian(encoded),
                        BinaryPrimitives.ReadUInt32LittleEndian(encoded[4..]),
                        BinaryPrimitives.ReadInt32LittleEndian(encoded[8..]),
                        _part.Name);
                    MemoryMarshal.Write(target, in handle);
                    encoded = encoded[12..];
                }
                else
                {
                    encoded[..field.Size].CopyTo(target);
                    encoded = encoded[field.Size..];
                }
            }

            return encoded;
        }
    }
}

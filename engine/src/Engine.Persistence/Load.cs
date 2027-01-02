using System.Buffers.Binary;
using System.Globalization;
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

        // A recovery file is held while it is read, so that nothing deletes or opens it meanwhile.
        Lease? lease = null;
        if (SavedFile.IsRecovery(path) && File.Exists(path) && (lease = Lease.TryAcquire(path)) is null)
        {
            issues.Add(new("file.locked", "A running session holds the file."));
            return new(null, issues);
        }

        try
        {
            var game = Restore(path, compose, issues);
            return new(issues.Count == 0 ? game : null, issues);
        }
        finally
        {
            if (lease is not null)
            {
                SavedFile.Release(lease);
            }
        }
    }

    private static TGame? Restore<TGame>(string path, Func<TGame> compose, List<PersistenceIssue> issues)
        where TGame : class, IPersistentGame
    {
        TGame game;
        Composition composition;
        using (var content = SaveContent.Open(path, issues))
        {
            if (content is null)
            {
                return null;
            }

            game = compose();
            var world = game.Clock.World;
            if (world.EntityCount != 0 || game.Clock.Now != SimulationInstant.Zero ||
                world.Stores.Any(s => s.Shape.Kind is StoreKind.Relationship or StoreKind.Request && !s.IsEmpty))
            {
                issues.Add(new("world.populated", "Composing must not create state; a new game populates after it."));
                return null;
            }

            composition = Composition.Build(game, issues);
            if (issues.Count != 0)
            {
                return null;
            }

            try
            {
                new Loader(content, composition, issues).Run();
            }
            catch (Microsoft.Data.Sqlite.SqliteException exception)
            {
                issues.Add(SavedFile.Failure(exception));
            }
            catch (OutOfMemoryException)
            {
                issues.Add(new("state.invalid", "The file asks for more memory than there is."));
            }
        }

        // The file is closed; the checks and the game's own refilling see only the new world.
        if (issues.Count == 0)
        {
            Loader.Finish(game, composition, issues);
        }

        return game;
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

    // Scratch for one decoded record.
    private byte[] _decoded = [];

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

    public void Run()
    {
        CompareDependencies();
        var periodic = ReadPeriodic();
        if (periodic is null || !ReadEntities() || !ReadRequestSlots())
        {
            return;
        }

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
        }
        catch (SimulationException exception)
        {
            // An invariant, or content that contradicts itself.
            Report("state.invalid", exception.Message);
        }
        finally
        {
            world.Resume(silenced);
        }

        if (_issues.Count == 0)
        {
            CheckSettled();
        }
    }

    // A point is a settled instant: the coordinator, which decides what is due, finds nothing at or before it.
    private void CheckSettled()
    {
        foreach (var part in _matches.Values)
        {
            if (part.Store is IRequestQueue queue && queue.TryPeek(out var due) && due <= _content.Now.Ticks)
            {
                Report("state.invalid", $"'{part.Name}' has a request that is due at or before the saved instant.", part.Name);
            }
        }

        if (_issues.Count == 0 && !_composition.Clock.IsSettled)
        {
            Report("state.invalid", "Work is due at or before the saved instant.");
        }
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

    // Only what this build declares as required is compared; geometry as such is not.
    private void CompareDependencies()
    {
        foreach (var (name, hash) in Save.Maps)
        {
            if (_content.Meta.GetValueOrDefault("map:" + name) as string != hash)
            {
                Report("content.map", $"The content '{name}' is not the one of the save.", name: name);
            }
        }
    }

    // The count, then for each system: length and name, next due, last success, exhausted.
    private Dictionary<string, (SimulationInstant Next, SimulationInstant Last, bool Exhausted)>? ReadPeriodic()
    {
        var result = new Dictionary<string, (SimulationInstant, SimulationInstant, bool)>(StringComparer.Ordinal);
        ReadOnlySpan<byte> data = _content.Periodic;
        var now = _content.Now.Ticks;
        if (data.Length >= 4)
        {
            var count = BinaryPrimitives.ReadInt32LittleEndian(data);
            data = data[4..];
            for (var i = 0; i < count; i++)
            {
                if (data.Length < 4)
                {
                    break;
                }

                var length = BinaryPrimitives.ReadInt32LittleEndian(data);
                if (length < 0 || length > data.Length - 21)
                {
                    break;
                }

                var name = Encoding.UTF8.GetString(data.Slice(4, length));
                data = data[(4 + length)..];
                var next = BinaryPrimitives.ReadInt64LittleEndian(data);
                var last = BinaryPrimitives.ReadInt64LittleEndian(data[8..]);
                var exhausted = data[16];
                data = data[17..];

                // At a settled instant every schedule that runs on is due later.
                // The last success may lie ahead: a system starts with its first occurrence as the baseline.
                if (exhausted > 1 || last < 0 || (exhausted == 0 && next <= now) ||
                    !result.TryAdd(name, (new(next), new(last), exhausted == 1)))
                {
                    Report("state.invalid", $"The schedule of '{name}' is impossible at the saved instant.");
                    return null;
                }
            }

            if (result.Count == count && data.IsEmpty)
            {
                return result;
            }
        }

        Damaged("The periodic schedules are cut off or have a wrong length.");
        return null;
    }

    // Every slot that was ever used is a record, so the keys run from 0 without a gap: nothing is sized from a
    // number the file merely states.
    private bool ReadEntities()
    {
        var table = _content.Stores.Values.FirstOrDefault(s => s.Name == Format.Entities);
        if (table is not { Kind: StoreKind.Entities })
        {
            Damaged("The entity table is missing.");
            return false;
        }

        _saved = new (uint, uint, bool)[table.Rows];
        _live = new EntityId[table.Rows];
        using var records = _content.Records(table);
        for (var index = 0; records.Step(); index++)
        {
            var row = records.Blob(1);
            if (records.Integer(0) != index || row.Length != 9)
            {
                Damaged("The entity table has a gap or a record of the wrong length.", table.Name);
                return false;
            }

            var generation = BinaryPrimitives.ReadUInt32LittleEndian(row);
            var issued = BinaryPrimitives.ReadUInt32LittleEndian(row[4..]);
            if (row[8] > 1 || generation > issued || generation == 0)
            {
                Report("state.invalid", $"The entity slot {index} has impossible generations.", table.Name);
                return false;
            }

            _saved[index] = (generation, issued, row[8] == 1);
        }

        return true;
    }

    private bool ReadRequestSlots()
    {
        foreach (var queue in _content.Stores.Values.Where(s => s.Kind == StoreKind.Request))
        {
            // The insertion number orders requests that are due together, so no two pending ones share it.
            var inserted = new HashSet<long>();
            using var records = _content.Records(queue);
            for (var slot = 0; records.Step(); slot++)
            {
                var row = records.Blob(1);
                if (records.Integer(0) != slot || row.Length < 5 || row[4] > 1 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(row) == 0 ||
                    (row[4] == 0 ? row.Length != 5 : row.Length < 13 || BinaryPrimitives.ReadInt64LittleEndian(row[5..]) is < 0 or long.MaxValue))
                {
                    Damaged($"'{queue.Name}' has a gap or a malformed request slot.", queue.Name);
                    return false;
                }

                if (row[4] == 1 && !inserted.Add(BinaryPrimitives.ReadInt64LittleEndian(row[5..])))
                {
                    Damaged($"'{queue.Name}' has two requests with one insertion number.", queue.Name);
                    return false;
                }
            }
        }

        return true;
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

        using var records = _content.Records(saved);
        while (records.Step())
        {
            var index = (int)records.Integer(0);
            if (!_endedActors.Any(e => e.Entity == index && saved.Name.StartsWith(e.Group + ".", StringComparison.Ordinal)))
            {
                return false;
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

            var part = match.Value.Shape.Parts[0];
            var size = Format.EncodedSize(part);
            var activityAt = EncodedOffset(part, reference.Offset);
            var statusAt = EncodedOffset(part, status.Offset);
            using var records = _content.Records(match.Key);
            while (records.Step())
            {
                var entity = (int)records.Integer(0);
                var row = records.Blob(1);
                if (row.Length != 4 + size || (uint)entity >= (uint)_saved.Length)
                {
                    // Reported when the records are decoded.
                    continue;
                }

                var number = BinaryPrimitives.ReadInt32LittleEndian(row[(4 + activityAt)..]);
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

                if (graph.InProgress(BinaryPrimitives.ReadInt32LittleEndian(row[(4 + statusAt)..])))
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
            using var records = _content.Records(saved);
            while (records.Step())
            {
                var slot = (int)records.Integer(0);
                var row = records.Blob(1);
                var generation = BinaryPrimitives.ReadUInt32LittleEndian(row);
                _issuedSlots[(saved.Id, slot)] = generation;
                if (part is not null && row[4] == 1)
                {
                    _requests[(saved.Id, slot)] = (generation, part.Store!.RestoreSlot(live: true));
                }
            }
        }
    }

    private void Rows()
    {
        var restored = _matches.OrderBy(m => m.Value.Id).ToArray();
        foreach (var (saved, part) in restored)
        {
            // A dense store holds every address; a different number of cells is a different layout.
            if (saved.Kind == StoreKind.Dense && saved.Rows != part.Store!.KeyCapacity)
            {
                Report("content.layout", $"The size of '{saved.Name}' has changed.", saved.Name);
                continue;
            }

            var translation = new Translation(this, part);
            var element = part.Shape.Parts.Sum(Format.EncodedSize);
            var position = 0;
            using var records = _content.Records(saved);
            while (records.Step())
            {
                if (!Record(saved, part, translation, element, position++, (int)records.Integer(0), records.Blob(1)))
                {
                    return;
                }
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

    // Every length and key is checked before anything is read or allocated from it.
    private bool Record(
        SavedStore saved, Part part, Translation translation, int element, int position, int savedKey, ReadOnlySpan<byte> payload)
    {
        var store = part.Store!;
        var owner = default(EntityId);
        var key = 0;
        long extra = 0;
        var items = 1;
        var header = 0;
        switch (saved.Kind)
        {
            case StoreKind.Component or StoreKind.Sequence:
                header = saved.Kind == StoreKind.Component ? 4 : 9;
                if (payload.Length < header)
                {
                    return Malformed(saved);
                }

                if ((uint)savedKey >= (uint)_saved.Length || !_saved[savedKey].Alive ||
                    _saved[savedKey].Generation != BinaryPrimitives.ReadUInt32LittleEndian(payload))
                {
                    Damaged($"'{saved.Name}' has a row of an entity that does not exist.", saved.Name);
                    return false;
                }

                owner = _live[savedKey];
                key = owner.Index;
                if (saved.Kind == StoreKind.Sequence)
                {
                    extra = payload[4];
                    items = BinaryPrimitives.ReadInt32LittleEndian(payload[5..]);
                    if (extra >= SequenceClasses || items < 0 || items > 1L << (int)(extra + 2))
                    {
                        return Malformed(saved);
                    }
                }

                break;
            case StoreKind.Dense:
                key = savedKey;
                if (savedKey != position)
                {
                    return Malformed(saved);
                }

                break;
            case StoreKind.Relationship:
                break;
            case StoreKind.Request:
                // The slots themselves were checked before any identity was made.
                if (payload[4] == 0)
                {
                    return true;
                }

                header = 13;
                extra = BinaryPrimitives.ReadInt64LittleEndian(payload[5..]);
                key = _requests[(saved.Id, savedKey)].Handle.Slot;
                break;
            default:
                return Malformed(saved);
        }

        if (payload.Length != header + ((long)items * element))
        {
            return Malformed(saved);
        }

        if (saved.Kind is StoreKind.Component && _dropped.Contains((store, savedKey)))
        {
            return true;
        }

        var raw = translation.Decode(payload[header..], items, ref _decoded);
        if (_issues.Count == 0)
        {
            store.RestoreRow(_frame, owner, key, extra, raw);
        }

        return true;
    }

    // The same as SequenceStore: the capacity of class c is 4 << c.
    private const int SequenceClasses = 24;

    private bool Malformed(SavedStore saved)
    {
        Damaged($"'{saved.Name}' has a record with a wrong length, count or key.", saved.Name);
        return false;
    }

    public static void Finish(IPersistentGame game, Composition composition, List<PersistenceIssue> issues)
    {
        var clock = composition.Clock;
        var read = AccessSet.Of([.. composition.World.Stores.Select(Access.Read)]);
        var operation = Operation.Define<Action<SimContext>, bool>("persistence.after-load", read, static (context, body) =>
        {
            body(context);
            return true;
        });

        foreach (var check in composition.Save.Checks)
        {
            clock.Execute(operation, context =>
            {
                foreach (var finding in check(context))
                {
                    if (!issues.Any(i => i.Code == "state.invalid" && i.Message == finding))
                    {
                        issues.Add(new("state.invalid", finding));
                    }
                }
            });
        }

        if (issues.Count != 0)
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
        private readonly List<EnumField> _enums = [];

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

            // A field that names an entry of a list is checked by that list; every other enum field by its type.
            for (var i = 0; i < parts.Length; i++)
            {
                foreach (var field in parts[i].Fields)
                {
                    var at = _starts[i] + field.Offset;
                    if (field.ValueType.IsEnum && !_references.ContainsKey(at) && EnumField.Of(parts[i].Prefix + field.Name, field.ValueType, at) is { } checkedField)
                    {
                        _enums.Add(checkedField);
                    }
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

        public ReadOnlySpan<byte> Decode(ReadOnlySpan<byte> encoded, int items, ref byte[] scratch)
        {
            var repeats = _part.Shape.Kind == StoreKind.Sequence;
            var length = repeats ? checked(items * _size) : _size;
            if (scratch.Length < length)
            {
                scratch = new byte[Math.Max(length, scratch.Length * 2)];
            }

            var raw = scratch.AsSpan(0, length);
            raw.Clear();
            for (var item = 0; item < (repeats ? items : 1); item++)
            {
                var value = repeats ? raw.Slice(item * _size, _size) : raw;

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
                    try
                    {
                        translator.Apply(value.Slice(at, translator.Size), _names);
                    }
                    catch (Exception) when (_loader._issues.Count != 0)
                    {
                        // A translation that was given a number with no name; that is already reported.
                    }
                }

                foreach (var field in _enums)
                {
                    if (!field.Accepts(value))
                    {
                        _loader.Report(
                            "state.invalid",
                            $"'{_part.Name}' holds a value of '{field.Name}' that {field.Type.Name} does not define.",
                            _part.Name,
                            field.Name);
                    }
                }

                _reset?.Apply(value);
            }

            return raw;
        }

        // What an enum type itself says about legal values. Zero, the default of a record, always is one. A flags
        // type accepts any combination of its members; a type without members is a number and is not checked.
        private sealed record EnumField(string Name, Type Type, int Offset, int Size, ulong[] Members, ulong? Flags)
        {
            public static EnumField? Of(string name, Type type, int offset)
            {
                var size = Marshal.SizeOf(Enum.GetUnderlyingType(type));
                var mask = size == 8 ? ulong.MaxValue : (1UL << (size * 8)) - 1;
                var members = Enum.GetValuesAsUnderlyingType(type).Cast<object>()
                    .Select(v => v is ulong u ? u : unchecked((ulong)Convert.ToInt64(v, CultureInfo.InvariantCulture)) & mask)
                    .Distinct()
                    .ToArray();
                ulong? flags = type.IsDefined(typeof(FlagsAttribute), false) ? members.Aggregate(0UL, (all, v) => all | v) : null;
                return members.Length == 0 ? null : new(name, type, offset, size, members, flags);
            }

            public bool Accepts(ReadOnlySpan<byte> value)
            {
                var number = 0UL;
                for (var i = Size - 1; i >= 0; i--)
                {
                    number = (number << 8) | value[Offset + i];
                }

                return number == 0 || (Flags is { } all ? (number & ~all) == 0 : Array.IndexOf(Members, number) >= 0);
            }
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

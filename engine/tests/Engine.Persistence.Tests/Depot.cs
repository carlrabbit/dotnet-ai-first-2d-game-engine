using System.Text;
using Engine.Gameplay;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

internal sealed class Thing(string name) : IDefinition
{
    public string Name { get; } = name;
}

internal enum Mood
{
    Calm,
    Glad,
}

[SaveName("Engine.Persistence.Tests.Mood")]
internal enum MoodWithMore
{
    Calm,
    Glad,
    Wild,
}

[SaveName("Engine.Persistence.Tests.Mood")]
internal enum MoodRenumbered
{
    Glad,
    Calm,
}

internal readonly record struct Holding<TMood>(DefinitionId<Thing> Thing, int Colour, EntityId Friend, TMood Mood)
    where TMood : unmanaged;

internal readonly record struct Note(int Text);

internal readonly record struct LongerNote(int Text, int More);

internal readonly record struct Chore(EntityId Who, int Number);

internal enum MoodKind
{
    Saved,
    More,
    Renumbered,
}

/// <summary>What a build of the test game is made of. The default is the build that saves.</summary>
internal sealed record Build
{
    public string[] Things { get; init; } = ["apple", "brick", "coal"];

    public string[] Colours { get; init; } = ["red", "green", "blue"];

    public MoodKind Moods { get; init; } = MoodKind.Saved;

    public bool LongerNotes { get; init; }

    public bool WithoutNotes { get; init; }

    public bool ExtraStore { get; init; }

    public bool ExtraSystem { get; init; }

    public bool ForgetsStores { get; init; }

    public string MapHash { get; init; } = "map-1";

    public string Weight { get; init; } = "1";

    public int TickMilliseconds { get; init; } = 100;

    /// <summary>The same content with every catalog and list in another order.</summary>
    public static Build Reordered { get; } = new() { Things = ["coal", "apple", "brick"], Colours = ["blue", "red", "green"] };
}

/// <summary>A small game with one store of every kind, declared with the public types only.</summary>
internal sealed class Depot : IPersistentGame
{
    private readonly Build _build;
    private readonly DefinitionCatalog<Thing> _things;
    private readonly ComponentStore<int> _tags;
    private readonly ComponentStore<Holding<Mood>>? _holdings;
    private readonly ComponentStore<Holding<MoodWithMore>>? _withMore;
    private readonly ComponentStore<Holding<MoodRenumbered>>? _renumbered;
    private readonly ComponentStore<Note>? _notes;
    private readonly ComponentStore<LongerNote>? _longerNotes;
    private readonly ComponentStore<int>? _extra;
    private readonly SequenceStore<EntityId> _trail;
    private readonly DenseStore<CellAddress, long> _ledger;
    private readonly RelationshipStore<EntityId, EntityId, long> _likes;
    private readonly RequestQueue<Chore> _jobs;

    public Depot(Build? build = null)
    {
        _build = build ?? new();
        _things = new(_build.Things.Select(n => new Thing(n)));
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _tags = world.RegisterComponent<int>("tags");
        switch (_build.Moods)
        {
            case MoodKind.More:
                _withMore = world.RegisterComponent<Holding<MoodWithMore>>("holdings");
                break;
            case MoodKind.Renumbered:
                _renumbered = world.RegisterComponent<Holding<MoodRenumbered>>("holdings");
                break;
            default:
                _holdings = world.RegisterComponent<Holding<Mood>>("holdings");
                break;
        }

        if (_build.LongerNotes)
        {
            _longerNotes = world.RegisterComponent<LongerNote>("notes");
        }
        else if (!_build.WithoutNotes)
        {
            _notes = world.RegisterComponent<Note>("notes");
        }

        if (_build.ExtraStore)
        {
            _extra = world.RegisterComponent<int>("extra");
        }

        _trail = world.RegisterSequence<EntityId>("trail");
        _ledger = world.RegisterStore<CellAddress, long>("ledger", new GridLayout(8, 8));
        _likes = world.RegisterRelationship<EntityId, EntityId, long>("likes", EndpointPolicy.Historical, EndpointPolicy.Historical);
        _jobs = Clock.RegisterRequests<Chore>("jobs");
        Clock.Handle(_jobs, Operation.Define<Chore, CommitResult>(
            "jobs.run",
            AccessSet.Of(Access.Write(_ledger)),
            (context, job) =>
            {
                var ledger = context.Write(_ledger);
                ledger.Set(new(1, 0), (ledger.Get(new(1, 0)) * 10) + job.Number);
                return context.Atomic(0, static (_, _) => Decision.Commit);
            }));
        Periodic("tick", _build.TickMilliseconds, 0);
        if (_build.ExtraSystem)
        {
            Periodic("extra-tick", 70, 1);
        }
    }

    public SimulationCoordinator Clock { get; }

    private void Periodic(string name, int milliseconds, int cell)
    {
        var interval = SimulationDuration.FromMilliseconds(milliseconds);
        Clock.AddFixedStep(
            Operation.Define<PeriodicTick, CommitResult>(name, AccessSet.Of(Access.Write(_ledger)), (context, _) =>
            {
                var ledger = context.Write(_ledger);
                ledger.Set(new(cell, 1), ledger.Get(new(cell, 1)) + 1);
                return context.Atomic(0, static (_, _) => Decision.Commit);
            }),
            interval,
            SimulationInstant.Zero + interval);
    }

    public void Declare(SaveDeclaration save)
    {
        save.Definitions("things", _things);
        save.Facts("definitions.things", _ => _build.Weight);
        save.Names("colours", _build.Colours);
        save.Map("walls", _build.MapHash);
        save.Saved(_tags);
        if (_holdings is not null)
        {
            save.Saved(_holdings);
            save.Reference(_holdings, "Colour", "colours");
        }

        if (_withMore is not null)
        {
            save.Saved(_withMore);
            save.Reference(_withMore, "Colour", "colours");
        }

        if (_renumbered is not null)
        {
            save.Saved(_renumbered);
            save.Reference(_renumbered, "Colour", "colours");
        }

        if (_notes is not null)
        {
            save.Saved(_notes);
        }

        if (_longerNotes is not null)
        {
            save.Saved(_longerNotes);
        }

        if (_extra is not null)
        {
            save.Saved(_extra);
        }

        if (!_build.ForgetsStores)
        {
            save.Saved(_trail);
            save.Saved(_ledger);
        }

        save.Saved(_likes);
        save.Saved(_jobs);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public void Advance(int milliseconds) => Clock.AdvanceBy(SimulationDuration.FromMilliseconds(milliseconds));

    private DefinitionId<Thing> Id(string name) => _things.IdOf(name);

    private int Colour(string name) => Array.IndexOf(_build.Colours, name);

    /// <summary>
    /// A start with gaps in the entity slots, references to destroyed entities, reserved sequence capacity and
    /// requests that are still to run.
    /// </summary>
    public Depot Populate(bool notes = true, string thing = "brick")
    {
        var ids = Clock.Setup(context =>
        {
            var made = new EntityId[6];
            for (var i = 0; i < made.Length; i++)
            {
                made[i] = context.CreateEntity();
                context.Write(_tags).Add(made[i], i);
            }

            return made;
        });
        Clock.Setup(context =>
        {
            context.Write(_holdings!).Add(ids[0], new(Id(thing), Colour("green"), ids[2], Mood.Glad));
            context.Write(_holdings!).Add(ids[2], new(Id("coal"), Colour("red"), ids[4], Mood.Calm));
            context.Write(_holdings!).Add(ids[3], new(default, Colour("blue"), ids[5], Mood.Calm));
            context.Write(_holdings!).Add(ids[5], new(Id("apple"), Colour("blue"), default, Mood.Glad));
            if (notes)
            {
                context.Write(_notes!).Add(ids[2], new Note(7));
            }

            context.Write(_trail).Attach(ids[0], 40);
            context.Write(_trail).Append(ids[0], ids[3]);
            context.Write(_trail).Append(ids[0], ids[5]);
            context.Write(_trail).Attach(ids[2], 4);
            context.Write(_ledger).Set(new(3, 5), 99);
            context.Write(_likes).Add(ids[0], ids[5], 5);
            context.Write(_likes).Add(ids[0], ids[4], 4);
            context.Write(_likes).Add(ids[4], ids[0], 40);
            context.Write(_likes).Add(ids[2], ids[0], 20);
            return 0;
        });

        // Two of the referred entities go, and one slot is used again.
        Clock.Setup(context =>
        {
            context.DestroyEntity(ids[4]);
            context.DestroyEntity(ids[1]);
            context.DestroyEntity(ids[5]);
            return 0;
        });
        Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_tags).Add(id, 6);
            return id;
        });
        var finished = Clock.Schedule(_jobs, SimulationInstant.Zero, new Chore(ids[0], 1));
        Advance(10);
        _ = finished;
        var at = Clock.Now + SimulationDuration.FromMilliseconds(500);
        Clock.Schedule(_jobs, at, new Chore(ids[0], 2), order: 1);
        Clock.Schedule(_jobs, at, new Chore(ids[2], 3));
        var cancelled = Clock.Schedule(_jobs, at, new Chore(ids[3], 4));
        Clock.Schedule(_jobs, at, new Chore(ids[3], 5), order: 1);
        Clock.Cancel(_jobs, cancelled);
        Advance(240);
        return this;
    }

    /// <summary>One change of some kind: a value, a sequence, a cell, a relationship, a request or an entity.</summary>
    public void Churn(int round)
    {
        var ids = Clock.Setup(context =>
        {
            var found = new List<EntityId>();
            foreach (var id in context.Read(_tags))
            {
                found.Add(id);
            }

            return found;
        });
        var one = ids[round % ids.Count];
        var other = ids[(round + 1) % ids.Count];
        if (round % 7 == 5)
        {
            Clock.Schedule(_jobs, Clock.Now + SimulationDuration.FromMilliseconds(40 + round), new Chore(one, round % 10));
            return;
        }

        Clock.Setup(context =>
        {
            switch (round % 7)
            {
                case 0:
                    var created = context.CreateEntity();
                    context.Write(_tags).Add(created, 100 + round);
                    break;
                case 1 when ids.Count > 3:
                    context.DestroyEntity(one);
                    break;
                case 2:
                    var trail = context.Write(_trail);
                    if (!trail.Has(one))
                    {
                        trail.Attach(one);
                    }

                    trail.Reserve(one, 10 + round);
                    trail.Append(one, other);
                    break;
                case 3:
                    var likes = context.Write(_likes);
                    if (likes.Contains(one, other))
                    {
                        likes.Remove(one, other);
                    }
                    else
                    {
                        likes.Add(one, other, round);
                    }

                    break;
                case 4:
                    context.Write(_ledger).Set(new(round % 8, 2 + (round % 6)), round);
                    break;
                default:
                    var holdings = context.Write(_holdings!);
                    if (holdings.Has(one))
                    {
                        holdings.Remove(one);
                    }
                    else
                    {
                        holdings.Add(one, new(Id("coal"), Colour("red"), other, Mood.Glad));
                    }

                    break;
            }

            return 0;
        });
    }

    /// <summary>The state by names and tags, which mean the same in every build.</summary>
    public string Describe() => Clock.Setup(context =>
    {
        var text = new StringBuilder();
        var tags = context.Read(_tags);
        var live = new SortedList<int, EntityId>();
        var known = new Dictionary<EntityId, int>();
        foreach (var id in tags)
        {
            var tag = tags.Get(id);
            live.Add(tag, id);
            known.Add(id, tag);
        }

        string Tag(EntityId id) => id.IsNone ? "-" : known.TryGetValue(id, out var tag) ? tag.ToString() : "dead";

        text.Append("now ").Append(Clock.Now.Ticks).Append(" entities ").Append(live.Count).Append('\n');
        var dead = new HashSet<EntityId>();
        foreach (var (tag, id) in live)
        {
            text.Append(tag);
            if (_holdings is not null && context.Read(_holdings).TryGet(id, out var held))
            {
                text.Append(" holds ").Append(held.Thing.IsNone ? "nothing" : _things[held.Thing].Name).Append(' ')
                    .Append(_build.Colours[held.Colour]).Append(" friend ").Append(Tag(held.Friend)).Append(' ').Append(held.Mood);
            }

            if (_notes is not null && context.Read(_notes).TryGet(id, out var note))
            {
                text.Append(" note ").Append(note.Text);
            }

            var trail = context.Read(_trail);
            if (trail.Has(id))
            {
                text.Append(" trail of ").Append(trail.Count(id)).Append(" in ").Append(trail.Capacity(id)).Append(':');
                for (var i = 0; i < trail.Count(id); i++)
                {
                    trail.TryGet(id, i, out var item);
                    text.Append(' ').Append(Tag(item));
                }
            }

            var likedBy = new List<string>();
            foreach (var like in context.Read(_likes).To(id))
            {
                likedBy.Add($"{Tag(like.Source)}={like.Value}");
            }

            text.Append(" liked by ").AppendJoin(',', likedBy.Order(StringComparer.Ordinal)).Append('\n');
        }

        var likes = new List<string>();
        foreach (var like in context.Read(_likes))
        {
            foreach (var end in new[] { like.Source, like.Target })
            {
                if (!known.ContainsKey(end))
                {
                    dead.Add(end);
                }
            }

            likes.Add($"{Tag(like.Source)}>{Tag(like.Target)}={like.Value}");
        }

        text.Append("likes ").AppendJoin(' ', likes.Order(StringComparer.Ordinal)).Append('\n');
        text.Append("dead ends ").Append(dead.Count).Append('\n');
        var ledger = context.Read(_ledger);
        for (var y = 0; y < 8; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                text.Append(ledger.Get(new(x, y))).Append(' ');
            }
        }

        return text.ToString();
    });
}

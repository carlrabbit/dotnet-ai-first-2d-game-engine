using Engine.Gameplay.Activities;
using Engine.Navigation;
using Engine.Navigation.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>
/// The numbers of navigation and movement with every list composed in another order. Terrain contexts and
/// connections are numbered by the manifest, and a manifest in another order is another map.
/// </summary>
internal sealed class Yard : IPersistentGame
{
    private static readonly TerrainContent Terrain = NavWorld.Square().Load();

    private readonly NavWorld _world;
    private readonly Dictionary<string, Activity<MoveJob>> _walks = [];
    private readonly string[] _policies;
    private readonly string[] _strategies;
    private readonly string[] _areas;
    private readonly string[] _definitions;
    private readonly string[] _gateStates;

    public Yard(bool reversed)
    {
        _policies = Order(["walk", "run"]);
        _strategies = Order(["direct", "boundary"]);
        _areas = Order(["north", "south"]);
        _definitions = Order(["person", "crate"]);
        var roles = Order(["ground", "hit"]);
        var gate = NavWorld.Catalog.Definitions.Single(d => d.Name == "gate");
        _gateStates = [.. Order(["open", "shut"])];
        var catalog = new PhysicalCatalog(roles,
        [
            .. _definitions.Select(name => NavWorld.Catalog.Definitions.Single(d => d.Name == name)),
            gate with { States = [.. _gateStates.Select(state => gate.States.Single(s => s.Name == state))] },
        ]);
        var groups = new Dictionary<string, ActivityGroup>();
        _world = new NavWorld(
            null!,
            content: Terrain,
            catalog: catalog,
            options: new NavigationOptions(NavWorld.Small)
            {
                Areas = [.. _areas.Select(a => new DestinationArea(a, AreaPart.Disc(a == "north" ? 500 : 2500, 2500, 100)))],
            },
            policies: [.. _policies.Select(p => NavWorld.Walk(p, speed: p == "walk" ? 100 : 200) with
            {
                Locomotion = p == "walk" ? "direct" : "boundary",
            })],
            movement: new MovementOptions
            {
                Locomotions = [.. _strategies.Where(s => s == "boundary").Select(_ => (Locomotion)new BoundaryLocomotion())],
            },
            groups: (_, runtime) => [.. Order(["trips", "errands"]).Select(name => groups[name] = runtime.AddGroup(name))]);
        foreach (var (name, group) in groups)
        {
            var movement = _world.Movement.ForActivity(group);
            foreach (var activity in Order([$"{name}.to", $"{name}.back"]))
            {
                _walks[activity] = group.Add(movement.Define(activity, SimulationDuration.FromMilliseconds(100)));
            }
        }

        _world.Runtime.Seal();

        IEnumerable<string> Names(IEnumerable<string> names) => reversed ? names.Reverse() : names;
        string[] Order(string[] names) => [.. Names(names)];
    }

    public SimulationCoordinator Clock => _world.Clock;

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_world.Bodies);
        _world.Navigation.Declare(save);
        _world.Movement.Declare(save);
        _world.Runtime.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Yard Populate()
    {
        _world.Structure("gate", 2000, 1000, state: Array.IndexOf(_gateStates, "shut"));
        Send("trips.to", "walk", "north", 100, 100);
        Send("errands.back", "run", "south", 300, 100);
        Clock.AdvanceBy(SimulationDuration.FromSeconds(2));
        return this;
    }

    private void Send(string activity, string policy, string area, int x, int z)
    {
        var actor = _world.Actor(x, z);
        var goal = NavDestination.Region(_world.Ground, _world.Navigation.Area(area));
        var started = Clock.Execute(
            _walks[activity].Start, new ActivityStart<MoveJob>(actor, new MoveJob(_world.Movement.PolicyIndex(policy), goal, default, default)));
        if (!started.IsCommitted)
        {
            throw new InvalidOperationException(started.Reason);
        }
    }

    public string Gate => Clock.Setup(context =>
    {
        foreach (var id in context.Read(_world.Bodies))
        {
            var body = context.Read(_world.Bodies).Get(id);
            if (body.Definition == _world.Physical.Id("gate"))
            {
                return _gateStates[body.State];
            }
        }

        return "none";
    });

    /// <summary>Every mover by names, and where its activity stands.</summary>
    public string Describe()
    {
        var movers = Clock.Setup(context =>
        {
            var found = new List<(EntityId Id, Mover Mover, SpatialBody Body)>();
            foreach (var id in context.Read(_world.Movement.Movers))
            {
                found.Add((id, context.Read(_world.Movement.Movers).Get(id), context.Read(_world.Bodies).Get(id)));
            }

            return found;
        });
        return string.Join('\n', movers.Select(m =>
        {
            // A released mover keeps default numbers, which name nothing.
            if (m.Mover.Status == MovementStatus.Released)
            {
                return $"{m.Body.Position.X},{m.Body.Position.Z} released {Clock.Execute(_world.Runtime.Status, m.Id)}";
            }

            var goal = _areas[m.Mover.Goal.Value];
            return $"{m.Body.Position.X},{m.Body.Position.Z} {_definitions.Single(d => _world.Physical.Id(d) == m.Body.Definition)} " +
                $"{_policies[m.Mover.Policy]} {m.Mover.Status} to {goal} by group {_world.Groups[m.Mover.Owner.Group].Name} " +
                $"{Clock.Execute(_world.Runtime.Status, m.Id)}";
        }).Order(StringComparer.Ordinal));
    }
}

/// <summary>
/// Activities, deferrable activities and reason texts composed in another order, with starts that wait for an
/// ending run.
/// </summary>
internal sealed class Desk : IPersistentGame
{
    private readonly ComponentStore<int> _desks;
    private readonly ActivityRuntime _runtime;
    private readonly Dictionary<string, Activity<int>> _activities = [];
    private readonly Dictionary<string, DeferredActivation<int>> _deferred = [];

    public Desk(bool reversed)
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _desks = world.RegisterComponent<int>("desks");
        _runtime = new ActivityRuntime(Clock);
        var group = _runtime.AddGroup("work");
        var access = AccessSet.Of(Access.Write(_desks));
        var take = Composed.Atomic<EntityId>("desk.take", access, static (_, _) => Decision.Commit);
        var give = Composed.Atomic<EntityId>("desk.give", access, (context, actor) =>
            context.Read(_desks).Get(actor) == 0 ? Decision.Commit : Decision.Reject("desk.stuck"));
        var names = new[] { "file", "stamp", "sort.no", "post.no" };
        foreach (var name in reversed ? names.Reverse() : names)
        {
            _activities[name] = group.Add(Activity.Define<int>(name, body =>
            {
                if (name.EndsWith(".no", StringComparison.Ordinal))
                {
                    body.Require(static _ => false, name);
                }
                else
                {
                    body.Holding(
                        take, static (actor, _) => actor, give, static (actor, _) => actor,
                        held => held.Wait(static (_, _) => SimulationDuration.FromSeconds(5)));
                }
            }));
        }

        foreach (var name in reversed ? new[] { "stamp", "file" } : ["file", "stamp"])
        {
            _deferred[name] = _runtime.Deferrable(_activities[name]);
        }

        _runtime.Seal();
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_desks);
        _runtime.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    private List<EntityId> Actors => Clock.Setup(context =>
    {
        var found = new List<EntityId>();
        foreach (var id in context.Read(_desks))
        {
            found.Add(id);
        }

        return found;
    });

    private EntityId Sit() => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        context.Write(_desks).Add(id, 0);
        return id;
    });

    /// <summary>Two runs that cannot end, each with the other activity waiting, and two failed ones.</summary>
    public Desk Populate()
    {
        foreach (var (running, waiting) in new[] { ("file", "stamp"), ("stamp", "file") })
        {
            var actor = Sit();
            Clock.Execute(_activities[running].Start, new ActivityStart<int>(actor, 0));
            Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
            Clock.Setup(context =>
            {
                context.Write(_desks).Set(actor, 1);
                return 0;
            });
            Clock.Execute(_runtime.Cancel, actor);
            Clock.Execute(_deferred[waiting].Reserve, new(actor, 0, 1, false));
        }

        foreach (var name in new[] { "post.no", "sort.no" })
        {
            Clock.Execute(_activities[name].Start, new ActivityStart<int>(Sit(), 0));
        }

        Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        return this;
    }

    public void Release()
    {
        foreach (var actor in Actors)
        {
            var stuck = Clock.Setup(context =>
            {
                var desks = context.Write(_desks);
                var was = desks.Get(actor);
                desks.Set(actor, 0);
                return was != 0;
            });
            if (stuck)
            {
                Clock.Execute(_runtime.Retry, actor);
            }
        }

        Clock.AdvanceBy(SimulationDuration.FromSeconds(1));

        // What waited behind an ending run is the game's to start.
        foreach (var actor in Actors)
        {
            var pending = Clock.Setup(context => _runtime.TryReadPending(context, actor, out var found) ? found : default);
            if (pending.Outstanding)
            {
                Clock.Execute(_runtime.Activate, new(actor, pending.Revision));
            }
        }
    }

    public string Describe() => string.Join('\n', Actors
        .Select(actor => Clock.Execute(_runtime.Inspect, actor))
        .Select(run => $"{run!.Activity} {run.Status} {run.Reason}")
        .Order(StringComparer.Ordinal));
}

public class EngineListTests
{
    [Test]
    public async Task Activities_deferred_starts_and_reasons_are_translated_by_name()
    {
        using var folder = new Folder();
        var original = new Desk(reversed: false).Populate();
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new Desk(reversed: true));

        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
        original.Release();
        loaded.Release();
        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
        await Assert.That(loaded.Describe()).Contains("post.no Failed post.no");
        await Assert.That(loaded.Describe()).Contains("file Running");
        await Assert.That(loaded.Describe()).Contains("stamp Running");
    }

    [Test]
    public async Task Numbers_of_navigation_movement_and_activities_are_translated_by_name()
    {
        using var folder = new Folder();
        var original = new Yard(reversed: false).Populate();
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new Yard(reversed: true));

        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
        await Assert.That(loaded.Gate).IsEqualTo("shut");
        original.Clock.AdvanceBy(SimulationDuration.FromSeconds(60));
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(60));
        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
    }
}

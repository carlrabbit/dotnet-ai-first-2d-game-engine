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

    public Yard(bool reversed)
    {
        _policies = Order(["walk", "run"]);
        _strategies = Order(["direct", "boundary"]);
        _areas = Order(["north", "south"]);
        _definitions = Order(["person", "crate"]);
        var roles = Order(["ground", "hit"]);
        var catalog = new PhysicalCatalog(roles, _definitions.Select(name => NavWorld.Catalog.Definitions.Single(d => d.Name == name)));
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

public class EngineListTests
{
    [Test]
    public async Task Numbers_of_navigation_movement_and_activities_are_translated_by_name()
    {
        using var folder = new Folder();
        var original = new Yard(reversed: false).Populate();
        var loaded = Saves.Loaded(original.SaveOnce(folder), () => new Yard(reversed: true));

        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
        original.Clock.AdvanceBy(SimulationDuration.FromSeconds(60));
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(60));
        await Assert.That(Dumps.Differences(original.Describe(), loaded.Describe())).IsEqualTo("");
    }
}

using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>
/// Semantic time movement of actors over one navigation service. Each step reads committed state, proposes
/// every actor's straight or cornered path through the step's time, stops whole the paths that would bring
/// colliding actors together and commits the accepted poses and every request's progression together.
/// </summary>
public sealed partial class MovementService
{
    private readonly NavigationService _navigation;
    private readonly MovementOptions _options;
    private readonly Locomotion[] _locomotions;
    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly ActivityGroup[] _groups;
    private readonly Compiled[] _policies;

    // How far a body's indexed bounds can lie from its position, at most.
    private readonly double _boundsGap;

    private MovementService(
        NavigationService navigation,
        SimulationCoordinator clock,
        ComponentStore<Mover> movers,
        ComponentStore<ActorInteraction> interactions,
        MovementPolicy[] policies,
        ActivityGroup[] groups,
        MovementOptions options)
    {
        _navigation = navigation;
        _bodies = navigation.Bodies;
        _groups = groups;
        Clock = clock;
        Movers = movers;
        Interactions = interactions;
        _options = options;
        _locomotions = [Locomotion.Direct, .. options.Locomotions.Where(l => !ReferenceEquals(l, Locomotion.Direct))];
        if (_locomotions.Select(l => l.Name).Distinct(StringComparer.Ordinal).Count() != _locomotions.Length ||
            options is not { SearchWork: > 0, SearchCells: >= 2 and <= 128, Neighbours: > 0 and <= 1024 } ||
            options.SearchAllowance < options.SearchWork)
        {
            throw new SimulationException("movement.invalid", "Strategy names are distinct and search limits positive.");
        }

        _observed = new LocalObservation[options.Neighbours];
        _observedAway = new double[options.Neighbours];
        _policies = [.. policies.Select(Compile)];
        _boundsGap = BoundsGap(navigation.Catalog);
        DefineOperations();
    }

    public SimulationCoordinator Clock { get; }

    public ComponentStore<Mover> Movers { get; }

    /// <summary>
    /// Who takes part in actor collision, and how. An actor without one is a passive body: its map stands in the
    /// way of those whose interaction names it, and it cannot be moved.
    /// </summary>
    public ComponentStore<ActorInteraction> Interactions { get; }

    /// <summary>An interaction value of this composition.</summary>
    public ActorInteraction Interaction(int radius, string passiveRole, uint collides = SpatialReader.AllCategories) =>
        new(radius, collides, _navigation.Catalog.Role(passiveRole));

    public PeriodicSystem Schedule { get; private set; } = null!;

    /// <summary>
    /// Composes movement at world construction. Actors owned by activities are gated by the run of their
    /// group in <paramref name="activityGroups"/>.
    /// </summary>
    public static MovementService Compose(
        NavigationService navigation,
        SimulationCoordinator clock,
        SimulationDuration interval,
        IEnumerable<MovementPolicy> policies,
        params ActivityGroup[] activityGroups) =>
        Compose(navigation, clock, interval, policies, new MovementOptions(), activityGroups);

    /// <summary>Composes movement with registered locomotion strategies and local search limits.</summary>
    public static MovementService Compose(
        NavigationService navigation,
        SimulationCoordinator clock,
        SimulationDuration interval,
        IEnumerable<MovementPolicy> policies,
        MovementOptions options,
        params ActivityGroup[] activityGroups)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(navigation);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(activityGroups);
        var list = policies.ToArray();
        if (list.Length == 0 || interval <= SimulationDuration.Zero)
        {
            throw new SimulationException("movement.invalid", "Movement needs a policy and a positive interval.");
        }

        var movers = clock.World.RegisterComponent<Mover>("movement.movers");
        var interactions = clock.World.RegisterComponent<ActorInteraction>("movement.interactions");
        var roles = navigation.Catalog.Roles.Count;
        interactions.Require("movement.interaction", (in ActorInteraction i) =>
            i.Radius is >= 1 and <= 1_000_000 && (uint)i.PassiveRole < (uint)roles);
        var service = new MovementService(navigation, clock, movers, interactions, list, [.. activityGroups], options);
        service.Schedule = clock.AddFixedStep(service.Step, interval, clock.Now + interval);
        return service;
    }

    /// <summary>
    /// Declares the movers and interactions and the names of policies, strategies and activity groups. Route
    /// state is not kept: routes are found again after a load.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Movers);
        save.Saved(Interactions);
        save.EngineNames("movement.policies", [.. _policies.Select(p => p.Source.Name)]);
        save.EngineNames("movement.locomotions", [.. _locomotions.Select(l => l.Name)]);
        save.EngineNames("movement.groups", [.. _groups.Select(g => g.Name)], none: -1);
        save.Reference(Movers, "Policy", "movement.policies");
        save.Reference(Movers, "Locomotion", "movement.locomotions");
        save.Reference(Movers, "Owner.Group", "movement.groups");
        save.Reference(Movers, "Connection", "terrain.connections");
        save.Reference<ActorInteraction>(nameof(ActorInteraction.PassiveRole), "physical.roles");
        save.AfterLoad(Movers, static mover => mover with
        {
            Route = 0,
            Leg = 0,
            Waypoint = 0,
            // What a change of corridor keeps.
            Maneuver = new Maneuver { DeferredSince = mover.Maneuver.DeferredSince, Data = mover.Maneuver.Data },
            Progress = mover.Progress with { Basis = 0 },
        });
    }

    public int PolicyIndex(string name)
    {
        for (var i = 0; i < _policies.Length; i++)
        {
            if (_policies[i].Source.Name == name)
            {
                return i;
            }
        }

        throw new SimulationException("movement.invalid", $"no movement policy '{name}'");
    }

    private Compiled Compile(MovementPolicy source)
    {
        ArgumentNullException.ThrowIfNull(source);
        static bool Positive(double v) => double.IsFinite(v) && v > 0;
        if (!Positive(source.Speed) || source.Speed > 1e7 || !source.MaterialSpeeds.Values.All(Positive) ||
            source.BlockedTolerance is { } tolerance && tolerance < SimulationDuration.Zero)
        {
            throw new SimulationException("movement.invalid", $"policy '{source.Name}': speeds are positive, tolerance not negative");
        }

        var profile = _navigation.ProfileIndex(source.Profile);
        var speeds = new double[_navigation.Content.Materials.Count];
        for (var m = 0; m < speeds.Length; m++)
        {
            speeds[m] = source.Speed * source.MaterialSpeeds.GetValueOrDefault(_navigation.Content.Materials[m], 1);
        }

        return new Compiled(source, profile, speeds, LocomotionIndex(source.Locomotion));
    }

    private static double BoundsGap(PhysicalCatalog catalog)
    {
        var gap = 0.0;
        foreach (var definition in catalog.Definitions)
        {
            foreach (var state in definition.States)
            {
                double minX = state.Bounds.X.Min * 100, maxX = state.Bounds.X.Max * 100;
                double minZ = state.Bounds.Z.Min * 100, maxZ = state.Bounds.Z.Max * 100;
                foreach (var role in state.Geometry)
                {
                    if (role.Mask is { Count: > 0 } mask)
                    {
                        var cell = mask.CellCentimeters;
                        minX = Math.Min(minX, (mask.OffsetX + mask.MinColumn) * cell);
                        maxX = Math.Max(maxX, (mask.OffsetX + mask.MaxColumn + 1) * cell);
                        minZ = Math.Min(minZ, (mask.OffsetZ + mask.MinRow) * cell);
                        maxZ = Math.Max(maxZ, (mask.OffsetZ + mask.MaxRow + 1) * cell);
                    }
                }

                var x = Math.Max(0, Math.Max(minX, -maxX));
                var z = Math.Max(0, Math.Max(minZ, -maxZ));
                gap = Math.Max(gap, Math.Sqrt((x * x) + (z * z)));
            }
        }

        return gap;
    }

    /// <summary>Whether the request's owner may still progress or be acted for, and since when.</summary>
    private bool Running(SimContext context, EntityId actor, in MovementOwner owner, out SimulationInstant changed)
    {
        changed = default;
        if (owner.Group < 0)
        {
            return true;
        }

        if (!_groups[owner.Group].TryReadRoot(context, actor, out var root) || root.Run != owner.Run || root.Status != ActivityStatus.Running)
        {
            return false;
        }

        changed = root.Changed;
        return true;
    }

    /// <summary>How long the owner's run has been suspended, a suspension still going on included.</summary>
    private SimulationDuration Suspension(SimContext context, EntityId actor, in MovementOwner owner)
    {
        if (owner.Group < 0 || !_groups[owner.Group].TryReadRoot(context, actor, out var root) || root.Run != owner.Run)
        {
            return default;
        }

        return root.Status == ActivityStatus.Suspended ? root.Suspended + (context.Now - root.Changed) : root.Suspended;
    }

    /// <summary>
    /// The request's timing with its owner's suspended time taken out, so that now less a kept instant is time the
    /// request was active. Applying it again changes nothing.
    /// </summary>
    private static Mover Timed(in Mover mover, SimulationDuration suspended)
    {
        if (suspended <= mover.Paused)
        {
            return mover;
        }

        var paused = suspended - mover.Paused;
        return mover with
        {
            Paused = suspended,
            BlockedSince = mover.BlockedSince + paused,
            Progress = mover.Progress with { Advanced = mover.Progress.Advanced + paused },
        };
    }

    /// <summary>Whether the owner can still release: its run has not been settled or replaced.</summary>
    private bool Alive(SimContext context, EntityId actor, in MovementOwner owner) =>
        owner.Group < 0 ||
        (_groups[owner.Group].TryReadRoot(context, actor, out var root) && root.Run == owner.Run &&
         root.Status is ActivityStatus.Running or ActivityStatus.Suspended or ActivityStatus.Ending);

    private sealed record Compiled(MovementPolicy Source, int Profile, double[] Speeds, int Locomotion)
    {
        public double Speed(int material) => material < 0 ? Source.Speed : Speeds[material];
    }
}

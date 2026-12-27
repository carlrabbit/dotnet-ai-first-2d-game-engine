using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Simulation;

namespace Engine.Navigation;

/// <summary>
/// Semantic time movement of actors over one navigation service. Each step reads committed state, proposes
/// every actor's straight or cornered sweep, resolves conflicts in entity order and commits the accepted
/// poses and every request's progression together.
/// </summary>
public sealed partial class MovementService
{
    private readonly NavigationService _navigation;
    private readonly ComponentStore<SpatialBody> _bodies;
    private readonly ActivityGroup[] _groups;
    private readonly Compiled[] _policies;
    private readonly double _largestRadius;

    private MovementService(
        NavigationService navigation,
        SimulationCoordinator clock,
        ComponentStore<Mover> movers,
        MovementPolicy[] policies,
        ActivityGroup[] groups)
    {
        _navigation = navigation;
        _bodies = navigation.Bodies;
        _groups = groups;
        Clock = clock;
        Movers = movers;
        _policies = [.. policies.Select(Compile)];
        _largestRadius = _policies.Max(p => p.Radius);
        DefineOperations();
    }

    public SimulationCoordinator Clock { get; }

    public ComponentStore<Mover> Movers { get; }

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
        params ActivityGroup[] activityGroups)
    {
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
        var service = new MovementService(navigation, clock, movers, list, [.. activityGroups]);
        service.Schedule = clock.AddFixedStep(service.Step, interval, clock.Now + interval);
        return service;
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
        if (!Positive(source.Speed) || source.Speed > 1e7 || !source.MaterialSpeeds.Values.All(Positive) || source.BlockedRetries < 0)
        {
            throw new SimulationException("movement.invalid", $"policy '{source.Name}': speeds are positive, retries not negative");
        }

        var profile = _navigation.ProfileIndex(source.Profile);
        var speeds = new double[_navigation.Content.Materials.Count];
        for (var m = 0; m < speeds.Length; m++)
        {
            speeds[m] = source.Speed * source.MaterialSpeeds.GetValueOrDefault(_navigation.Content.Materials[m], 1);
        }

        var definition = _navigation.Definition(profile);
        var role = _navigation.Catalog.Role(source.CollisionRole ?? definition.ObstructionRole);
        return new Compiled(source, profile, definition.Radius, speeds, role);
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

    /// <summary>Whether the owner can still release: its run has not been settled or replaced.</summary>
    private bool Alive(SimContext context, EntityId actor, in MovementOwner owner) =>
        owner.Group < 0 ||
        (_groups[owner.Group].TryReadRoot(context, actor, out var root) && root.Run == owner.Run &&
         root.Status is ActivityStatus.Running or ActivityStatus.Suspended or ActivityStatus.Ending);

    private sealed record Compiled(MovementPolicy Source, int Profile, int Radius, double[] Speeds, int CollisionRole)
    {
        public double Speed(int material) => material < 0 ? Source.Speed : Speeds[material];
    }
}

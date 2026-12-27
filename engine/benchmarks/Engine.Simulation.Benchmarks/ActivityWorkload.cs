using Engine.Gameplay;
using Engine.Gameplay.Activities;
using Engine.Gameplay.Examples;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The representative activity workload, shared by the direct measurement, the benchmarks and the allocation
/// test. Builders work in pairs on their own barricade; farmers each run their own machine. Both cycles take
/// four simulated seconds and are spread over 100 buckets, so one step advances 40 ms, one bucket's
/// activities finish and are started again, and every other actor is waiting. Each step also cancels one
/// builder pair and one farmer halfway, with their claim or receipt still held.
/// </summary>
public sealed class ActivityWorkload
{
    public const int Buckets = 100;

    private static readonly SimulationDuration Interval = SimulationDuration.FromMilliseconds(40);
    private static readonly SimulationDuration Strike = SimulationDuration.FromSeconds(2);
    private static readonly SimulationDuration Walk = SimulationDuration.FromSeconds(1);

    private readonly EntityId[] _builders;
    private readonly EntityId[] _sites;
    private readonly EntityId[] _farmers;
    private readonly EntityId[] _machines;
    private readonly EntityId _depot;
    private readonly Operation<EntityId, CommitResult> _demolish;
    private int _step;

    /// <param name="builders">A multiple of 200, or zero.</param>
    /// <param name="farmers">A multiple of 100, or zero.</param>
    public ActivityWorkload(int builders, int farmers)
    {
        World = new ActivityWorld();
        var sites = World.Barricades.Sites;
        _demolish = Composed.Atomic<EntityId>("workload.demolish", AccessSet.Of(Access.Write(sites)), (context, id) =>
        {
            context.Write(sites).Set(id, context.Read(sites).Get(id) with { Progress = 0 });
            return Decision.Commit;
        });
        _builders = new EntityId[builders];
        _sites = new EntityId[builders / 2];
        _farmers = new EntityId[farmers];
        _machines = new EntityId[farmers];
        _depot = World.SpawnDepot(long.MaxValue / 2);
        World.Clock.Setup(context =>
        {
            var synthesis = World.Synthesis;
            var recipeId = synthesis.Recipes.IdOf("fertilizer");
            var recipe = synthesis.Recipes[recipeId];
            for (var i = 0; i < _sites.Length; i++)
            {
                _sites[i] = context.CreateEntity();
                context.Write(sites).Add(_sites[i], new BarricadeSite(3, 0, default, default));
                _builders[2 * i] = context.CreateEntity();
                _builders[(2 * i) + 1] = context.CreateEntity();
            }

            for (var i = 0; i < farmers; i++)
            {
                _machines[i] = context.CreateEntity();
                context.Write(synthesis.Energy).Add(_machines[i], new(recipe.Energy, long.MaxValue / 2, long.MaxValue));
                context.Write(synthesis.Material).Add(_machines[i], new(recipe.Material, 0, long.MaxValue));
                context.Write(synthesis.Product).Add(_machines[i], new(recipe.Product, 0, long.MaxValue));
                context.Write(synthesis.Synthesizers).Add(_machines[i], new(recipeId, default, SynthesisOutcome.None, 0));
                _farmers[i] = context.CreateEntity();
                context.Write(synthesis.Material).Add(_farmers[i], new(recipe.Material, 0, long.MaxValue));
                context.Write(synthesis.Product).Add(_farmers[i], new(recipe.Product, 0, long.MaxValue));
            }

            return 0;
        });
    }

    public ActivityWorld World { get; }

    public long Started { get; private set; }

    public long Completed { get; private set; }

    public long Cancelled { get; private set; }

    /// <summary>Scheduled work run: activity wakeups, notifications, cleanup and synthesis completions.</summary>
    public long Dispatched { get; private set; }

    public long Stale { get; private set; }

    public (RequestStorage Construction, RequestStorage Synthesis, RequestStorage Completions) Storage => (
        World.Runtime.Groups[0].Storage,
        World.Runtime.Groups[1].Storage,
        World.Clock.Storage(World.Synthesis.Completions));

    public void Step()
    {
        var clock = World.Clock;
        var run = clock.AdvanceBy(Interval);
        Expect(run.Status == AdvanceStatus.Reached && run.Faulted == 0);
        Dispatched += run.Dispatched;
        Stale += run.Rejected;

        var bucket = _step % Buckets;
        var again = _step >= Buckets;
        var pairs = _sites.Length / Buckets;
        for (var i = bucket * pairs; i < (bucket + 1) * pairs; i++)
        {
            if (again)
            {
                Finished(_builders[2 * i]);
                Finished(_builders[(2 * i) + 1]);
                Expect(clock.Execute(_demolish, _sites[i]).Status != CommitStatus.Rejected);
            }

            Build(_builders[2 * i], _sites[i]);
            Build(_builders[(2 * i) + 1], _sites[i]);
        }

        var farmers = _farmers.Length / Buckets;
        for (var i = bucket * farmers; i < (bucket + 1) * farmers; i++)
        {
            if (again)
            {
                Finished(_farmers[i]);
            }

            var job = new FertilizeJob(_machines[i], _depot, 10, 1, Walk, default, SynthesisOutcome.None);
            Expect(clock.Execute(World.Fertilize.Start, new ActivityStart<FertilizeJob>(_farmers[i], job)).IsCommitted);
            Started++;
        }

        if (_step >= Buckets / 2)
        {
            var half = (_step - (Buckets / 2)) % Buckets;
            if (pairs > 0)
            {
                Cancel(_builders[2 * half * pairs]);
                Cancel(_builders[(2 * half * pairs) + 1]);
            }

            if (farmers > 0)
            {
                Cancel(_farmers[half * farmers]);
            }
        }

        _step++;
    }

    private static void Expect(bool held)
    {
        if (!held)
        {
            throw new InvalidOperationException("The workload did not behave as described.");
        }
    }

    private void Build(EntityId builder, EntityId site)
    {
        var job = new BarricadeJob(site, Strike, false);
        Expect(World.Clock.Execute(World.Build.Start, new ActivityStart<BarricadeJob>(builder, job)).IsCommitted);
        Started++;
    }

    private void Cancel(EntityId actor)
    {
        Expect(World.Clock.Execute(World.Runtime.Cancel, actor).IsCommitted);
        Cancelled++;
    }

    private void Finished(EntityId actor)
    {
        var status = World.Clock.Execute(World.Runtime.Status, actor);
        Expect(status is ActivityStatus.Completed or ActivityStatus.Cancelled);
        Completed += status == ActivityStatus.Completed ? 1 : 0;
    }
}

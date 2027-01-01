using Engine.Gameplay.Examples;
using Engine.Simulation;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The reference settlement, survivors and horde, warmed over its closed walk so that populations and
/// capacities have settled. Shared by the measurements and the allocation test.
/// </summary>
internal sealed class PerceptionWorkload
{
    /// <summary>One walk of the survivors there and back.</summary>
    public static readonly SimulationDuration Period = SimulationDuration.FromSeconds(8);

    public PerceptionWorkload(ExecutionMode mode = ExecutionMode.Parallel, int warmupPeriods = 3)
    {
        Mode = mode;
        World = new PerceptionWorld().Populate();
        for (var i = 0; i < warmupPeriods; i++)
        {
            Run(Period);
        }
    }

    public ExecutionMode Mode { get; }

    public PerceptionWorld World { get; }

    public void Run(SimulationDuration duration)
    {
        var result = World.Advance(duration, Mode);
        if (result.Status != AdvanceStatus.Reached || result.Faulted != 0 || result.Rejected != 0)
        {
            throw new InvalidOperationException($"{result.Status}, {result.Faulted} faulted, {result.Rejected} rejected");
        }
    }

    /// <summary>Records and reserved sizes that a warmed run keeps.</summary>
    public (int Shared, int Personal, int PersonalCapacity, int Members, int Buffers, int Detections, int Candidates) Retention()
    {
        var (shared, personal, capacity, members) = World.Clock.Execute(
            Operation.Define<int, (int, int, int, int)>("retention", AccessSet.Exclusive, (context, _) => (
                context.Read(World.Shared).Count,
                context.Read(World.Personal).Count,
                context.Read(World.Personal).Storage.Capacity,
                context.Read(World.Members).Count)),
            0);
        var scratch = World.SurvivorScratch.Concat(World.HordeScratch).Append(World.ScoutScratch).ToArray();
        return (shared, personal, capacity, members,
            World.Sightings.Sum(b => b.Capacity) + World.Reports.Capacity,
            scratch.Sum(s => s.Capacity),
            scratch.Sum(s => s.Candidates.Capacity));
    }
}

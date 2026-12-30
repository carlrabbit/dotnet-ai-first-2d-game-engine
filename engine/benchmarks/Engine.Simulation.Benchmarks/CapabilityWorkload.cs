using Engine.Gameplay;
using Engine.Gameplay.Examples;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The representative composed temporal workload, shared by the direct measurement and the allocation test.
/// <c>population</c> synthesizers run in 100 staggered buckets and as many characters hold a lit torch. One
/// step advances 30 ms: one bucket's runs complete (the recipe takes 3 s) and are started again, one of them
/// is also refused while busy, cancelled and restarted, and every second the drain visits all torches.
/// </summary>
public sealed class CapabilityWorkload
{
    public const int Buckets = 100;

    private static readonly SimulationDuration Interval = SimulationDuration.FromMilliseconds(30);
    private static readonly long Plenty = long.MaxValue / 2;
    private static readonly long Capacity = long.MaxValue;

    private readonly EntityId[] _machines;
    private int _step;

    public CapabilityWorkload(int population)
    {
        Game = new ReferenceGame();
        var synthesis = Game.Synthesis;
        var light = Game.Light;
        _machines = new EntityId[population];
        Game.Clock.Setup(context =>
        {
            var recipeId = synthesis.Recipes.IdOf("fertilizer");
            var recipe = synthesis.Recipes[recipeId];
            var torchId = light.Lights.IdOf("torch");
            for (var i = 0; i < population; i++)
            {
                var machine = _machines[i] = context.CreateEntity();
                context.Write(synthesis.Energy).Add(machine, new(recipe.Energy, Plenty, Capacity));
                context.Write(synthesis.Material).Add(machine, new(recipe.Material, Plenty, Capacity));
                context.Write(synthesis.Product).Add(machine, new(recipe.Product, 0, Capacity));
                context.Write(synthesis.Synthesizers).Add(machine, new(recipeId, default, SynthesisOutcome.None, 0));

                var torch = context.CreateEntity();
                context.Write(light.Flashlights).Add(torch, new(torchId, true));
                context.Write(light.Battery).Add(torch, new(light.Lights[torchId].Battery, Plenty, Capacity));
                Game.Items.Initialize(context, torch, new(0, SurvivalLight.HandBit));
                var holder = context.CreateEntity();
                Game.Items.Initialize(context, holder, container: new(0, SurvivalLight.HandBit));
                if (!light.EquipLight.Invoke(context, new(holder, torch)).Succeeded())
                {
                    throw new InvalidOperationException("A torch was not equipped.");
                }
            }

            return 0;
        });
    }

    public ReferenceGame Game { get; }

    public IReadOnlyList<EntityId> Machines => _machines;

    public long Completed { get; private set; }

    public long Started { get; private set; }

    public long Cancelled { get; private set; }

    public long Refused { get; private set; }

    public RequestStorage Storage => Game.Clock.Storage(Game.Synthesis.Completions);

    public void Step()
    {
        var clock = Game.Clock;
        var synthesis = Game.Synthesis;
        var run = clock.AdvanceBy(Interval);
        if (run.Status != AdvanceStatus.Reached || run.Faulted != 0)
        {
            throw new InvalidOperationException(run.Status.ToString());
        }

        // Drain occurrences are dispatched too; synthesis completions are counted from the queue's handler.
        var bucket = _step % Buckets;
        var size = _machines.Length / Buckets;
        var due = _step >= Buckets ? size : 0;
        var drains = run.Dispatched - due;
        if (drains is < 0 or > 1 || run.Rejected != 0)
        {
            throw new InvalidOperationException($"Expected {due} completions, dispatched {run.Dispatched}, refused {run.Rejected}.");
        }

        Completed += due;
        for (var i = bucket * size; i < (bucket + 1) * size; i++)
        {
            Expect(clock.Execute(synthesis.Start, _machines[i]).IsCommitted);
            Started++;
        }

        var one = _machines[bucket * size];
        Expect(!clock.Execute(synthesis.Start, one).IsCommitted);
        Expect(clock.Execute(synthesis.Cancel, one).IsCommitted);
        Expect(clock.Execute(synthesis.Start, one).IsCommitted);
        Refused++;
        Cancelled++;
        Started++;
        _step++;
    }

    private static void Expect(bool held)
    {
        if (!held)
        {
            throw new InvalidOperationException("The workload did not behave as described.");
        }
    }
}

using Engine.Gameplay.Examples;
using Engine.Gameplay.Needs;

namespace Engine.Simulation.Benchmarks;

/// <summary>
/// The representative needs workload, shared by the direct measurement, the benchmarks and the allocation
/// tests. <c>population</c> characters have hunger, exercise and social need. Time alone does no work for
/// them. One active step advances a second and, for the next <see cref="Batch"/> characters: reads three
/// needs, estimates a meal, eats, exercises, changes the hunger pace (a rebase), meets in pairs, and takes and
/// releases one temporary condition.
/// </summary>
public sealed class NeedWorkload
{
    public const int Batch = 100;

    private static readonly SimulationDuration Second = SimulationDuration.FromSeconds(1);

    private readonly EntityId[] _characters;
    private int _step;

    public NeedWorkload(int population)
    {
        World = new NeedsWorld();
        _characters = new EntityId[population];
        World.Clock.Setup(context =>
        {
            var food = World.Resources.IdOf("food");
            var steady = World.Appetites.IdOf("steady");
            var ravenous = World.Appetites.IdOf("ravenous");
            for (var i = 0; i < population; i++)
            {
                var id = _characters[i] = context.CreateEntity();
                context.Write(World.Hunger.Store).Add(id, new(i % 2 == 0 ? steady : ravenous, i % 50, 1, default));
                context.Write(World.Exercise.Store).Add(id, new(i % 40, 0.000_05, default, 1));
                context.Write(World.Social.Store).Add(id, new(i % 30, default, default, 1));
                context.Write(World.Food).Add(id, new(food, long.MaxValue / 2, long.MaxValue));
            }

            return 0;
        });
    }

    public NeedsWorld World { get; }

    public int Population => _characters.Length;

    public long Reads { get; private set; }

    public long Estimates { get; private set; }

    public long Commands { get; private set; }

    public RequestStorage Storage => World.Runtime.Groups[0].Storage;

    /// <summary>Advances semantic time only; returns the work that was dispatched, which needs none.</summary>
    public int Advance(SimulationDuration duration)
    {
        var run = World.Clock.AdvanceBy(duration);
        Expect(run.Status == AdvanceStatus.Reached && run.Faulted == 0);
        return run.Dispatched;
    }

    /// <summary>
    /// Reads every need of every character and compares it with the closed form of its initial values. Only
    /// valid before the first <see cref="Step"/>.
    /// </summary>
    public void VerifyUntouched()
    {
        var clock = World.Clock;
        var seconds = clock.Now.Ticks / 1e6;
        for (var i = 0; i < _characters.Length; i++)
        {
            var id = _characters[i];
            Close(clock.Execute(World.Hunger.Read, new NeedQuery(id)), Math.Min(100, (i % 50) + ((i % 2 == 0 ? 0.003 : 0.008) * seconds)));
            Close(clock.Execute(World.Exercise.Read, new NeedQuery(id)), 100 - ((100 - (i % 40)) * Math.Exp(-0.000_05 * seconds)));
            Close(clock.Execute(World.Social.Read, new NeedQuery(id)), Math.Min(100, (i % 30) + (0.001 * seconds) + (0.000_000_05 * seconds * seconds)));
            Reads += 3;
        }
    }

    public void Step()
    {
        Expect(Advance(Second) == 0);
        var clock = World.Clock;
        var batches = _characters.Length / Batch;
        var first = (_step % batches) * Batch;
        // Alternates from one visit of a character to the next, so that every change is a change.
        var pace = new HungerPace((_step / batches) % 2 == 0 ? 1.5 : 1);
        for (var i = first; i < first + Batch; i++)
        {
            var id = _characters[i];
            Expect(clock.Execute(World.Hunger.Read, new NeedQuery(id)).IsAvailable);
            Expect(clock.Execute(World.Exercise.Read, new NeedQuery(id)).IsAvailable);
            Expect(clock.Execute(World.Social.Read, new NeedQuery(id)).IsAvailable);
            Reads += 3;
            Expect(clock.Execute(World.Hunger.Estimate, new NeedEstimateQuery<Nutrition>(id, new(2), clock.Now + Second)).IsAvailable);
            Estimates++;
            Expect(clock.Execute(World.Eat, new Meal(id, id, 10)).IsCommitted);
            Expect(clock.Execute(World.Exercise.Satisfy, new NeedSatisfaction<Workout>(id, new(2))).IsCommitted);
            Expect(clock.Execute(World.Hunger.Change, new NeedChange<HungerPace>(id, pace)).IsCommitted);
            Commands += 3;
        }

        for (var i = first; i < first + Batch; i += 2)
        {
            Expect(clock.Execute(World.Meet, new Meeting(_characters[i], _characters[i + 1], 5)).IsCommitted);
            Commands++;
        }

        var one = _characters[first];
        Expect(clock.Execute(World.Social.Hold, new NeedHoldRequest<Company>(one, 1, new(0.25))).IsCommitted);
        Expect(clock.Execute(World.Social.Release, new NeedRelease(one, 1)).IsCommitted);
        Commands += 2;
        _step++;
    }

    /// <summary>Members of the hunger, exercise, social and temporary condition stores. Allocates.</summary>
    public (int Hunger, int Exercise, int Social, int Held) Members() => World.Clock.Setup(context =>
    {
        int hunger = 0, exercise = 0, social = 0, held = 0;
        foreach (var _ in context.Read(World.Hunger.Store))
        {
            hunger++;
        }

        foreach (var _ in context.Read(World.Exercise.Store))
        {
            exercise++;
        }

        foreach (var _ in context.Read(World.Social.Store))
        {
            social++;
        }

        foreach (var _ in context.Read(World.Social.Holds))
        {
            held++;
        }

        return (hunger, exercise, social, held);
    });

    private static void Close(NeedReading reading, double expected) =>
        Expect(reading.IsAvailable && Math.Abs(reading.Deprivation - expected) <= 1e-9);

    private static void Expect(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("The workload did not behave as described.");
        }
    }
}

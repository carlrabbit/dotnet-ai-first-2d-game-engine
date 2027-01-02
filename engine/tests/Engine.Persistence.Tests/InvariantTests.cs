using Engine.Simulation;

namespace Engine.Persistence.Tests;

internal enum Shade : byte
{
    Dim = 1,
    Bright = 2,
}

[Flags]
internal enum Habits : short
{
    Walks = 1,
    Sleeps = 4,
}

/// <summary>A number with a type of its own: no members, every value is legal.</summary>
internal enum Serial : ushort;

internal readonly record struct Look(Shade Shade, Habits Habits, Serial Serial);

/// <summary>Enum values in a component, in a sequence and in request arguments, and requests due together.</summary>
internal sealed class Gallery : IPersistentGame
{
    private readonly ComponentStore<Look> _looks;
    private readonly SequenceStore<Shade> _history;
    private readonly RequestQueue<Shade> _calls;
    private readonly ComponentStore<long> _heard;

    public Gallery()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _looks = world.RegisterComponent<Look>("looks");
        _history = world.RegisterSequence<Shade>("history");
        _heard = world.RegisterComponent<long>("heard");
        _calls = Clock.RegisterRequests<Shade>("calls");
        Clock.Handle(_calls, Operation.Define<Shade, CommitResult>(
            "call.answer",
            AccessSet.Of(Access.Write(_heard)),
            (context, shade) =>
            {
                var heard = context.Write(_heard);
                foreach (var id in context.Read(_heard))
                {
                    heard.Set(id, (heard.Get(id) * 10) + (int)shade);
                }

                return context.Atomic(0, static (_, _) => Decision.Commit);
            }));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_looks);
        save.Saved(_history);
        save.Saved(_heard);
        save.Saved(_calls);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Gallery Populate(Look look)
    {
        Clock.Setup(context =>
        {
            var id = context.CreateEntity();
            context.Write(_looks).Add(id, look);
            context.Write(_heard).Add(id, 0);
            context.Write(_history).Attach(id);
            context.Write(_history).Append(id, Shade.Bright);
            context.Write(_history).Append(id, default);
            return 0;
        });
        var due = Clock.Now + SimulationDuration.FromSeconds(5);
        foreach (var shade in (Shade[])[Shade.Bright, Shade.Dim, Shade.Bright, Shade.Dim, Shade.Dim])
        {
            Clock.Schedule(_calls, due, shade);
        }

        return this;
    }

    public long Heard => Clock.Setup(context =>
    {
        long heard = 0;
        foreach (var id in context.Read(_heard))
        {
            heard = context.Read(_heard).Get(id);
        }

        return heard;
    });
}

/// <summary>Files that are well formed and say something no running world can hold.</summary>
public class InvariantTests
{
    // A request record: generation, pending, insertion number, then due, order, correlation and the argument.
    private const int Insertion = 5;
    private const int Due = 13;

    private static string Saved(Folder folder, Look? look = null) =>
        new Gallery().Populate(look ?? new(Shade.Dim, Habits.Walks | Habits.Sleeps, (Serial)40_000)).SaveOnce(folder);

    private static async Task Refused(string path, Action<string> tamper, string code, string store)
    {
        tamper(path);
        var bytes = await File.ReadAllBytesAsync(path);
        var running = new Gallery().Populate(new(Shade.Dim, default, default));
        var expected = WorldDump.Of(running.Clock);

        var result = SavedGame.Load(path, () => new Gallery());

        await Assert.That(result.Game).IsNull();
        await Assert.That(result.Issues.Any(i => i.Code == code && i.Store == store)).IsTrue();
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(bytes);
        await Assert.That(WorldDump.Of(running.Clock)).IsEqualTo(expected);
    }

    private static Action<string> Change(string store, int at, params byte[] value) => path => Tamper.Record(path, store, data =>
    {
        value.CopyTo(data, at);
        return data;
    });

    [Test]
    public async Task Legal_values_load_and_requests_due_together_keep_their_order()
    {
        using var folder = new Folder();
        var original = new Gallery().Populate(new(default, default, (Serial)65_535));
        var path = original.SaveOnce(folder);

        var loaded = Saves.Loaded(path, () => new Gallery());
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(6));
        original.Clock.AdvanceBy(SimulationDuration.FromSeconds(6));

        await Assert.That(loaded.Heard).IsEqualTo(21_211L);
        await Assert.That(loaded.Heard).IsEqualTo(original.Heard);
        Saves.Loaded(Saved(folder), () => new Gallery());
    }

    [Test]
    [Arguments(0L)]
    [Arguments(-1L)]
    public async Task A_request_due_at_or_before_the_saved_instant_is_refused(long microseconds)
    {
        using var folder = new Folder();

        await Refused(Saved(folder), Change("calls", Due, BitConverter.GetBytes(microseconds)), "state.invalid", "calls");
    }

    [Test]
    public async Task Two_requests_with_one_insertion_number_are_refused()
    {
        using var folder = new Folder();

        await Refused(Saved(folder), Change("calls", Insertion, BitConverter.GetBytes(3L)), "file.damaged", "calls");
    }

    [Test]
    [Arguments("looks", 4, new byte[] { 3 })]
    [Arguments("looks", 5, new byte[] { 2, 0 })]
    [Arguments("looks", 5, new byte[] { 0, 128 })]
    [Arguments("history", 9, new byte[] { 200 })]
    [Arguments("calls", 33, new byte[] { 9 })]
    public async Task A_value_its_enum_does_not_define_is_refused(string store, int at, byte[] value)
    {
        using var folder = new Folder();

        await Refused(Saved(folder), Change(store, at, value), "state.invalid", store);
    }
}

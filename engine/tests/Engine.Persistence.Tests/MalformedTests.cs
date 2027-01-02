using System.Buffers.Binary;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>A handle kept in a component, so that a save holds a reference to a request.</summary>
internal sealed class Pager : IPersistentGame
{
    private readonly ComponentStore<RequestHandle> _waiting;
    private readonly RequestQueue<int> _calls;
    private readonly RequestQueue<int> _other;

    public Pager()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _waiting = world.RegisterComponent<RequestHandle>("waiting");
        _calls = Clock.RegisterRequests<int>("calls");
        _other = Clock.RegisterRequests<int>("other");
        var answer = Operation.Define<int, CommitResult>(
            "answer", AccessSet.Of(), static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit));
        Clock.Handle(_calls, answer);
        Clock.Handle(_other, answer);
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_waiting);
        save.Saved(_calls);
        save.Saved(_other);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Pager Populate()
    {
        var handle = Clock.Schedule(_calls, Clock.Now + SimulationDuration.FromSeconds(60), 1);
        Clock.Schedule(_other, Clock.Now + SimulationDuration.FromSeconds(60), 2);
        Clock.Setup(context =>
        {
            context.Write(_waiting).Add(context.CreateEntity(), handle);
            return 0;
        });
        return this;
    }
}

/// <summary>Files whose checksums are right and whose content is not. Each is refused with an issue.</summary>
public class MalformedTests
{
    private static async Task Refused<TGame>(string path, Func<TGame> compose, string code)
        where TGame : class, IPersistentGame
    {
        var before = await File.ReadAllBytesAsync(path);
        var result = SavedGame.Load(path, compose);

        await Assert.That(result.Game).IsNull();
        await Assert.That(result.Issues.Select(i => i.Code)).Contains(code);
        await Assert.That(await File.ReadAllBytesAsync(path)).IsEquivalentTo(before);
    }

    private static byte[] Set(byte[] data, int at, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
        return data;
    }

    [Test]
    [Arguments("values", "short", "file.damaged")]
    [Arguments("values", "trailing", "file.damaged")]
    [Arguments("values", "generation", "file.damaged")]
    [Arguments("lists", "negative count", "file.damaged")]
    [Arguments("lists", "huge count", "file.damaged")]
    [Arguments("lists", "class", "file.damaged")]
    [Arguments("lists", "short", "file.damaged")]
    [Arguments("@entities", "generation", "state.invalid")]
    [Arguments("@entities", "short", "file.damaged")]
    public async Task A_wrong_record_is_refused(string store, string what, string code)
    {
        using var folder = new Folder();
        var game = new Field().Add(10);
        game.AppendMany(0, 5);
        var path = game.SaveOnce(folder);
        Tamper.Record(path, store, data => what switch
        {
            "short" => data[..2],
            "trailing" => [.. data, 0],
            "generation" => Set(data, 0, 77),
            "negative count" => Set(data, 5, -1),
            "huge count" => Set(data, 5, int.MaxValue),
            _ => [.. data[..4], 60, .. data[5..]],
        });

        await Refused(path, () => new Field(), code);
    }

    [Test]
    [Arguments("DELETE FROM record WHERE store_id = 0 AND record_key = 3", "file.damaged")]
    [Arguments("UPDATE record SET record_key = 500 WHERE record_key = 3 AND store_id <> 0", "file.damaged")]
    [Arguments("UPDATE meta SET value = -5 WHERE key = 'now'", "file.damaged")]
    [Arguments("UPDATE meta SET value = 'seven' WHERE key = 'point'", "file.damaged")]
    [Arguments("UPDATE store SET name = 'other' WHERE name = '@entities'", "file.damaged")]
    [Arguments("UPDATE store SET kind = 'Nonsense' WHERE name = 'values'", "file.damaged")]
    [Arguments("DELETE FROM section", "file.damaged")]
    [Arguments("UPDATE record SET payload = 'text' WHERE record_key = 3", "file.damaged")]
    public async Task A_wrong_table_is_refused(string sql, string code)
    {
        using var folder = new Folder();
        var path = new Field().Add(10).SaveOnce(folder);
        Tamper.Execute(path, sql);

        await Refused(path, () => new Field(), code);
    }

    [Test]
    [Arguments(new byte[] { 1, 0 })]
    [Arguments(new byte[] { 5, 0, 0, 0 })]
    [Arguments(new byte[] { 1, 0, 0, 0, 255, 255, 255, 127 })]
    [Arguments(new byte[] { 0, 0, 0, 0, 9 })]
    public async Task A_malformed_schedule_is_refused(byte[] section)
    {
        using var folder = new Folder();
        var path = new Field().Add(10).SaveOnce(folder);
        Tamper.Execute(path, "UPDATE section SET data = $data, crc = $crc", ("$data", section), ("$crc", Format.Crc(section)));

        await Refused(path, () => new Field(), "file.damaged");
    }

    [Test]
    [Arguments("generation")]
    [Arguments("queue")]
    public async Task A_request_that_was_never_issued_is_refused(string what)
    {
        using var folder = new Folder();
        var path = new Pager().Populate().SaveOnce(folder);
        await Assert.That(SavedGame.Load(path, () => new Pager()).Issues).IsEmpty();

        // The record is the owner's generation and the handle: queue, slot, generation.
        Tamper.Record(path, "waiting", data => what == "generation" ? Set(data, 12, 999) : Set(data, 4, 40));

        await Refused(path, () => new Pager(), "file.damaged");
    }
}

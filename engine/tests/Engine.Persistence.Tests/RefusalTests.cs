using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>A small game that can be brought into every state a save refuses.</summary>
internal sealed class Awkward : IPersistentGame
{
    private readonly ComponentStore<EntityId> _friends;
    private readonly ComponentStore<int> _handoff;
    private readonly RequestQueue<int> _work;
    private readonly string? _finding;

    public Awkward(string? finding = null)
    {
        _finding = finding;
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _friends = world.RegisterComponent<EntityId>("friends");
        _handoff = world.RegisterComponent<int>("handoff");
        _work = Clock.RegisterRequests<int>("work");
        Clock.Handle(_work, Operation.Define<int, CommitResult>(
            "work.do",
            AccessSet.Of(),
            (context, number) => number < 0
                ? throw new InvalidOperationException("injected fault")
                : context.Atomic(0, static (_, _) => Decision.Commit)));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_friends);
        save.Scratch(_handoff);
        save.Saved(_work);
        save.Check(_ => _finding is null ? [] : [_finding]);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public EntityId Befriend(EntityId friend = default) => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        context.Write(_friends).Add(id, friend);
        return id;
    });

    public void Hand(int? value) => Clock.Setup(context =>
    {
        var handoff = context.Write(_handoff);
        foreach (var id in context.Read(_friends))
        {
            if (value is { } number)
            {
                handoff.Add(id, number);
            }
            else
            {
                handoff.Remove(id);
            }

            break;
        }

        return 0;
    });

    public void Work(int number) => Clock.Schedule(_work, Clock.Now, number);
}

public class RefusalTests
{
    [Test]
    public async Task A_save_waits_for_the_instant_to_settle_and_finish_says_so_at_once()
    {
        using var folder = new Folder();
        var game = new Awkward();
        using var session = PersistenceSession.Attach(game, folder.Options());
        game.Work(1);
        var ticket = session.Save(folder.File("game.save"));
        var asked = System.Diagnostics.Stopwatch.StartNew();

        await Assert.That(session.Finish(ticket, TimeSpan.FromMinutes(1))).IsFalse();
        await Assert.That(asked.Elapsed).IsLessThan(TimeSpan.FromSeconds(30));
        await Assert.That(ticket.State).IsEqualTo(SaveState.Pending);
        await Assert.That(ticket.Instant).IsNull();

        game.Clock.AdvanceBy(SimulationDuration.Zero);
        await Assert.That(session.Finish(ticket, TimeSpan.FromSeconds(30))).IsTrue();
        await Assert.That((ticket.State, ticket.Instant)).IsEqualTo((SaveState.Saved, (SimulationInstant?)game.Clock.Now));
    }

    [Test]
    public async Task A_world_with_an_unacknowledged_fault_is_not_saved()
    {
        using var folder = new Folder();
        var game = new Awkward();
        using var session = PersistenceSession.Attach(game, folder.Options());
        game.Work(-1);
        var waiting = session.Save(folder.File("game.save"));
        game.Clock.AdvanceBy(SimulationDuration.Zero);
        session.Stream(64 * 1024);
        var asked = session.Save(folder.File("game.save"));

        await Assert.That(waiting.Error!.Code).IsEqualTo("save.faulted");
        await Assert.That(asked.Error!.Code).IsEqualTo("save.faulted");

        game.Clock.Acknowledge();
        game.Clock.AdvanceBy(SimulationDuration.Zero);
        session.Save(folder.File("game.save"), expectSaved: true);
    }

    [Test]
    public async Task A_scratch_store_that_is_not_empty_stops_the_closing()
    {
        using var folder = new Folder();
        var game = new Awkward();
        using var session = PersistenceSession.Attach(game, folder.Options());
        game.Befriend();
        game.Hand(5);
        var ticket = session.Save(folder.File("game.save"));

        await Assert.That(ticket.Error!.Code).IsEqualTo("store.scratch");
        await Assert.That(session.Stream(64 * 1024).Error!.Code).IsEqualTo("store.scratch");

        game.Hand(null);
        session.Save(folder.File("game.save"), expectSaved: true);
        await Assert.That(session.Stream(0).Error).IsNull();
    }

    [Test]
    public async Task An_id_of_another_world_is_not_written()
    {
        using var folder = new Folder();
        var stranger = new Awkward().Befriend();
        var game = new Awkward();
        using var session = PersistenceSession.Attach(game, folder.Options());
        game.Befriend(stranger);
        var ticket = session.Save(folder.File("game.save"));
        session.Finish(ticket, TimeSpan.FromSeconds(30));

        await Assert.That(ticket.Error!.Code).IsEqualTo("id.foreign");
        await Assert.That(session.Stream(0).Error!.Code).IsEqualTo("id.foreign");
        await Assert.That(File.Exists(folder.File("game.save"))).IsFalse();
        await Assert.That(game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1)).Status).IsEqualTo(AdvanceStatus.Reached);
    }

    [Test]
    public async Task A_declared_check_rejects_a_load()
    {
        using var folder = new Folder();
        var path = new Awkward().SaveOnce(folder);
        var result = SavedGame.Load(path, () => new Awkward("two friends too many"));

        await Assert.That(result.Game).IsNull();
        await Assert.That(result.Issues.Single().Code).IsEqualTo("state.invalid");
        await Assert.That(result.Issues.Single().Message).IsEqualTo("two friends too many");
    }
}

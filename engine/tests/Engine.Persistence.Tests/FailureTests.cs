using Engine.Gameplay.Activities;
using Engine.Gameplay.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Storage that is not there, and activities that were left waiting by a fault.</summary>
public class FailureTests
{
    private static readonly SimulationDuration Step = SimulationDuration.FromMilliseconds(10);

    [Test]
    public async Task An_attach_that_cannot_create_its_file_leaves_the_game_as_it_was()
    {
        using var folder = new Folder();
        await File.WriteAllTextAsync(folder.Recovery, "a file where the directory should be");
        var game = new Field().Add(10);

        var refused = Assert.Throws<PersistenceException>(() => PersistenceSession.Attach(game, folder.Options()));

        await Assert.That(refused.Issues.Single().Code).IsEqualTo("file.write");
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
        File.Delete(folder.Recovery);
        using var session = PersistenceSession.Attach(game, folder.Options());
        session.Settle();
    }

    [Test]
    public async Task A_first_point_that_cannot_be_written_keeps_the_old_file_and_is_retried()
    {
        using var folder = new Folder();
        var failing = false;
        var old = new Field().Add(10);
        var first = PersistenceSession.Attach(old, folder.Options());
        first.Settle();
        first.Dispose();
        var found = SavedFile.FindRecovery(folder.Recovery).Single();
        var game = Saves.Loaded(found.Path, () => new Field());
        failing = true;
        using var session = PersistenceSession.Attach(
            game, folder.Options(s =>
            {
                if (failing && s == "write")
                {
                    throw new IOException("the disk is gone");
                }
            }),
            replaces: found);

        var status = session.PumpUntil(s => s.Issue is not null && s.Writer != WriterState.Writing);
        await Assert.That((status.Recoverable, status.Issue!.Code, status.SinceCommit)).IsEqualTo((false, "file.write", (TimeSpan?)null));
        await Assert.That(game.Clock.AdvanceBy(Step).Status).IsEqualTo(AdvanceStatus.Reached);
        await Assert.That(session.Status.Lag).IsEqualTo(Step);
        await Assert.That(File.Exists(found.Path)).IsTrue();

        failing = false;
        session.PumpUntil(s => s is { Recoverable: true, Issue: null, Writer: WriterState.Idle });
        await Assert.That(File.Exists(found.Path)).IsFalse();
        await Assert.That(session.Status.SinceCommit).IsNotNull();
    }

    private static ActivityLab Lab() => new(l => Activity.Define<LabJob>("lab.gate", b => b
        .Command(l.Bump, static (actor, _) => actor)
        .WaitFor(l.GateOpen())
        .Command(l.Bump, static (actor, _) => actor)));

    private sealed class LabGame(ActivityLab lab) : IPersistentGame
    {
        public ActivityLab Lab { get; } = lab;

        public SimulationCoordinator Clock => Lab.Clock;

        public void Declare(SaveDeclaration save)
        {
            save.Saved(Lab.Tallies);
            save.Saved(Lab.Gates);
            Lab.Runtime.Declare(save);
        }

        public void AfterLoad(SimContext context)
        {
        }
    }

    [Test]
    public async Task A_wait_whose_wakeup_was_lost_to_a_fault_loads_and_can_still_be_recovered()
    {
        using var folder = new Folder();
        var lab = Lab();
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();
        var healthy = new LabGame(lab).SaveOnce(folder, "healthy.save");

        lab.Change(gate, g => g with { Explode = true });
        lab.Do(lab.Open, gate);
        await Assert.That(lab.Run().Status).IsEqualTo(AdvanceStatus.Faulted);
        var game = new LabGame(lab);
        using (var session = PersistenceSession.Attach(game, folder.Options()))
        {
            var refused = session.Save(folder.File("faulted.save"));
            await Assert.That(refused.Error!.Code).IsEqualTo("save.faulted");
            lab.Clock.Acknowledge();
            lab.Change(gate, g => g with { Explode = false });
            session.Save(folder.File("stranded.save"), expectSaved: true);
            session.End();
        }

        // The healthy wait of the earlier save is woken by the gate that opens now.
        var waiting = Saves.Loaded(healthy, () => new LabGame(Lab())).Lab;
        await Assert.That(waiting.Runtime.Recover(actor with { }).Reason is not null).IsTrue();

        var stranded = Saves.Loaded(folder.File("stranded.save"), () => new LabGame(Lab())).Lab;
        var owner = stranded.Only();
        await Assert.That(stranded.Run().Dispatched).IsEqualTo(0);
        await Assert.That(stranded.Runtime.Recover(owner).IsCommitted).IsTrue();
        stranded.Run();
        await Assert.That(stranded.Status(owner)).IsEqualTo(ActivityStatus.Completed);
        await Assert.That(stranded.Of(owner).Value).IsEqualTo(2L);
    }
}

internal static class LabExtensions
{
    public static EntityId Only(this ActivityLab lab) => lab.Clock.Setup(context =>
    {
        EntityId found = default;
        foreach (var id in context.Read(lab.Tallies))
        {
            found = id;
        }

        return found;
    });
}

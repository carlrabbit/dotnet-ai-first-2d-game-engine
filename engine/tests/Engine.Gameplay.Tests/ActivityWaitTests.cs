using Engine.Gameplay.Activities;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

public sealed class ActivityWaitTests
{
    [Test]
    public async Task SuspensionKeepsTheRemainingDelayButNotAWorldDeadline()
    {
        var delayed = new ActivityLab(l => Activity.Define<LabJob>("lab.delay", b => b
            .Wait(static (_, job) => job.Time)
            .Command(l.Bump, static (actor, _) => actor)));
        var dated = new ActivityLab(l => Activity.Define<LabJob>("lab.date", b => b
            .WaitUntil(static (_, job) => SimulationInstant.Zero + job.Time)
            .Command(l.Bump, static (actor, _) => actor)));
        var worker = delayed.Actor();
        var sleeper = dated.Actor();
        delayed.Start(worker, delayed.NewGate(), seconds: 10);
        dated.Start(sleeper, dated.NewGate(), seconds: 10);
        delayed.RunSeconds(4);
        dated.RunSeconds(4);

        var suspended = delayed.Do(delayed.Runtime.Suspend, worker);
        dated.Do(dated.Runtime.Suspend, sleeper);
        var owed = delayed.Inspect(worker)!.Branches[0].Remaining;
        var twice = delayed.Do(delayed.Runtime.Suspend, worker).Reason;
        delayed.RunSeconds(100);
        dated.RunSeconds(100);
        var meanwhile = (delayed.Of(worker).Value, dated.Of(sleeper).Value, delayed.Group.Storage.Pending);
        delayed.Do(delayed.Runtime.Resume, worker);
        dated.Do(dated.Runtime.Resume, sleeper);
        dated.Run();
        var passed = dated.Of(sleeper).Value;
        delayed.Run(6_000_000 - 1);
        var early = delayed.Of(worker).Value;
        delayed.Run(1);

        await Assert.That(suspended.IsCommitted).IsTrue();
        await Assert.That((owed, twice)).IsEqualTo((Seconds(6), ActivityRejection.NotRunning));
        await Assert.That(meanwhile).IsEqualTo((0L, 0L, 0));
        await Assert.That((passed, early, delayed.Of(worker).Value)).IsEqualTo((1L, 0L, 1L));
    }

    [Test]
    public async Task NotificationsAreReasonsToLookAgainAndOnlyForTheWaitTheyName()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.gate", b => b
            .WaitFor(l.GateOpen())
            .Command(l.Bump, static (actor, _) => actor)));

        // Already true: no registration. Opened before the first evaluation: nobody to tell, still seen.
        var (early, before, open, closed) = (lab.Actor(), lab.Actor(), lab.NewGate(open: true), lab.NewGate());
        lab.Start(early, open);
        lab.Start(before, closed);
        lab.Do(lab.Open, closed);
        lab.Run();
        var immediately = (lab.Status(early), lab.Status(before), lab.State(open).Listener.IsNone);

        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();
        var first = lab.State(gate).Listener;
        // Duplicates while the predicate is false: reevaluated, still registered, nothing done.
        lab.Clock.Execute(lab.Nudge, first);
        lab.Clock.Execute(lab.Nudge, first);
        var falsely = lab.Run();
        var still = (lab.Status(actor), lab.State(gate).Listener == first, lab.Of(actor).Value);

        lab.Do(lab.Runtime.Cancel, actor);
        var withdrawn = lab.State(gate).Listener.IsNone;
        lab.Start(actor, gate);
        lab.Run();
        var second = lab.State(gate).Listener;
        lab.Clock.Execute(lab.Nudge, first);
        var stale = lab.Run();

        // A suspended waiter is not registered and ignores what it was once told to expect.
        lab.Do(lab.Runtime.Suspend, actor);
        var unregistered = lab.State(gate).Listener.IsNone;
        lab.Clock.Execute(lab.Nudge, second);
        var ignored = lab.Run();
        lab.Do(lab.Runtime.Resume, actor);
        lab.Run();
        var third = lab.State(gate).Listener;
        lab.Do(lab.Open, gate);
        lab.Run();
        var opened = (lab.Status(actor), lab.Of(actor).Value, lab.State(gate).Listener.IsNone);
        lab.Clock.Execute(lab.Nudge, third);
        var late = lab.Run();

        await Assert.That(immediately).IsEqualTo((ActivityStatus.Completed, ActivityStatus.Completed, true));
        await Assert.That((falsely.Dispatched, falsely.Rejected)).IsEqualTo((2, 0));
        await Assert.That(still).IsEqualTo((ActivityStatus.Running, true, 0L));
        await Assert.That(withdrawn && unregistered).IsTrue();
        await Assert.That(second.Ticket).IsGreaterThan(first.Ticket);
        await Assert.That((stale.Rejected, ignored.Rejected, late.Rejected)).IsEqualTo((1, 1, 1));
        await Assert.That(opened).IsEqualTo((ActivityStatus.Completed, 1L, true));
        await Assert.That(lab.Group.Storage.Pending).IsEqualTo(0);
    }

    [Test]
    public async Task RecoveryRefusesAHealthyWaitAndRevivesOneWhoseNotificationFaulted()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.gate", b => b
            .Command(l.Bump, static (actor, _) => actor)
            .WaitFor(l.GateOpen())
            .Command(l.Bump, static (actor, _) => actor)));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);
        lab.Run();
        var registered = lab.Runtime.Recover(actor).Reason;
        // A handled notification that found nothing leaves the wait as healthy as before.
        lab.Clock.Execute(lab.Nudge, lab.State(gate).Listener);
        lab.Run();
        var reevaluated = (lab.Runtime.Recover(actor).Reason, lab.Group.Storage.Pending);

        lab.Change(gate, g => g with { Explode = true });
        lab.Do(lab.Open, gate);
        var faulted = lab.Run();
        lab.Clock.Acknowledge();
        lab.Change(gate, g => g with { Explode = false });
        var stranded = (lab.Run().Dispatched, lab.Status(actor), lab.Of(actor).Value, lab.Inspect(actor)!.Branches[0].WakePending);
        var recovered = lab.Runtime.Recover(actor);
        var duplicate = lab.Runtime.Recover(actor).Reason;
        var run = lab.Run();

        await Assert.That((registered, reevaluated)).IsEqualTo(
            (ActivityRejection.NotRecoverable, (ActivityRejection.NotRecoverable, 0)));
        await Assert.That(faulted.Status).IsEqualTo(AdvanceStatus.Faulted);
        await Assert.That(stranded).IsEqualTo((0, ActivityStatus.Running, 1L, false));
        await Assert.That((recovered.IsCommitted, duplicate)).IsEqualTo((true, ActivityRejection.NotRecoverable));
        await Assert.That((run.Dispatched, lab.Status(actor), lab.Of(actor).Value)).IsEqualTo((1, ActivityStatus.Completed, 2L));
        await Assert.That((lab.State(gate).Listener.IsNone, lab.Group.Storage.Pending)).IsEqualTo((true, 0));
    }

    [Test]
    public async Task FallbackReevaluatesOnlyTheWaiterWhenNobodyAnnounces()
    {
        var lab = new ActivityLab(l => Activity.Define<LabJob>("lab.poll", b => b
            .WaitFor(l.GateOpen(Seconds(5)))
            .Command(l.Bump, static (actor, _) => actor)));
        var (actor, gate) = (lab.Actor(), lab.NewGate());
        lab.Start(actor, gate);

        var quiet = lab.RunSeconds(12);
        lab.Change(gate, g => g with { Open = true });
        var before = lab.RunSeconds(2);
        var waiting = lab.Status(actor);
        var at = lab.RunSeconds(1);

        await Assert.That((quiet.Dispatched, before.Dispatched, waiting)).IsEqualTo((3, 0, ActivityStatus.Running));
        await Assert.That((at.Dispatched, lab.Status(actor), lab.State(gate).Listener.IsNone)).IsEqualTo((1, ActivityStatus.Completed, true));
    }
}

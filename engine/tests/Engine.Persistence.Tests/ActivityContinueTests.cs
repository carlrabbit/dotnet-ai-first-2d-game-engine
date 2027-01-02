using Engine.Gameplay.Activities;
using Engine.Planning;
using Engine.Planning.Tests;
using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>The planning tests' workshop as a persistent game.</summary>
internal sealed class WorkshopGame : Workshop, IPersistentGame
{
    public WorkshopGame(bool populate = false)
        : base(populate)
    {
    }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(Shops);
        Runtime.Declare(save);
        Plans.Declare(save, Runtime);
    }

    public void AfterLoad(SimContext context)
    {
        foreach (var actor in context.Read(Shops))
        {
            Actor = actor;
        }
    }
}

/// <summary>One channel whose deliveries are counted.</summary>
internal sealed class Bell : IPersistentGame
{
    private readonly CoalescedRequests _rings;
    private readonly ComponentStore<ulong> _heard;

    public Bell()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _heard = world.RegisterComponent<ulong>("heard");
        _rings = new CoalescedRequests(Clock, "ring");
        Clock.Handle(_rings.Queue, Operation.Define<CoalescedRequest, CommitResult>(
            "ring.answer",
            AccessSet.Union([_rings.TakeAccess, AccessSet.Of(Access.Write(_heard))]),
            (context, request) =>
            {
                if (_rings.TryTake(context, request, out var reasons))
                {
                    var heard = context.Write(_heard);
                    heard.Set(request.Owner, (heard.Get(request.Owner) * 100) + reasons);
                }

                return context.Atomic(0, static (_, _) => Decision.Commit);
            }));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_heard);
        _rings.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public void Ask(ulong reason, int dueSeconds) => Clock.Setup(context =>
    {
        EntityId owner = default;
        foreach (var id in context.Read(_heard))
        {
            owner = id;
        }

        if (owner.IsNone)
        {
            owner = context.CreateEntity();
            context.Write(_heard).Add(owner, 0);
        }

        return _rings.Request(context, owner, reason, context.Now + SimulationDuration.FromSeconds(dueSeconds));
    });

    public ulong[] Heard => Clock.Setup(context =>
    {
        var heard = new List<ulong>();
        foreach (var id in context.Read(_heard))
        {
            heard.Add(context.Read(_heard).Get(id));
        }

        return heard.ToArray();
    });
}

public class ActivityContinueTests
{
    private static WorkshopGame Reload(Folder folder, WorkshopGame original)
    {
        original.Run(0);
        return Saves.Loaded(original.SaveOnce(folder), () => new WorkshopGame());
    }

    [Test]
    public async Task A_suspended_activity_that_holds_something_resumes_and_releases_it_once()
    {
        using var folder = new Folder();
        var shop = new WorkshopGame(populate: true);
        shop.Propose(new Job(1, 10));
        shop.Run(2);
        await Assert.That(shop.Clock.Execute(shop.Runtime.Suspend, shop.Actor).IsCommitted).IsTrue();

        var loaded = Reload(folder, shop);
        loaded.Run(30);
        await Assert.That((loaded.Status, loaded.Held)).IsEqualTo((ActivityStatus.Suspended, 1));
        await Assert.That(loaded.Clock.Execute(loaded.Runtime.Resume, loaded.Actor).IsCommitted).IsTrue();

        // Eight of the ten seconds were left.
        loaded.Run(7.5);
        await Assert.That(loaded.Status).IsEqualTo(ActivityStatus.Running);
        loaded.Run(1);
        await Assert.That((loaded.Status, loaded.Held, loaded.Header.Status))
            .IsEqualTo((ActivityStatus.Completed, 0, PlanStatus.Completed));
    }

    [Test]
    public async Task An_ending_activity_finishes_its_cleanup_and_the_deferred_start_happens_once()
    {
        using var folder = new Folder();
        var shop = new WorkshopGame(populate: true);
        shop.Propose(new Job(1, 10), new Job(2, 1), new Job(3, 1));
        shop.Run(0.5);
        shop.Change(s => s with { RefuseRelease = true });
        await Assert.That(shop.Propose(new Job(7, 1)).Outcome).IsEqualTo(CommitmentOutcome.Deferred);
        await Assert.That((shop.Status, shop.Held)).IsEqualTo((ActivityStatus.Ending, 1));

        var loaded = Reload(folder, shop);
        await Assert.That((loaded.Status, loaded.Held, loaded.Pending.Outstanding)).IsEqualTo((ActivityStatus.Ending, 1, true));
        loaded.Change(s => s with { RefuseRelease = false });
        await Assert.That(loaded.Clock.Execute(loaded.Runtime.Retry, loaded.Actor).IsCommitted).IsTrue();
        loaded.Run(0);
        await Assert.That((loaded.Pending.Outstanding, loaded.Status, loaded.Held)).IsEqualTo((false, ActivityStatus.Running, 1));
        loaded.Run(2);
        await Assert.That((loaded.Header.Status, loaded.Held)).IsEqualTo((PlanStatus.Completed, 0));
    }

    [Test]
    public async Task A_coalesced_request_is_delivered_once_after_a_load()
    {
        using var folder = new Folder();
        var bell = new Bell();
        bell.Ask(1, 10);
        bell.Ask(4, 5);
        bell.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        var loaded = Saves.Loaded(bell.SaveOnce(folder), () => new Bell());

        // A further ask still merges into the outstanding one.
        loaded.Ask(2, 7);
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(3));
        await Assert.That(loaded.Heard).IsEquivalentTo(new ulong[] { 0 });
        loaded.Clock.AdvanceBy(SimulationDuration.FromSeconds(60));
        await Assert.That(loaded.Heard).IsEquivalentTo(new ulong[] { 7 });
    }
}

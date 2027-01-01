using Engine.Simulation;

namespace Engine.Persistence.Tests;

/// <summary>Stored ids, plain values and requests: enough to leave a pass open and then to spoil it.</summary>
internal sealed class Ledger : IPersistentGame
{
    public const int Count = 4_000;

    private readonly ComponentStore<EntityId> _friends;
    private readonly ComponentStore<long> _values;
    private readonly RequestQueue<int> _work;

    public Ledger()
    {
        var world = new SimulationWorld();
        Clock = world.Coordinate();
        _friends = world.RegisterComponent<EntityId>("friends");
        _values = world.RegisterComponent<long>("values");
        _work = Clock.RegisterRequests<int>("work");
        Clock.Handle(_work, Operation.Define<int, CommitResult>(
            "work.do",
            AccessSet.Of(),
            static (context, _) => context.Atomic(0, static (_, _) => Decision.Commit)));
    }

    public SimulationCoordinator Clock { get; }

    public void Declare(SaveDeclaration save)
    {
        save.Saved(_friends);
        save.Saved(_values);
        save.Saved(_work);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public Ledger Populate()
    {
        Clock.Setup(context =>
        {
            for (var i = 0; i < Count; i++)
            {
                var id = context.CreateEntity();
                context.Write(_friends).Add(id, id);
                context.Write(_values).Add(id, i);
            }

            return 0;
        });
        return this;
    }

    /// <summary>A request that is due now: the instant is not settled until the clock has advanced.</summary>
    public void Unsettle() => Clock.Schedule(_work, Clock.Now, 0);

    public void Befriend(int entity, EntityId? friend) => Clock.Setup(context =>
    {
        var id = At(context, entity);
        context.Write(_friends).Set(id, friend ?? id);
        return 0;
    });

    public void Change(int from, long value) => Clock.Setup(context =>
    {
        var values = context.Write(_values);
        for (var i = from; i < Count; i += 500)
        {
            values.Set(At(context, i), value + i);
        }

        return 0;
    });

    public void ChangeOne(int entity, long value) => Clock.Setup(context =>
    {
        context.Write(_values).Set(At(context, entity), value);
        return 0;
    });

    public long Value(int entity) => Clock.Setup(context => context.Read(_values).Get(At(context, entity)));

    private EntityId At(SimContext context, int position)
    {
        var at = 0;
        foreach (var id in context.Read(_values))
        {
            if (at++ == position)
            {
                return id;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(position));
    }
}

/// <summary>A pass that the writer throws away must not be completed by what was copied beside it.</summary>
public class DiscardTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    // A save submits one closing batch; a stream submits a streaming batch and then the closing one.
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Nothing_copied_before_a_discard_is_written_after_it(bool explicitSave)
    {
        using var folder = new Folder();
        using var writing = new ManualResetEventSlim(true);
        var game = new Ledger().Populate();
        using var session = PersistenceSession.Attach(game, folder.Options(probe: step =>
        {
            if (step == "write")
            {
                writing.Wait();
            }
        }));
        session.Save(folder.File("first.save"), expectSaved: true);

        // The writer stops at a batch with an id of another world and a changed value.
        writing.Reset();
        var stranger = new Ledger().Populate().Clock.Setup(context => context.CreateEntity());
        game.Befriend(0, stranger);
        game.ChangeOne(0, -7);
        game.Unsettle();
        session.Stream(1024 * 1024);
        await Assert.That(session.Discards).IsEqualTo(0);

        // The instant settles, the id is valid again and other blocks change; the value stays as it is.
        game.Clock.AdvanceBy(SimulationDuration.FromSeconds(1));
        game.Befriend(0, null);
        game.Change(400, 10_000);
        var discarded = true;
        session.BeforeSubmit = () =>
        {
            writing.Set();
            discarded &= SpinWait.SpinUntil(() => session.Discards == 1, Patience);
        };

        if (explicitSave)
        {
            var spoiled = session.Save(folder.File("game.save"));
            session.Finish(spoiled, Patience);
            await Assert.That((spoiled.State, spoiled.Error?.Code)).IsEqualTo((SaveState.Failed, (string?)"id.foreign"));
        }
        else
        {
            await Assert.That(session.Stream(1024 * 1024).Error?.Code).IsEqualTo("id.foreign");
        }

        await Assert.That(discarded).IsTrue();
        session.BeforeSubmit = null;

        // No point of the spoiled pass: the last one is still that of the first save. With nothing queued there is
        // nothing to wait for; the pause only gives a wrongly queued batch the time to show. After a save the
        // session is not asked, so that the second save is the first to meet the discard.
        if (!explicitSave)
        {
            Thread.Sleep(200);
            await Assert.That(session.Stream(0).Point).IsEqualTo((SimulationInstant?)SimulationInstant.Zero);
        }

        var second = session.Save(folder.File("game.save"));
        await Assert.That(session.Finish(second, Patience)).IsTrue();
        await Assert.That((second.State, second.Error?.Code)).IsEqualTo((SaveState.Saved, (string?)null));
        var loaded = Saves.Loaded(folder.File("game.save"), () => new Ledger());
        await Assert.That(loaded.Value(0)).IsEqualTo(-7L);
        await Assert.That(loaded.Value(400)).IsEqualTo(10_400L);
    }
}

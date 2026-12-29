using Engine.Gameplay.Activities;
using Engine.Gameplay.Items;

namespace Engine.Gameplay.Tests;

/// <summary>Inventory operations under other composers: activities, execution batches and outer scopes.</summary>
public sealed class InventoryCompositionTests
{
    private readonly record struct Haul(EntityId Depot, DefinitionId<GoodsDefinition> Definition);

    [Test]
    public async Task AnExistingActivityCommandHaulsThroughTheSameTransfer()
    {
        var world = new GoodsWorld();
        var runtime = new ActivityRuntime(world.Clock);
        var haul = runtime.AddGroup("hauling").Add(Activity.Define<Haul>(
            "haul",
            b => b.Command(world.Goods.Transfer, static (actor, job) => new(job.Depot, actor, job.Definition, 1, actor))));
        runtime.Seal();
        var (depot, ann, bo) = (world.SpawnPerson(0, 0), world.SpawnPerson(0, 0), world.SpawnPerson(0, 0));
        world.Fill(depot, "nail", 1);

        foreach (var who in new[] { ann, bo })
        {
            world.Clock.Execute(haul.Start, new ActivityStart<Haul>(who, new Haul(depot, world.Id("nail"))));
        }

        world.Clock.AdvanceBy(SimulationDuration.Zero);
        var outcomes = new[] { ann, bo }.Select(who => world.Clock.Execute(runtime.Status, who)).ToArray();

        await Assert.That(outcomes.Order().SequenceEqual(new[] { ActivityStatus.Completed, ActivityStatus.Failed }.Order())).IsTrue();
        await Assert.That((world.Stock(depot, "nail"), world.Stock(ann, "nail") + world.Stock(bo, "nail"))).IsEqualTo((0L, 1L));
        await Assert.That(world.Recount([depot, ann, bo])).IsEmpty();
    }

    [Test]
    [Arguments(ExecutionMode.Serial)]
    [Arguments(ExecutionMode.Parallel)]
    public async Task CompetingCommandsOfOneBatchNeverTakeTheSameUnit(ExecutionMode mode)
    {
        var world = new GoodsWorld();
        var (depot, ann, bo) = (world.SpawnPerson(0, 0), world.SpawnPerson(0, 0), world.SpawnPerson(0, 0));
        world.Fill(depot, "nail", 1);
        using var batch = new ExecutionBatch();
        var first = batch.Add(world.Goods.Transfer, new(depot, ann, world.Id("nail"), 1));
        var second = batch.Add(world.Goods.Transfer, new(depot, bo, world.Id("nail"), 1));

        world.Clock.Run(batch, mode: mode).ThrowIfFailed();

        await Assert.That((first.Result.IsCommitted, second.Result.IsCommitted)).IsNotEqualTo((true, true));
        await Assert.That(first.Result.IsCommitted || second.Result.IsCommitted).IsTrue();
        await Assert.That(world.Stock(ann, "nail") + world.Stock(bo, "nail")).IsEqualTo(1L);
        await Assert.That(world.Recount([depot, ann, bo])).IsEmpty();
    }

    [Test]
    public async Task ALateFailureRestoresTotalsAfterRepeatedComposedMutationsAndReservoirChanges()
    {
        var world = new GoodsWorld();
        var farm = new FarmHomestead(world);
        var person = world.SpawnPerson(0, 0);
        var bag = world.Item("backpack", person);
        var machine = world.Clock.Execute(farm.SpawnMachine, (farm.Synthesis.Recipes.IdOf("fertilizer"), 100, 10, 1_000)).Id;
        var produce = world.Reservoirs.Produce("test.produce", farm.Synthesis.Product);
        world.Fill(person, "nail", 4);
        var cupboard = world.Item("cupboard");
        var before = world.Snapshot(person, bag, machine, cupboard);

        var composed = Operation.Define<int, CommitResult>("test.composed-late", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                var nail = world.Id("nail");
                for (var i = 0; i < 2; i++)
                {
                    Require(world.Goods.Transfer.Invoke(scope, new(person, bag, nail, 4)));
                    Require(world.Goods.Transfer.Invoke(scope, new(bag, person, nail, 4)));
                }

                Require(world.Items.Move.Invoke(scope, new(bag, person, cupboard)));
                Require(produce.Invoke(scope, new(machine, world.Resources.IdOf("fertilizer"), 5)));
                return Decision.Reject("test.late");
            }));
        var reason = world.Clock.Execute(composed, 0).Reason;

        await Assert.That(reason).IsEqualTo("test.late");
        await Assert.That(world.Snapshot(person, bag, machine, cupboard)).IsEqualTo(before);
        await Assert.That(world.Recount([person, bag, machine, cupboard], farm.Synthesis.Material, farm.Synthesis.Product)).IsEmpty();
    }

    [Test]
    public async Task DefaultAndForeignIdentitiesAreRefusedWithoutEffect()
    {
        var world = new GoodsWorld();
        var other = new GoodsWorld();
        var person = world.SpawnPerson(0, 0);
        world.Fill(person, "nail", 1);
        var pile = world.Pile("nail", 2, person);
        EntityId foreign = default;
        for (var i = 0; i < 8; i++)
        {
            foreign = other.SpawnPerson(0, 0);
        }

        var nail = world.Id("nail");
        var before = world.Snapshot(person, pile);

        var refused = new List<bool>();
        foreach (var bad in new[] { default, foreign })
        {
            refused.Add(Refused(() => world.Run(world.Goods.Transfer, new(person, bad, nail, 1))));
            refused.Add(Refused(() => world.Run(world.Goods.Transfer, new(bad, person, nail, 1))));
            refused.Add(Refused(() => world.Run(world.Items.Move, new(pile, person, bad))));
            refused.Add(Refused(() => world.Run(world.Items.Move, new(bad, default, person))));
        }

        await Assert.That(refused.All(r => r)).IsTrue();
        await Assert.That(world.Snapshot(person, pile)).IsEqualTo(before);
    }

    // A default id is a routine refusal; an id the world never issued may instead be reported as misuse.
    private static bool Refused(Func<CommitResult> command)
    {
        try
        {
            return !command().IsCommitted;
        }
        catch (SimulationException)
        {
            return true;
        }
    }

    private static void Require(CommitResult result)
    {
        if (!result.Succeeded())
        {
            throw new InvalidOperationException(result.Reason);
        }
    }
}

using Engine.Gameplay.Items;
using static Engine.Gameplay.Tests.Support;

namespace Engine.Gameplay.Tests;

/// <summary>The Zombie Survival scavenging reference: the world, nested bags, a light in hand, and drops.</summary>
public sealed class ScavengingTests
{
    private static CommitResult PickUp(GoodsWorld world, EntityId who, EntityId item, EntityId? into = null, int role = 0) =>
        world.Run(world.World.PickUp, new(item, into ?? who, role, who));

    [Test]
    public async Task ASurvivorScavengesIntoNestedInventory()
    {
        var world = new GoodsWorld();
        var survivor = world.SpawnPerson(0, 0);
        var bag = world.OnGround("backpack", 50, 0);
        var pouch = world.OnGround("pouch", 0, 50);
        var torch = world.OnGround("torch", 60, 60, charge: 100);
        var nails = world.OnGround("nail", -50, 0, quantity: 20);
        var far = world.OnGround("ration", 900, 0, quantity: 2);
        var cupboard = world.OnGround("cupboard", 0, -100);
        world.Fill(cupboard, "bandage", 6);

        var placed = world.Run(world.Items.Move, new(torch, default, survivor, 0, survivor)).Reason;
        var reach = PickUp(world, survivor, far).Reason;
        var worn = PickUp(world, survivor, bag, role: GoodsRole.Back);
        var again = PickUp(world, survivor, bag).Reason;
        PickUp(world, survivor, pouch, bag);
        PickUp(world, survivor, torch, pouch);
        PickUp(world, survivor, nails, bag);
        var taken = world.Run(world.Goods.Transfer, new(cupboard, pouch, world.Id("bandage"), 2, survivor));
        var bodies = world.Probe(c =>
        {
            var reader = c.Read(world.Bodies);
            return (reader.Has(bag) ? 1 : 0) + (reader.Has(pouch) ? 1 : 0) + (reader.Has(torch) ? 1 : 0) + (reader.Has(nails) ? 1 : 0);
        });

        await Assert.That((placed, reach, again)).IsEqualTo((InventoryRejection.Placed, GoodsRejection.OutOfReach, InventoryRejection.StaleSource));
        await Assert.That((worn.IsCommitted, taken.IsCommitted, bodies, world.Stock(pouch, "bandage"))).IsEqualTo((true, true, 0, 2L));
        await Assert.That((world.Holder(torch), world.Holder(pouch), world.Carried(survivor))).IsEqualTo((pouch, bag, 900L + 100 + 400 + 100 + 80));

        // The same flashlight, now equipped from the pouch: its charge stays on it.
        var light = world.Light;
        var equip = world.Run(light.EquipLight, new(survivor, torch));
        world.Run(light.Switch, new(survivor, true));
        world.Clock.AdvanceBy(Seconds(3));
        var on = (world.Holder(torch), world.Clock.Execute(light.Illuminating, survivor));
        var unequip = world.Run(light.Unequip, survivor);
        var charge = world.Probe(c => (c.Read(light.Battery).Get(torch).Amount, c.Read(light.Flashlights).Get(torch).On));

        await Assert.That((equip.IsCommitted, on, unequip.IsCommitted)).IsEqualTo((true, (survivor, true), true));
        await Assert.That((world.Holder(torch), charge)).IsEqualTo((survivor, (94L, false)));

        // Destroying the held light frees the hand for another one.
        world.Run(light.EquipLight, new(survivor, torch));
        var gone = world.Run(world.Items.Destroy, new(torch, ContentsDisposition.Refuse, Actor: survivor));
        var spare = world.Item("torch");
        var reequip = world.Run(light.EquipLight, new(survivor, spare));

        await Assert.That((gone.IsCommitted, reequip.IsCommitted, world.Holder(spare))).IsEqualTo((true, true, survivor));
        await Assert.That(world.Recount([survivor, bag, pouch, cupboard])).IsEmpty();
    }

    [Test]
    public async Task ATrustedDestructionNeverLeavesAnOccupiedHand()
    {
        var world = new GoodsWorld();
        var survivor = world.SpawnPerson(0, 0);
        var torch = world.Item("torch");
        world.Run(world.Light.EquipLight, new(survivor, torch));

        world.Probe(c => c.DestroyEntity(torch));
        var next = world.Run(world.Light.EquipLight, new(survivor, world.Item("torch")));

        await Assert.That(next.IsCommitted).IsTrue();
    }

    [Test]
    public async Task ALightHeldByAnotherCannotBeTaken()
    {
        var world = new GoodsWorld();
        var ann = world.SpawnPerson(0, 0);
        var bo = world.SpawnPerson(0, 0);
        var torch = world.Item("torch");
        world.Run(world.Light.EquipLight, new(ann, torch));

        await Assert.That(world.Run(world.Light.EquipLight, new(bo, torch)).Reason).IsEqualTo(LightRejection.HeldElsewhere);
    }

    [Test]
    public async Task DroppingAndCompetingPickupsKeepOneLocation()
    {
        var world = new GoodsWorld();
        var ann = world.SpawnPerson(0, 0);
        var bo = world.SpawnPerson(100, 0);
        var nails = world.OnGround("nail", 50, 0, quantity: 5);

        var winners = 0;
        Parallel.For(0, 2, i => Interlocked.Add(ref winners, PickUp(world, i == 0 ? ann : bo, nails).IsCommitted ? 1 : 0));
        var holder = world.Holder(nails);
        var loser = holder == ann ? bo : ann;
        var feasible = world.Clock.Execute(world.World.CanDrop, new(nails, loser, world.Body("item", 10, 0), loser));
        var far = world.Run(world.World.Drop, new(nails, holder, world.Body("item", 999, 0), holder)).Reason;
        var drop = world.Run(world.World.Drop, new(nails, holder, world.Body("item", 70, 0), holder));

        await Assert.That((winners, holder == ann || holder == bo)).IsEqualTo((1, true));
        await Assert.That((feasible, far, drop.IsCommitted)).IsEqualTo((InventoryRejection.StaleSource, GoodsRejection.OutOfReach, true));
        await Assert.That((world.Holder(nails).IsNone, world.Carried(ann), world.Carried(bo))).IsEqualTo((true, 0L, 0L));
    }

    [Test]
    public async Task WhatLiesInTheWorldIsOnlyTakenThroughAPickup()
    {
        var world = new GoodsWorld();
        var far = world.SpawnPerson(900, 900);
        var nails = world.OnGround("nail", 0, 0, quantity: 5);
        var spare = world.Pile("nail", 2, far);

        var split = world.Clock.Execute(world.Goods.Split, new(nails, 2, far, far)).Result.Reason;
        var whole = world.Clock.Execute(world.Goods.Split, new(nails, 5, far, far)).Result.Reason;
        var merged = world.Run(world.Goods.Merge, new(spare, nails, far)).Reason;
        var aggregated = world.Run(world.Goods.Aggregate, new(nails, far, far)).Reason;
        var queried = world.Clock.Execute(world.World.CanPickUp, new(nails, far, 0, far));

        await Assert.That(new[] { split, whole, merged, aggregated }.All(r => r == InventoryRejection.Placed)).IsTrue();
        await Assert.That((queried, world.Collection(nails).Quantity)).IsEqualTo((GoodsRejection.OutOfReach, 5L));
    }

    [Test]
    public async Task DestroyingAHolderCanDropEverything()
    {
        var world = new GoodsWorld();
        var survivor = world.SpawnPerson(0, 0);
        var crate = world.OnGround("cupboard", 50, 0);
        var pouch = world.Item("pouch", crate);
        world.Fill(crate, "nail", 7);

        var dropped = world.Run(world.World.DestroyDropping, new(crate, world.Body("item", 60, 0), survivor));
        var loose = world.Probe(c =>
        {
            var piles = new List<long>();
            foreach (var id in c.Read(world.Goods.Stacks))
            {
                if (c.Read(world.Bodies).Has(id))
                {
                    piles.Add(c.Read(world.Goods.Stacks).Get(id).Quantity);
                }
            }

            return (piles.Sum(), c.Read(world.Bodies).Has(pouch), world.Items.ParentOf(c, pouch).IsNone, c.Read(world.Goods.Stock).Count);
        });

        await Assert.That((dropped.IsCommitted, world.Alive(crate))).IsEqualTo((true, false));
        await Assert.That(loose).IsEqualTo((7L, true, true, 0));
    }
}

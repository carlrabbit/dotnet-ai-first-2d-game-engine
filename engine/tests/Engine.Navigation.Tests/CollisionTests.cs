namespace Engine.Navigation.Tests;

/// <summary>
/// Who obstructs whom is each actor's authored interaction: a pair is kept apart when either names the other,
/// whether they rest or move and whoever controls them.
/// </summary>
public class CollisionTests
{
    private const uint Red = 2, Blue = 4, Nobody = 8;

    /// <summary>Policies fast enough that a whole crossing fits one batch.</summary>
    private static NavWorld Scene() => new(
        NavWorld.Square(), policies: [NavWorld.Walk("red", speed: 500), NavWorld.Walk("blue", speed: 500)], intervalMs: 1000);

    private static EntityId Red_(NavWorld world, int x, int z, uint collides) =>
        world.Actor(x, z, definition: "red", collides: collides);

    private static EntityId Blue_(NavWorld world, int x, int z, uint collides) =>
        world.Actor(x, z, definition: "blue", collides: collides);

    [Test]
    public async Task Actors_that_ignore_each_other_cross_in_one_batch()
    {
        var world = Scene();
        var east = Red_(world, 100, 300, collides: Red);
        var north = Blue_(world, 300, 100, collides: Blue);
        world.Go(east, world.At(500, 300), "red");
        world.Go(north, world.At(300, 500), "blue");
        world.Run(1);
        await Assert.That(world.Position(east)).IsEqualTo((500, 300));
        await Assert.That(world.Position(north)).IsEqualTo((300, 500));
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task Crossing_paths_conflict_when_either_side_collides_whichever_goes_first(bool wary)
    {
        // Red names blue; blue names nobody here.
        var world = Scene();
        var first = wary ? Red_(world, 100, 300, Blue) : Blue_(world, 100, 300, Nobody);
        var second = wary ? Blue_(world, 300, 100, Nobody) : Red_(world, 300, 100, Blue);
        world.Go(first, world.At(500, 300), wary ? "red" : "blue");
        var receipt = world.Go(second, world.At(300, 500), wary ? "blue" : "red");
        world.Run(1);
        await Assert.That(world.Position(first)).IsEqualTo((500, 300));
        await Assert.That(world.Position(second)).IsEqualTo((300, 100));
        await Assert.That(world.Inspect(receipt).Reason).IsEqualTo(MovementReason.Obstructed);
    }

    [Test]
    [Arguments(true, false)]
    [Arguments(false, false)]
    [Arguments(true, true)]
    [Arguments(false, true)]
    public async Task A_resting_actor_and_a_mover_are_kept_apart_when_either_names_the_other(bool moverIsWary, bool acquired)
    {
        // Red names blue; blue names nobody. The one at rest has never been acquired, or is held and idle.
        var world = Scene();
        var mover = moverIsWary ? Red_(world, 100, 300, Blue) : Blue_(world, 100, 300, Nobody);
        var rest = moverIsWary ? Blue_(world, 300, 300, Nobody) : Red_(world, 300, 300, Blue);
        if (acquired)
        {
            world.Acquire(rest, moverIsWary ? "blue" : "red");
        }

        var receipt = world.Go(mover, world.At(500, 300), moverIsWary ? "red" : "blue");
        world.Run(1);
        await Assert.That(world.Position(mover)).IsEqualTo((100, 300));
        await Assert.That(world.Inspect(receipt).Reason).IsEqualTo(MovementReason.Obstructed);
    }

    [Test]
    public async Task Release_changes_nothing_physical_and_an_explicit_change_does()
    {
        var world = Scene();
        var mover = Red_(world, 100, 300, Blue);
        var rest = Blue_(world, 300, 300, Nobody);
        world.Clock.Execute(world.Movement.Release, world.Acquire(rest, "blue"));
        world.Go(mover, world.At(500, 300), "red");
        world.Run(1);
        await Assert.That(world.Position(mover)).IsEqualTo((100, 300));

        world.Interact(mover, Nobody);
        world.Run(1);
        await Assert.That(world.Position(mover)).IsEqualTo((500, 300));
    }

    [Test]
    public async Task Actors_that_name_nobody_pass_through_one_another_at_rest()
    {
        var world = Scene();
        var mover = Red_(world, 100, 300, Nobody);
        _ = Blue_(world, 300, 300, Nobody);
        world.Go(mover, world.At(500, 300), "red");
        world.Run(1);
        await Assert.That(world.Position(mover)).IsEqualTo((500, 300));
    }

    [Test]
    public async Task A_passive_body_is_in_the_way_of_those_that_name_it_and_no_others()
    {
        var world = Scene();
        var wary = Red_(world, 100, 300, Blue);
        var careless = Red_(world, 100, 900, Nobody);
        _ = world.Passive(300, 300, definition: "blue");
        _ = world.Passive(300, 900, definition: "blue");
        world.Go(wary, world.At(500, 300), "red");
        world.Go(careless, world.At(500, 900), "red");
        world.Run(1);
        await Assert.That(world.Position(wary)).IsEqualTo((100, 300));
        await Assert.That(world.Position(careless)).IsEqualTo((500, 900));
    }

    [Test]
    public async Task An_actor_without_an_interaction_is_not_moved()
    {
        var world = Scene();
        var passive = world.Passive(100, 300);
        var result = world.Clock.Execute(world.Movement.Acquire, new MovementAcquire(passive, 0));
        await Assert.That(result.Reason).IsEqualTo(MovementRejection.NoInteraction);
    }

    [Test]
    public async Task A_request_that_leaves_its_actor_in_place_claims_nothing()
    {
        // 0.4 cm a step rounds to standing still; the passer ignores the one standing.
        var world = new NavWorld(
            NavWorld.Square(),
            policies: [NavWorld.Walk("slow", speed: 0.4), NavWorld.Walk("blue", speed: 500)],
            intervalMs: 1000);
        var slow = Red_(world, 300, 300, Nobody);
        var passer = Blue_(world, 100, 300, Nobody);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(slow, "slow"), 0, 1));
        world.Go(passer, world.At(500, 300), "blue");
        world.Run(1);
        await Assert.That(world.Position(passer)).IsEqualTo((500, 300));
    }

    private static (NavWorld World, EntityId Actor, MovementReceipt Receipt) Inside(int x, int z, string mask = "block")
    {
        var world = new NavWorld(NavWorld.Square(), policies: [NavWorld.Walk() with { BlockedRetries = 1000 }]);
        _ = world.Passive(500, 500, definition: mask);
        var actor = world.Actor(x, z);
        return (world, actor, world.Acquire(actor));
    }

    [Test]
    [Arguments("block", 470, 500, 1.0, 0.0)]
    [Arguments("block", 450, 500, 1.0, 0.0)]
    [Arguments("block", 470, 470, 1.0, 1.0)]
    [Arguments("crate", 470, 500, 1.0, 0.0)]
    public async Task An_actor_inside_a_mask_cannot_go_deeper(string mask, int x, int z, double dx, double dz)
    {
        var (world, actor, receipt) = Inside(x, z, mask);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, dx, dz));
        world.Run(2);
        await Assert.That(world.Position(actor)).IsEqualTo((x, z));
        await Assert.That(world.Inspect(world.Current(actor)).Reason).IsEqualTo(MovementReason.Obstructed);
    }

    [Test]
    [Arguments("block", 470, 500, -1.0, 0.0)]
    [Arguments("block", 450, 500, -1.0, 0.0)]
    [Arguments("block", 470, 500, 0.0, 1.0)]
    public async Task An_actor_inside_a_mask_can_leave_or_keep_its_depth(string mask, int x, int z, double dx, double dz)
    {
        var (world, actor, receipt) = Inside(x, z, mask);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(receipt, dx, dz));
        world.Run(2);
        await Assert.That(world.Position(actor)).IsEqualTo(((int)(x + (dx * 200)), (int)(z + (dz * 200))));
    }

    [Test]
    public async Task One_long_step_cannot_pass_deeper_on_its_way_out()
    {
        var world = new NavWorld(NavWorld.Square(), policies: [NavWorld.Walk(speed: 2000)], intervalMs: 100);
        _ = world.Passive(500, 500, definition: "block");
        var actor = world.Actor(470, 500);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(actor), 1, 0));
        world.Run(0.1);

        // It would end at 670, clear of the block, by way of its middle.
        await Assert.That(world.Position(actor)).IsEqualTo((470, 500));
    }
}

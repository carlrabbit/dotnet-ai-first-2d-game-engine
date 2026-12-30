namespace Engine.Navigation.Tests;

/// <summary>Who obstructs whom is the game's collision policy, for resting and for moving actors alike.</summary>
public class CollisionTests
{
    private const uint Red = 2, Blue = 4, Nobody = 8;

    /// <summary>Policies fast enough that a whole crossing fits one batch.</summary>
    private static NavWorld Scene(uint redCollides, uint blueCollides) => new(
        NavWorld.Square(),
        policies:
        [
            NavWorld.Walk("red", speed: 500) with { CollisionCategories = redCollides },
            NavWorld.Walk("blue", speed: 500) with { CollisionCategories = blueCollides },
        ],
        intervalMs: 1000);

    private static EntityId Red_(NavWorld world, int x, int z) => world.Actor(x, z, definition: "red");

    private static EntityId Blue_(NavWorld world, int x, int z) => world.Actor(x, z, definition: "blue");

    [Test]
    public async Task Actors_that_ignore_each_other_cross_in_one_batch()
    {
        var world = Scene(redCollides: Red, blueCollides: Blue);
        var east = Red_(world, 100, 300);
        var north = Blue_(world, 300, 100);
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
        // Red collides with blue; blue collides with nobody here.
        var world = Scene(redCollides: Blue, blueCollides: Nobody);
        var first = wary ? Red_(world, 100, 300) : Blue_(world, 100, 300);
        var second = wary ? Blue_(world, 300, 100) : Red_(world, 300, 100);
        world.Go(first, world.At(500, 300), wary ? "red" : "blue");
        var receipt = world.Go(second, world.At(300, 500), wary ? "blue" : "red");
        world.Run(1);
        await Assert.That(world.Position(first)).IsEqualTo((500, 300));
        await Assert.That(world.Position(second)).IsEqualTo((300, 100));
        await Assert.That(world.Inspect(receipt).Reason).IsEqualTo(MovementReason.Obstructed);
    }

    [Test]
    public async Task A_resting_actor_obstructs_only_those_whose_policy_names_it()
    {
        var world = Scene(redCollides: Blue, blueCollides: Nobody);
        var red = Red_(world, 100, 300);
        var blue = Blue_(world, 300, 300);
        world.Go(red, world.At(500, 300), "red");
        world.Run(1);
        await Assert.That(world.Position(red)).IsEqualTo((100, 300));

        var other = Scene(redCollides: Blue, blueCollides: Nobody);
        blue = Blue_(other, 100, 300);
        _ = Red_(other, 300, 300);
        other.Go(blue, other.At(500, 300), "blue");
        other.Run(1);
        await Assert.That(other.Position(blue)).IsEqualTo((500, 300));
    }

    [Test]
    public async Task A_request_that_leaves_its_actor_in_place_claims_nothing()
    {
        // 0.4 cm a step rounds to standing still; the passer ignores the one standing.
        var world = new NavWorld(
            NavWorld.Square(),
            policies:
            [
                NavWorld.Walk("slow", speed: 0.4) with { CollisionCategories = Blue },
                NavWorld.Walk("blue", speed: 500) with { CollisionCategories = Nobody },
            ],
            intervalMs: 1000);
        var slow = Red_(world, 300, 300);
        var passer = Blue_(world, 100, 300);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(slow, "slow"), 0, 1));
        world.Go(passer, world.At(500, 300), "blue");
        world.Run(1);
        await Assert.That(world.Position(passer)).IsEqualTo((500, 300));
    }

    private static (NavWorld World, EntityId Actor, MovementReceipt Receipt) Inside(int x, int z, string mask = "block")
    {
        var world = new NavWorld(NavWorld.Square(), policies: [NavWorld.Walk() with { BlockedRetries = 1000 }]);
        _ = world.Actor(500, 500, definition: mask);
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
        _ = world.Actor(500, 500, definition: "block");
        var actor = world.Actor(470, 500);
        world.Clock.Execute(world.Movement.Direction, new MoveDirection(world.Acquire(actor), 1, 0));
        world.Run(0.1);

        // It would end at 670, clear of the block, by way of its middle.
        await Assert.That(world.Position(actor)).IsEqualTo((470, 500));
    }
}

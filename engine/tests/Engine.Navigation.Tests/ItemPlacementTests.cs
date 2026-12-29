using Engine.Gameplay.Items;

namespace Engine.Navigation.Tests;

/// <summary>
/// A game's placement over bodies and navigation membership: pickup and drop move both atomically, with an
/// explicit context, and Gameplay itself knows nothing of navigation.
/// </summary>
public sealed class ItemPlacementTests
{
    private readonly record struct Site(SpatialBody Body, TerrainContextId Context, bool Obstacle);

    private sealed class NavPlacement(NavWorld world) : IPlacement<Site>
    {
        public AccessSet ReadAccess { get; } = world.Navigation.ReadAccess;

        public AccessSet ChangeAccess { get; } =
            AccessSet.Of(Access.Structure(world.Bodies), Access.Structure(world.Navigation.Members));

        public bool IsPlaced(SimContext context, EntityId item) => context.Read(world.Bodies).Has(item);

        public string? CanWithdraw(SimContext context, EntityId actor, EntityId item) => null;

        public string? CanPlace(SimContext context, EntityId actor, EntityId item, in Site place) =>
            context.Read(world.Bodies).Has(item) ? InventoryRejection.Placed : null;

        public void Withdraw(SimContext context, EntityId item)
        {
            context.Write(world.Navigation.Members).Remove(item);
            context.Write(world.Bodies).Remove(item);
        }

        public void Place(SimContext context, EntityId item, in Site place)
        {
            context.Write(world.Bodies).Add(item, place.Body);
            if (place.Obstacle)
            {
                context.Write(world.Navigation.Members).Add(item, world.Navigation.Structural(place.Context));
            }
        }
    }

    private sealed class Game
    {
        public Game()
        {
            var manifest = NavWorld.Square().Context("roof").Domain("deck", "roof", Manifest.Box(0, 0, 3000, 3000));

            World = new NavWorld(manifest);
            var placement = new NavPlacement(World);
            Inventory = new Inventory(World.World, presence: placement);
            Items = new ItemPlacement<Site>(Inventory, placement);
            Carrier = World.Edit(c =>
            {
                var id = c.CreateEntity();
                Inventory.Initialize(c, id, container: new Container(1));
                return id;
            });
        }

        public NavWorld World { get; }

        public Inventory Inventory { get; }

        public ItemPlacement<Site> Items { get; }

        public EntityId Carrier { get; }

        public Site At(int x, int z, string context = "ground", bool obstacle = true) => new(
            new SpatialBody(new WorldPosition(x, 0, z), default, NavWorld.Catalog.Id("crate")),
            World.Content.Context(context),
            obstacle);

        /// <summary>A crate in a bag, ready to be dropped.</summary>
        public EntityId Carried() => World.Edit(c =>
        {
            var id = c.CreateEntity();
            Inventory.Initialize(c, id, new Item(1));
            return Inventory.Move.Invoke(c, new(id, default, Carrier)).Succeeded() ? id : throw new InvalidOperationException();
        });

        public double Route(string context = "ground")
        {
            var (from, to) = (World.At(500, 1500, context), World.At(2500, 1500, context));
            var (status, query) = World.Find(from, to);
            return status == RouteStatus.Success ? NavWorld.Length(from, query.Waypoints) : throw new InvalidOperationException(status.ToString());
        }

        public (bool Body, bool Member, int Found, bool Held) State(EntityId item) => World.Edit(c =>
        {
            var results = new SpatialResults(4);
            c.Spatial(World.Bodies).QueryRadius(new WorldPosition(1500, 0, 1500), 10, results);
            return (c.Read(World.Bodies).Has(item), c.Read(World.Navigation.Members).Has(item), results.Count,
                !Inventory.ParentOf(c, item).IsNone);
        });
    }

    [Test]
    public async Task DroppingAndPickingUpMoveBodyMembershipAndLocationTogether()
    {
        var game = new Game();
        var crate = game.Carried();
        var open = game.Route();

        var drop = game.World.Clock.Execute(game.Items.Drop, new(crate, game.Carrier, game.At(1500, 1500)));
        var blocked = (game.Route(), game.State(crate));
        var taken = game.World.Clock.Execute(game.Items.PickUp, new(crate, game.Carrier));
        var cleared = (game.Route(), game.State(crate));

        await Assert.That((drop.IsCommitted, taken.IsCommitted)).IsEqualTo((true, true));
        await Assert.That(blocked.Item1).IsGreaterThan(open);
        await Assert.That(blocked.Item2).IsEqualTo((true, true, 1, false));
        await Assert.That(cleared).IsEqualTo((open, (false, false, 0, true)));
    }

    [Test]
    public async Task ALateFailureRestoresMembershipSpatialIndexAndLocation()
    {
        var game = new Game();
        var crate = game.Carried();
        var open = game.Route();

        var dropThenRefuse = Operation.Define<int, CommitResult>("test.drop-late", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                game.Items.Drop.Invoke(scope, new(crate, game.Carrier, game.At(1500, 1500)));
                return Decision.Reject("test.late");
            }));
        var dropped = game.World.Clock.Execute(dropThenRefuse, 0).Reason;
        var afterDrop = (game.Route(), game.State(crate));

        game.World.Clock.Execute(game.Items.Drop, new(crate, game.Carrier, game.At(1500, 1500)));
        var blocked = game.Route();
        var pickThenRefuse = Operation.Define<int, CommitResult>("test.pick-late", AccessSet.Exclusive, (context, _) =>
            context.Atomic(0, (scope, _) =>
            {
                game.Items.PickUp.Invoke(scope, new(crate, game.Carrier));
                return Decision.Reject("test.late");
            }));
        var picked = game.World.Clock.Execute(pickThenRefuse, 0).Reason;
        var afterPick = (game.Route(), game.State(crate));

        await Assert.That((dropped, picked)).IsEqualTo(("test.late", "test.late"));
        await Assert.That(afterDrop).IsEqualTo((open, (false, false, 0, true)));
        await Assert.That(afterPick).IsEqualTo((blocked, (true, true, 1, false)));
    }

    [Test]
    public async Task TheContextIsTheOneGivenNeverInferredFromCoordinates()
    {
        var game = new Game();
        var crate = game.Carried();
        var open = game.Route();

        game.World.Clock.Execute(game.Items.Drop, new(crate, game.Carrier, game.At(1500, 1500, "roof")));

        await Assert.That((game.Route(), game.State(crate))).IsEqualTo((open, (true, true, 1, false)));
    }

    [Test]
    public async Task AnItemNeedsNoNavigationMembership()
    {
        var game = new Game();
        var crate = game.Carried();
        var open = game.Route();

        game.World.Clock.Execute(game.Items.Drop, new(crate, game.Carrier, game.At(1500, 1500, obstacle: false)));

        await Assert.That((game.Route(), game.State(crate))).IsEqualTo((open, (true, false, 1, false)));
    }
}

using Engine.Gameplay.Items;
using Engine.Simulation;

namespace Engine.Gameplay.Examples;

/// <summary>What to create: a definition, how many when it is a collection, and where.</summary>
/// <param name="Definition">The authored definition.</param>
/// <param name="Quantity">Units of a collection; zero for an individual item.</param>
/// <param name="Into">The holder, default for none.</param>
/// <param name="Place">The body of one lying in the world.</param>
public sealed record SpawnGoods(
    DefinitionId<GoodsDefinition> Definition, long Quantity = 0, EntityId Into = default, SpatialBody? Place = null, long Charge = 0);

public static class GoodsRejection
{
    public const string OutOfReach = "goods.out-of-reach";
    public const string UnknownDefinition = "goods.unknown-definition";
}

/// <summary>
/// The composed inventory of the reference games: bodies and reach, grams with carry limits, owner access and
/// one typed item kind, with the flashlight on top. Every policy here is the game's choice and may be left out.
/// </summary>
public sealed class GoodsWorld : IPersistentGame
{
    public const int Reach = 150;

    public GoodsWorld(IEnumerable<GoodsModule>? modules = null)
    {
        Resources = new DefinitionCatalog<ResourceDefinition>(
            [new("charge", "mWh"), new("biomass", "g"), new("fertilizer", "g"), new("grain", "g"), new("feed", "g")]);
        Lights = new DefinitionCatalog<LightDefinition>(
            [new("torch", Resources.IdOf("charge"), 2)], light => LightDefinition.Validate(light, Resources));
        Physical = CreatePhysical();

        // Every module is resolved first; references are validated before anything is created.
        Catalog = new DefinitionCatalog<GoodsDefinition>(
            (modules ?? GoodsModules.Standard).SelectMany(m => m()), goods => GoodsDefinition.Validate(goods, Lights, Physical));

        var world = new SimulationWorld();
        Clock = world.Coordinate();
        Bodies = world.RegisterSpatial("bodies", Physical);
        Placement = new SpatialPlacement(Bodies, CanTake, CanPlace);
        Mass = new MassPolicy(world);
        Owners = new OwnerAccess(world);
        Items = new Inventory(world, Mass, Owners, Placement);
        World = new ItemPlacement<SpatialBody>(Items, Placement);
        var rules = new GoodsRules(Catalog);
        Goods = new ItemKind<GoodsDefinition, Condition>(Items, "goods", Catalog, rules);

        // Charge weighs nothing; the other resources are counted in grams.
        var charge = Resources.IdOf("charge");
        Reservoirs = new MassReservoirs(Items, resource => resource == charge ? 0 : 1);
        Light = new SurvivalLight(Clock, Resources, Lights, SimulationDuration.FromSeconds(1), Items, Reservoirs);
        rules.Guard(Light.Battery, Items.Containers);

        Spawn = Spawning.Define<SpawnGoods>(
            "goods.spawn",
            new InitializationPart<SpawnGoods>("item", AccessSet.Of(Access.Structure(Goods.Stacks), Access.Structure(Goods.Individuals)), InitializeItem),
            new InitializationPart<SpawnGoods>("light", AccessSet.Of(Access.Structure(Light.Flashlights), Access.Structure(Light.Battery)), InitializeLight, "item"),
            new InitializationPart<SpawnGoods>("location", AccessSet.Of(Access.Structure(Bodies), Access.Structure(Items.Locations)), InitializeLocation, "item"));
    }

    public DefinitionCatalog<ResourceDefinition> Resources { get; }

    public DefinitionCatalog<LightDefinition> Lights { get; }

    public DefinitionCatalog<GoodsDefinition> Catalog { get; }

    public PhysicalCatalog Physical { get; }

    public SimulationCoordinator Clock { get; }

    public ComponentStore<SpatialBody> Bodies { get; }

    public SpatialPlacement Placement { get; }

    public MassPolicy Mass { get; }

    public OwnerAccess Owners { get; }

    public Inventory Items { get; }

    public ItemPlacement<SpatialBody> World { get; }

    public ItemKind<GoodsDefinition, Condition> Goods { get; }

    public MassReservoirs Reservoirs { get; }

    public SurvivalLight Light { get; }

    public Operation<SpawnGoods, Created> Spawn { get; }

    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Definitions("resources", Resources);
        save.Definitions("lights", Lights);
        save.Definitions("goods", Catalog);
        save.Saved(Bodies);
        Mass.Declare(save);
        Owners.Declare(save);
        Items.Declare(save);
        Goods.Declare(save);
        Reservoirs.Declare(save);
        Light.Declare(save);
    }

    public void AfterLoad(SimContext context)
    {
    }

    public DefinitionId<GoodsDefinition> Id(string name) => Catalog.IdOf(name);

    public SpatialBody Body(string physical, int x, int z) => new(new WorldPosition(x, 0, z), default, Physical.Id(physical));

    /// <summary>Creates authored goods, or throws with the refusal; nothing is left behind.</summary>
    public EntityId Make(SpawnGoods goods)
    {
        var created = Clock.Execute(Spawn, goods);
        return created.Result.IsCommitted
            ? created.Id
            : throw new SimulationException("goods.refused", created.Result.Reason!);
    }

    /// <summary>A person with hands, a back and a carry limit, standing somewhere.</summary>
    public EntityId SpawnPerson(int x, int z, long carryLimit = 20_000) => Clock.Setup(context =>
    {
        var id = context.CreateEntity();
        Items.Initialize(
            context, id, container: new Container(GoodsCategory.All, SurvivalLight.HandBit | GoodsRole.BackBit), limit: carryLimit);
        context.Write(Bodies).Add(id, Body("person", x, z));
        return id;
    });

    private string? InitializeItem(SimContext context, EntityId id, SpawnGoods args)
    {
        if (!Catalog.TryGet(args.Definition, out var goods))
        {
            return GoodsRejection.UnknownDefinition;
        }

        if (args.Quantity != 0)
        {
            return Goods.InitializeStack(context, id, args.Definition, args.Quantity, new Condition(goods.Freshness));
        }

        var holds = goods.Container;
        Goods.InitializeItem(
            context, id, args.Definition, holds is null ? null : new Container(holds.Accepts, holds.Roles), holds?.CarryLimit ?? long.MaxValue);
        return null;
    }

    private string? InitializeLight(SimContext context, EntityId id, SpawnGoods args)
    {
        if (Catalog[args.Definition].Light is not { } spec)
        {
            return null;
        }

        var light = Lights.IdOf(spec.Light);
        context.Write(Light.Flashlights).Add(id, new Flashlight(light, false));
        return Reservoirs.Initialize(context, Light.Battery, id, new Reservoir(Lights[light].Battery, args.Charge, spec.Capacity));
    }

    private string? InitializeLocation(SimContext context, EntityId id, SpawnGoods args)
    {
        if (!args.Into.IsNone)
        {
            var moved = Items.Move.Invoke(context, new MoveItem(id, default, args.Into, 0, Owner(context, args.Into)));
            return moved.Succeeded() ? null : moved.Reason;
        }

        if (args.Place is { } place)
        {
            context.Write(Bodies).Add(id, place);
        }

        return null;
    }

    // World construction acts for whoever owns the holder.
    private EntityId Owner(SimContext context, EntityId holder) =>
        context.IsAlive(holder) && context.Read(Owners.Owners).TryGet(holder, out var owned) ? owned.Owner : default;

    private bool Near(SimContext context, EntityId actor, WorldPosition target)
    {
        var bodies = context.Read(Bodies);
        if (actor.IsNone || !bodies.TryGet(actor, out var body))
        {
            return false;
        }

        long dx = (long)body.Position.X - target.X, dz = (long)body.Position.Z - target.Z;
        return Math.Abs(dx) <= Reach && Math.Abs(dz) <= Reach;
    }

    private string? CanTake(SimContext context, EntityId actor, EntityId item) =>
        context.Read(Bodies).TryGet(item, out var body) && Near(context, actor, body.Position) ? null : GoodsRejection.OutOfReach;

    private string? CanPlace(SimContext context, EntityId actor, EntityId item, in SpatialBody place) =>
        Near(context, actor, place.Position) ? null : GoodsRejection.OutOfReach;

    private static PhysicalCatalog CreatePhysical()
    {
        static PhysicalDefinition Box(string name, double size, double height)
        {
            const double Cell = 0.1;
            var cells = (int)Math.Round(size / Cell);
            var mask = GroundMask.Create(Cell, -cells / 2, -cells / 2, cells, cells, static (_, _) => true);
            var interval = new MeterRange(0, height);
            var bounds = new LocalBox(new(-size / 2, size / 2), interval, new(-size / 2, size / 2));
            return new PhysicalDefinition(name, [new PhysicalState("whole", 1, bounds, [new RoleGeometry("movement", mask, interval)])]);
        }

        return new PhysicalCatalog(["movement"], [Box("person", 0.4, 1.8), Box("item", 0.2, 0.2), Box("crate", 1, 1)]);
    }
}

using System.Globalization;
using Engine.Simulation;

namespace Engine.Gameplay.Items;

/// <summary>The definition of an individual item, which keeps its own identity and state.</summary>
public readonly record struct ItemOf<TDefinition>(DefinitionId<TDefinition> Definition)
    where TDefinition : class, IDefinition;

/// <summary>A collection entity: a positive quantity of one definition sharing one authored state.</summary>
public readonly record struct Stack<TDefinition, TState>(DefinitionId<TDefinition> Definition, long Quantity, TState State)
    where TDefinition : class, IDefinition
    where TState : unmanaged, IEquatable<TState>;

/// <summary>For kinds whose collections have no state of their own.</summary>
public readonly record struct NoState;

/// <summary>
/// The authored representation rules of one kind of item: what a definition weighs, fits and may be converted
/// to, and how collection state is partitioned and combined. The defaults convert only what loses nothing.
/// </summary>
public abstract class ItemRules<TDefinition, TState>
    where TDefinition : class, IDefinition
    where TState : unmanaged, IEquatable<TState>
{
    public abstract Item Traits(TDefinition definition);

    /// <summary>Mass of one unit; not negative. Ignored without a mass policy.</summary>
    public virtual long UnitMass(TDefinition definition) => 0;

    /// <summary>Whether it may be kept as interchangeable stock, without any identity or state.</summary>
    public virtual bool Stockable(TDefinition definition) => true;

    /// <summary>Whether it may exist as a collection entity.</summary>
    public virtual bool Stackable(TDefinition definition) => true;

    /// <summary>The state a collection made from stock starts with.</summary>
    public virtual TState Materialized(TDefinition definition) => default;

    /// <summary>Whether this state may be given up when a collection becomes stock.</summary>
    public virtual bool Representable(TDefinition definition, in TState state) => state.Equals(Materialized(definition));

    /// <summary>
    /// The states of the remaining and the separated part of a partial split. False refuses it. Only a kind
    /// without state (<see cref="NoState"/>) splits by default: copying arbitrary state could duplicate it.
    /// </summary>
    public virtual bool TrySplit(TDefinition definition, in TState source, long separated, long total, out TState remaining, out TState part)
    {
        remaining = part = source;
        return typeof(TState) == typeof(NoState);
    }

    /// <summary>
    /// The state of what remains after using up part of a collection. False refuses it. Only a kind without
    /// state consumes partially by default, since unchanged state may no longer fit the smaller quantity.
    /// </summary>
    public virtual bool TryConsume(TDefinition definition, in TState source, long consumed, long total, out TState remaining)
    {
        remaining = source;
        return typeof(TState) == typeof(NoState);
    }

    /// <summary>
    /// The state of two collections made one. False refuses. Only a kind without state (<see cref="NoState"/>)
    /// merges by default: keeping one of two equal states could lose what the other holds.
    /// </summary>
    public virtual bool TryMerge(
        TDefinition definition, in TState survivor, long survivorQuantity, in TState other, long otherQuantity, out TState merged)
    {
        merged = survivor;
        return typeof(TState) == typeof(NoState);
    }

    /// <summary>
    /// Why an entity carries something a split, merge or aggregation would drop or fail to divide, such as a
    /// charge of its own component. Null when the collection state is all there is. Runs under exclusive access.
    /// </summary>
    public virtual string? Unmatched(SimContext context, EntityId id) => null;
}

public readonly record struct StockTransfer<TDefinition>(
    EntityId From, EntityId To, DefinitionId<TDefinition> Definition, long Amount, EntityId Actor = default)
    where TDefinition : class, IDefinition;

/// <summary>Stock that gameplay creates or uses up at one holder, such as a harvest or a recipe input.</summary>
public readonly record struct StockChange<TDefinition>(
    EntityId Holder, DefinitionId<TDefinition> Definition, long Amount, EntityId Actor = default)
    where TDefinition : class, IDefinition;

public readonly record struct SplitStack(EntityId Source, long Amount, EntityId Destination, EntityId Actor = default);

public readonly record struct MergeStacks(EntityId Survivor, EntityId Other, EntityId Actor = default);

public readonly record struct ConsumeStack(EntityId Stack, long Amount, EntityId Actor = default);

public readonly record struct Materialize<TDefinition>(
    EntityId Holder, DefinitionId<TDefinition> Definition, long Amount, EntityId Destination, EntityId Actor = default)
    where TDefinition : class, IDefinition;

public readonly record struct AggregateStack(EntityId Stack, EntityId Holder, EntityId Actor = default);

/// <summary>
/// The entity an operation made or moved. <see cref="Id"/> is default when it was refused. Composed into an
/// outer scope it is provisional until that scope commits.
/// </summary>
public readonly record struct Created(EntityId Id, CommitResult Result);

/// <summary>What the inventory needs of every stock store to dispose of a holder's stock.</summary>
internal interface IStockLedger
{
    bool Holds(SimContext context, EntityId holder);

    /// <summary>Moves all of it, one definition at a time; the first refusal stops.</summary>
    string? TransferAll(SimContext context, EntityId from, EntityId to, EntityId actor);

    void Discard(SimContext context, EntityId holder);

    /// <summary>Turns all of it into collections inside the holder, so that they can be placed.</summary>
    string? MaterializeAll(SimContext context, EntityId holder);
}

/// <summary>
/// The stores and operations of one typed set of definitions in an inventory: sparse stock per holder and
/// definition, collection entities and individual items. No operation searches the catalog or the world.
/// </summary>
public sealed class ItemKind<TDefinition, TState> : IStockLedger
    where TDefinition : class, IDefinition
    where TState : unmanaged, IEquatable<TState>
{
    private readonly Inventory _inventory;
    private readonly ItemRules<TDefinition, TState> _rules;

    public ItemKind(Inventory inventory, string name, DefinitionCatalog<TDefinition> catalog, ItemRules<TDefinition, TState> rules)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(rules);
        _inventory = inventory;
        _rules = rules;
        Catalog = catalog;
        var world = inventory.Items.World;
        Stock = world.RegisterRelationship<EntityId, DefinitionId<TDefinition>, long>($"{name}.stock", EndpointPolicy.Live, EndpointPolicy.Domain);
        Stock.Require("stock.positive", static (in long amount) => amount > 0);
        Stacks = world.RegisterComponent<Stack<TDefinition, TState>>($"{name}.stacks");
        Stacks.Require("stack.positive", static (in Stack<TDefinition, TState> stack) => stack.Quantity > 0);
        Individuals = world.RegisterComponent<ItemOf<TDefinition>>($"{name}.items");
        inventory.Register(this);

        ReadAccess = AccessSet.Union(inventory.ReadAccess, AccessSet.Of(Access.Read(Stock), Access.Read(Stacks), Access.Read(Individuals)));
        var stock = AccessSet.Union(
            inventory.ReadAccess, AccessSet.Of(Access.Structure(Stock)), inventory.Mass?.WriteAccess ?? AccessSet.None);

        Transfer = Composed.Atomic<StockTransfer<TDefinition>>("stock.transfer." + name, stock, TransferBody);
        CanTransfer = Operation.Define<StockTransfer<TDefinition>, string?>(
            "stock.can-transfer." + name,
            ReadAccess,
            (context, t) => t.From.IsNone || t.To.IsNone
                ? InventoryRejection.Gone
                : Check(context, t.From, t.To, t.Definition, t.Amount, t.Actor, out _));
        Produce = Composed.Atomic<StockChange<TDefinition>>("stock.produce." + name, stock, (context, change) =>
            change.Holder.IsNone
                ? Decision.Reject(InventoryRejection.Gone)
                : Run(context, default, change.Holder, change.Definition, change.Amount, change.Actor));
        Consume = Composed.Atomic<StockChange<TDefinition>>("stock.consume." + name, stock, (context, change) =>
            change.Holder.IsNone
                ? Decision.Reject(InventoryRejection.Gone)
                : Run(context, change.Holder, default, change.Definition, change.Amount, change.Actor));

        Split = Creating<SplitStack>("stack.split." + name, SplitBody);
        Materialize = Creating<Materialize<TDefinition>>("stack.materialize." + name, MaterializeBody);
        Merge = Composed.Atomic<MergeStacks>("stack.merge." + name, AccessSet.Exclusive, MergeBody);
        Aggregate = Composed.Atomic<AggregateStack>("stack.aggregate." + name, AccessSet.Exclusive, AggregateBody);
        ConsumeFromStack = Composed.Atomic<ConsumeStack>("stack.consume." + name, AccessSet.Exclusive, ConsumeStackBody);
    }

    /// <summary>
    /// Declares the stock, stacks and individual items of this kind. The game names the catalog with
    /// <see cref="SaveDeclarations.Definitions"/> and declares the inventory. With a mass policy a save depends
    /// on the unit masses.
    /// </summary>
    public void Declare(SaveDeclaration save)
    {
        ArgumentNullException.ThrowIfNull(save);
        save.Saved(Stock);
        save.Saved(Stacks);
        save.Saved(Individuals);
        if (_inventory.Mass is not null)
        {
            var masses = Catalog.Ids.Select(id => _rules.UnitMass(Catalog[id]).ToString(CultureInfo.InvariantCulture)).ToArray();
            save.DefinitionFacts.Add((typeof(TDefinition), (_, slot) => masses[slot - 1]));
        }
    }

    public DefinitionCatalog<TDefinition> Catalog { get; }

    /// <summary>Holder and definition to a positive amount; an emptied pair is removed.</summary>
    public RelationshipStore<EntityId, DefinitionId<TDefinition>, long> Stock { get; }

    public ComponentStore<Stack<TDefinition, TState>> Stacks { get; }

    public ComponentStore<ItemOf<TDefinition>> Individuals { get; }

    public AccessSet ReadAccess { get; }

    /// <summary>Moves interchangeable stock between holders. Onto itself it is validated and changes nothing.</summary>
    public Operation<StockTransfer<TDefinition>, CommitResult> Transfer { get; }

    /// <summary>Read only: null when <see cref="Transfer"/> would be accepted now.</summary>
    public Operation<StockTransfer<TDefinition>, string?> CanTransfer { get; }

    public Operation<StockChange<TDefinition>, CommitResult> Produce { get; }

    public Operation<StockChange<TDefinition>, CommitResult> Consume { get; }

    /// <summary>
    /// Separates part of a collection into a new one in the destination; the source keeps its identity. All of
    /// it moves the source itself. Exclusive.
    /// </summary>
    public Operation<SplitStack, Created> Split { get; }

    /// <summary>Takes stock and makes a collection of it. Exclusive.</summary>
    public Operation<Materialize<TDefinition>, Created> Materialize { get; }

    /// <summary>Adds the other collection to the survivor and destroys the other. Exclusive.</summary>
    public Operation<MergeStacks, CommitResult> Merge { get; }

    /// <summary>Turns a collection into stock of a holder and destroys it. Exclusive.</summary>
    public Operation<AggregateStack, CommitResult> Aggregate { get; }

    /// <summary>Uses up part of a collection; using all of it destroys it. Exclusive.</summary>
    public Operation<ConsumeStack, CommitResult> ConsumeFromStack { get; }

    /// <summary>The amount of one definition at a holder; zero when it holds none.</summary>
    public long Amount(SimContext context, EntityId holder, DefinitionId<TDefinition> definition) =>
        context.Read(Stock).TryGet(holder, definition, out var amount) ? amount : 0;

    /// <summary>The stock of one holder. A pair's target is the definition.</summary>
    public RelationshipList<EntityId, DefinitionId<TDefinition>, long> StockOf(SimContext context, EntityId holder) =>
        context.Read(Stock).From(holder);

    /// <summary>Makes a new entity an individual item of a definition, inside an atomic scope.</summary>
    public void InitializeItem(
        SimContext context, EntityId id, DefinitionId<TDefinition> definition, Container? container = null, long limit = long.MaxValue)
    {
        var data = Catalog[definition];
        _inventory.Initialize(context, id, _rules.Traits(data), container, _rules.UnitMass(data), limit);
        context.Write(Individuals).Add(id, new ItemOf<TDefinition>(definition));
    }

    /// <summary>Makes a new entity a collection, inside an atomic scope. Null, or why not, with nothing added.</summary>
    public string? InitializeStack(SimContext context, EntityId id, DefinitionId<TDefinition> definition, long quantity, in TState state)
    {
        if (!Catalog.TryGet(definition, out var data))
        {
            return InventoryRejection.UnknownDefinition;
        }

        if (!_rules.Stackable(data))
        {
            return InventoryRejection.NotConvertible;
        }

        if (quantity <= 0)
        {
            return InventoryRejection.Amount;
        }

        if (!TryMass(data, quantity, out var mass))
        {
            return MassRejection.Overflow;
        }

        _inventory.Initialize(context, id, _rules.Traits(data), container: null, ownMass: mass);
        context.Write(Stacks).Add(id, new Stack<TDefinition, TState>(definition, quantity, state));
        return null;
    }

    bool IStockLedger.Holds(SimContext context, EntityId holder) => context.Read(Stock).From(holder).Count != 0;

    string? IStockLedger.TransferAll(SimContext context, EntityId from, EntityId to, EntityId actor)
    {
        while (TryFirst(context, from, out var definition, out var amount))
        {
            if (Check(context, from, to, definition, amount, actor, out var plan) is { } reason)
            {
                return reason;
            }

            ApplyStock(context, from, to, definition, amount, in plan);
        }

        return null;
    }

    void IStockLedger.Discard(SimContext context, EntityId holder)
    {
        while (TryFirst(context, holder, out var definition, out _))
        {
            context.Write(Stock).Remove(holder, definition);
        }
    }

    string? IStockLedger.MaterializeAll(SimContext context, EntityId holder)
    {
        while (TryFirst(context, holder, out var definition, out var amount))
        {
            var data = Catalog[definition];
            if (!_rules.Stackable(data))
            {
                return InventoryRejection.NotConvertible;
            }

            // The holder's carried mass is the same before and after: the new collection weighs what the stock did.
            var id = context.CreateEntity();
            if (InitializeStack(context, id, definition, amount, _rules.Materialized(data)) is { } reason)
            {
                return reason;
            }

            context.Write(Stock).Remove(holder, definition);
            _inventory.Link(context, id, holder, 0);
        }

        return null;
    }

    // One entry at a time: the store is not changed while it is enumerated.
    private bool TryFirst(SimContext context, EntityId holder, out DefinitionId<TDefinition> definition, out long amount)
    {
        foreach (var entry in context.Read(Stock).From(holder))
        {
            (definition, amount) = (entry.Target, entry.Value);
            return true;
        }

        (definition, amount) = (default, 0);
        return false;
    }

    private bool TryMass(TDefinition definition, long quantity, out long mass)
    {
        var product = (Int128)quantity * _rules.UnitMass(definition);
        var fits = product >= 0 && product <= long.MaxValue;
        mass = fits ? (long)product : 0;
        return fits;
    }

    private string? CheckRoom(SimContext context, EntityId holder, TDefinition definition) =>
        !context.Read(_inventory.Containers).TryGet(holder, out var container) ? InventoryRejection.NoContainer
        : (_rules.Traits(definition).Categories & container.Accepts) == 0 ? InventoryRejection.Incompatible
        : null;

    /// <summary>
    /// The one feasibility calculation of stock: default <paramref name="from"/> creates it, default
    /// <paramref name="to"/> uses it up.
    /// </summary>
    private string? Check(
        SimContext context,
        EntityId from,
        EntityId to,
        DefinitionId<TDefinition> definition,
        long amount,
        EntityId actor,
        out StockPlan plan)
    {
        plan = default;
        if (!Catalog.TryGet(definition, out var data))
        {
            return InventoryRejection.UnknownDefinition;
        }

        if (!_rules.Stockable(data))
        {
            return InventoryRejection.NotConvertible;
        }

        if (amount < 0)
        {
            return InventoryRejection.Amount;
        }

        if ((!from.IsNone && !context.IsAlive(from)) || (!to.IsNone && !context.IsAlive(to)))
        {
            return InventoryRejection.Gone;
        }

        var stock = context.Read(Stock);
        long source = 0, target = 0;
        if (!from.IsNone)
        {
            stock.TryGet(from, definition, out source);
            if (amount > source)
            {
                return InventoryRejection.Insufficient;
            }
        }

        var moves = from != to;
        if (!to.IsNone && moves)
        {
            if (CheckRoom(context, to, data) is { } unfit)
            {
                return unfit;
            }

            stock.TryGet(to, definition, out target);
            if (amount > long.MaxValue - target)
            {
                return InventoryRejection.Overflow;
            }
        }

        if ((_inventory.Authorize(context, actor, from) ?? _inventory.Authorize(context, actor, to)) is { } denied)
        {
            return denied;
        }

        long mass = 0;
        if (moves && _inventory.Mass is { } policy)
        {
            if (!TryMass(data, amount, out mass))
            {
                return MassRejection.Overflow;
            }

            if (policy.Check(context, _inventory, from, -mass, to, mass) is { } heavy)
            {
                return heavy;
            }
        }

        plan = new StockPlan(source, target, mass);
        return null;
    }

    private void ApplyStock(
        SimContext context, EntityId from, EntityId to, DefinitionId<TDefinition> definition, long amount, in StockPlan plan)
    {
        if (amount == 0 || from == to)
        {
            return;
        }

        var stock = context.Write(Stock);
        if (!from.IsNone)
        {
            if (amount == plan.Source)
            {
                stock.Remove(from, definition);
            }
            else
            {
                stock.Set(from, definition, plan.Source - amount);
            }
        }

        if (!to.IsNone)
        {
            if (plan.Target == 0)
            {
                stock.Add(to, definition, amount);
            }
            else
            {
                stock.Set(to, definition, plan.Target + amount);
            }
        }

        _inventory.Mass?.Apply(context, _inventory, from, -plan.Mass, to, plan.Mass);
    }

    private Decision Run(
        SimContext context, EntityId from, EntityId to, DefinitionId<TDefinition> definition, long amount, EntityId actor)
    {
        if (Check(context, from, to, definition, amount, actor, out var plan) is { } reason)
        {
            return Decision.Reject(reason);
        }

        ApplyStock(context, from, to, definition, amount, in plan);
        return Decision.Commit;
    }

    private Decision TransferBody(SimContext context, StockTransfer<TDefinition> t) =>
        t.From.IsNone || t.To.IsNone
            ? Decision.Reject(InventoryRejection.Gone)
            : Run(context, t.From, t.To, t.Definition, t.Amount, t.Actor);

    // Creation is rare and exclusive; the holder of the new identity is allocated per call.
    private static Operation<TArgs, Created> Creating<TArgs>(string name, CreatingBody<TArgs> body) =>
        Operation.Define<TArgs, Created>(name, AccessSet.Exclusive, (context, args) =>
        {
            var made = new Made();
            var result = context.Atomic((args, made, body), static (scope, s) => s.body(scope, s.args, out s.made.Id));
            return new Created(result.Succeeded() ? made.Id : default, result);
        });

    /// <summary>A collection that may be divided, combined or converted: of this kind, and all state known.</summary>
    private string? CheckCollection(SimContext context, EntityId id, out Stack<TDefinition, TState> stack)
    {
        stack = default;
        if (!context.IsAlive(id))
        {
            return InventoryRejection.Gone;
        }

        if (!context.Read(Stacks).TryGet(id, out stack))
        {
            return InventoryRejection.NotAnItem;
        }

        if (_inventory.Contents(context, id).Count != 0 || _inventory.HoldsStock(context, id))
        {
            return InventoryRejection.NotEmpty;
        }

        return _rules.Unmatched(context, id);
    }

    private bool IsPlaced(SimContext context, EntityId id, EntityId parent) =>
        parent.IsNone && _inventory.Presence is { } presence && presence.IsPlaced(context, id);

    private Decision SplitBody(SimContext context, SplitStack split, out EntityId made)
    {
        made = default;
        if (CheckCollection(context, split.Source, out var source) is { } unfit)
        {
            return Decision.Reject(unfit);
        }

        if (split.Amount <= 0 || split.Amount > source.Quantity)
        {
            return Decision.Reject(InventoryRejection.Amount);
        }

        var parent = _inventory.ParentOf(context, split.Source, out var role);
        if (split.Amount == source.Quantity)
        {
            // The move authorizes the holders; the collection's own protection applies too.
            if (_inventory.Authorize(context, split.Actor, split.Source) is { } guarded)
            {
                return Decision.Reject(guarded);
            }

            var move = new MoveItem(split.Source, parent, split.Destination, 0, split.Actor);
            if (_inventory.CheckMove(context, in move, placed: false, out var plan) is { } refused)
            {
                return Decision.Reject(refused);
            }

            _inventory.Apply(context, in move, in plan);
            made = split.Source;
            return Decision.Commit;
        }

        // Taking part of what lies in the world would be a pickup without its reach rule.
        if (IsPlaced(context, split.Source, parent))
        {
            return Decision.Reject(InventoryRejection.Placed);
        }

        var data = Catalog[source.Definition];
        if (!context.IsAlive(split.Destination))
        {
            return Decision.Reject(InventoryRejection.Gone);
        }

        if ((CheckRoom(context, split.Destination, data) ??
            _inventory.Authorize(context, split.Actor, split.Source) ??
            _inventory.Authorize(context, split.Actor, split.Destination)) is { } reason)
        {
            return Decision.Reject(reason);
        }

        if (!_rules.TrySplit(data, source.State, split.Amount, source.Quantity, out var remaining, out var part))
        {
            return Decision.Reject(InventoryRejection.UnmatchedState);
        }

        long mass = 0;
        if (_inventory.Mass is { } policy)
        {
            if (!TryMass(data, split.Amount, out mass))
            {
                return Decision.Reject(MassRejection.Overflow);
            }

            if (!policy.TryTotal(context, split.Destination, out _) || !policy.TryTotal(context, split.Source, out _))
            {
                return Decision.Reject(MassRejection.Unweighed);
            }

            if (policy.Check(context, _inventory, parent, -mass, split.Destination, mass) is { } heavy)
            {
                return Decision.Reject(heavy);
            }

            policy.AdjustOwn(context, split.Source, -mass);
        }

        context.Write(Stacks).Set(split.Source, source with { Quantity = source.Quantity - split.Amount, State = remaining });
        made = context.CreateEntity();
        if (InitializeStack(context, made, source.Definition, split.Amount, part) is { } failed)
        {
            return Decision.Reject(failed);
        }

        _inventory.Link(context, made, split.Destination, 0);
        _inventory.Mass?.Apply(context, _inventory, parent, -mass, split.Destination, mass);
        return Decision.Commit;
    }

    private Decision MaterializeBody(SimContext context, Materialize<TDefinition> args, out EntityId made)
    {
        made = default;
        if (!Catalog.TryGet(args.Definition, out var data))
        {
            return Decision.Reject(InventoryRejection.UnknownDefinition);
        }

        if (!_rules.Stackable(data) || !_rules.Stockable(data))
        {
            return Decision.Reject(InventoryRejection.NotConvertible);
        }

        if (args.Amount <= 0)
        {
            return Decision.Reject(InventoryRejection.Amount);
        }

        if (!context.IsAlive(args.Holder) || !context.IsAlive(args.Destination))
        {
            return Decision.Reject(InventoryRejection.Gone);
        }

        var held = Amount(context, args.Holder, args.Definition);
        if (args.Amount > held)
        {
            return Decision.Reject(InventoryRejection.Insufficient);
        }

        if ((CheckRoom(context, args.Destination, data) ??
            _inventory.Authorize(context, args.Actor, args.Holder) ??
            _inventory.Authorize(context, args.Actor, args.Destination)) is { } reason)
        {
            return Decision.Reject(reason);
        }

        long mass = 0;
        if (_inventory.Mass is { } policy)
        {
            if (!TryMass(data, args.Amount, out mass))
            {
                return Decision.Reject(MassRejection.Overflow);
            }

            if (!policy.TryTotal(context, args.Destination, out _))
            {
                return Decision.Reject(MassRejection.Unweighed);
            }

            if (policy.Check(context, _inventory, args.Holder, -mass, args.Destination, mass) is { } heavy)
            {
                return Decision.Reject(heavy);
            }
        }

        if (args.Amount == held)
        {
            context.Write(Stock).Remove(args.Holder, args.Definition);
        }
        else
        {
            context.Write(Stock).Set(args.Holder, args.Definition, held - args.Amount);
        }

        made = context.CreateEntity();
        if (InitializeStack(context, made, args.Definition, args.Amount, _rules.Materialized(data)) is { } failed)
        {
            return Decision.Reject(failed);
        }

        _inventory.Link(context, made, args.Destination, 0);
        _inventory.Mass?.Apply(context, _inventory, args.Holder, -mass, args.Destination, mass);
        return Decision.Commit;
    }

    private Decision MergeBody(SimContext context, MergeStacks merge)
    {
        if ((CheckCollection(context, merge.Survivor, out var survivor) ??
            CheckCollection(context, merge.Other, out _)) is { } unfit)
        {
            return Decision.Reject(unfit);
        }

        // Each walk covers the collection itself and every holder around it.
        if ((_inventory.Authorize(context, merge.Actor, merge.Survivor) ??
            _inventory.Authorize(context, merge.Actor, merge.Other)) is { } denied)
        {
            return Decision.Reject(denied);
        }

        if (merge.Survivor == merge.Other)
        {
            return Decision.Commit;
        }

        var other = context.Read(Stacks).Get(merge.Other);
        if (other.Definition != survivor.Definition)
        {
            return Decision.Reject(InventoryRejection.Incompatible);
        }

        var to = _inventory.ParentOf(context, merge.Survivor);
        var from = _inventory.ParentOf(context, merge.Other, out var role);
        if (IsPlaced(context, merge.Survivor, to) || IsPlaced(context, merge.Other, from))
        {
            return Decision.Reject(InventoryRejection.Placed);
        }

        var data = Catalog[survivor.Definition];
        if (!_rules.TryMerge(data, survivor.State, survivor.Quantity, other.State, other.Quantity, out var merged))
        {
            return Decision.Reject(InventoryRejection.UnmatchedState);
        }

        if (other.Quantity > long.MaxValue - survivor.Quantity)
        {
            return Decision.Reject(InventoryRejection.Overflow);
        }

        long mass = 0;
        if (_inventory.Mass is { } policy)
        {
            if (!policy.TryTotal(context, merge.Other, out mass) || !policy.TryTotal(context, merge.Survivor, out var total))
            {
                return Decision.Reject(MassRejection.Unweighed);
            }

            if (mass > long.MaxValue - total)
            {
                return Decision.Reject(MassRejection.Overflow);
            }

            if (policy.Check(context, _inventory, from, -mass, to, mass) is { } heavy)
            {
                return Decision.Reject(heavy);
            }

            policy.AdjustOwn(context, merge.Survivor, mass);
        }

        _inventory.Unlink(context, merge.Other, from, role);
        _inventory.Mass?.Apply(context, _inventory, from, -mass, to, mass);
        context.Write(Stacks).Set(merge.Survivor, survivor with { Quantity = survivor.Quantity + other.Quantity, State = merged });
        context.DestroyEntity(merge.Other);
        return Decision.Commit;
    }

    private Decision AggregateBody(SimContext context, AggregateStack args)
    {
        if (CheckCollection(context, args.Stack, out var stack) is { } unfit)
        {
            return Decision.Reject(unfit);
        }

        var data = Catalog[stack.Definition];
        if (!_rules.Stockable(data))
        {
            return Decision.Reject(InventoryRejection.NotConvertible);
        }

        if (!_rules.Representable(data, stack.State))
        {
            return Decision.Reject(InventoryRejection.UnmatchedState);
        }

        var parent = _inventory.ParentOf(context, args.Stack, out var role);
        if (IsPlaced(context, args.Stack, parent))
        {
            return Decision.Reject(InventoryRejection.Placed);
        }

        if (!context.IsAlive(args.Holder) || args.Holder == args.Stack)
        {
            return Decision.Reject(InventoryRejection.Gone);
        }

        if ((CheckRoom(context, args.Holder, data) ??
            _inventory.Authorize(context, args.Actor, args.Stack) ??
            _inventory.Authorize(context, args.Actor, args.Holder)) is { } reason)
        {
            return Decision.Reject(reason);
        }

        var held = Amount(context, args.Holder, stack.Definition);
        if (stack.Quantity > long.MaxValue - held)
        {
            return Decision.Reject(InventoryRejection.Overflow);
        }

        long mass = 0;
        if (_inventory.Mass is { } policy)
        {
            if (!policy.TryTotal(context, args.Stack, out mass))
            {
                return Decision.Reject(MassRejection.Unweighed);
            }

            if (policy.Check(context, _inventory, parent, -mass, args.Holder, mass) is { } heavy)
            {
                return Decision.Reject(heavy);
            }
        }

        _inventory.Unlink(context, args.Stack, parent, role);
        _inventory.Mass?.Apply(context, _inventory, parent, -mass, args.Holder, mass);
        if (held == 0)
        {
            context.Write(Stock).Add(args.Holder, stack.Definition, stack.Quantity);
        }
        else
        {
            context.Write(Stock).Set(args.Holder, stack.Definition, held + stack.Quantity);
        }

        context.DestroyEntity(args.Stack);
        return Decision.Commit;
    }

    private Decision ConsumeStackBody(SimContext context, ConsumeStack args)
    {
        if (CheckCollection(context, args.Stack, out var stack) is { } unfit)
        {
            return Decision.Reject(unfit);
        }

        if (args.Amount < 0 || args.Amount > stack.Quantity)
        {
            return Decision.Reject(args.Amount < 0 ? InventoryRejection.Amount : InventoryRejection.Insufficient);
        }

        // Using up what lies in the world would take it without the pickup rules.
        var parent = _inventory.ParentOf(context, args.Stack, out var role);
        if (IsPlaced(context, args.Stack, parent))
        {
            return Decision.Reject(InventoryRejection.Placed);
        }

        if (_inventory.Authorize(context, args.Actor, args.Stack) is { } denied)
        {
            return Decision.Reject(denied);
        }

        if (args.Amount == 0)
        {
            return Decision.Commit;
        }

        var data = Catalog[stack.Definition];
        var remaining = stack.State;
        if (args.Amount != stack.Quantity &&
            !_rules.TryConsume(data, stack.State, args.Amount, stack.Quantity, out remaining))
        {
            return Decision.Reject(InventoryRejection.UnmatchedState);
        }

        long mass = 0;
        if (_inventory.Mass is { } policy)
        {
            if (!TryMass(data, args.Amount, out mass) || !policy.TryTotal(context, args.Stack, out _))
            {
                return Decision.Reject(MassRejection.Unweighed);
            }

            if (policy.Check(context, _inventory, parent, -mass, default, 0) is { } reason)
            {
                return Decision.Reject(reason);
            }

            policy.AdjustOwn(context, args.Stack, -mass);
        }

        _inventory.Mass?.Apply(context, _inventory, parent, -mass, default, 0);
        if (args.Amount == stack.Quantity)
        {
            _inventory.Unlink(context, args.Stack, parent, role);
            context.DestroyEntity(args.Stack);
        }
        else
        {
            context.Write(Stacks).Set(args.Stack, stack with { Quantity = stack.Quantity - args.Amount, State = remaining });
        }

        return Decision.Commit;
    }

    private delegate Decision CreatingBody<in TArgs>(SimContext context, TArgs args, out EntityId made);

    private readonly record struct StockPlan(long Source, long Target, long Mass);

    private sealed class Made
    {
        public EntityId Id;
    }
}

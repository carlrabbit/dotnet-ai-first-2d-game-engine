# Items, resources and inventory

Operative contract for items, stock, containment and transfer in `engine/`, delivered by [M068](../milestones/MILESTONE-068-items-resources-inventory.md) under [greenfield engineering](engineering.md). It adds no storage, transaction, scheduling or execution mechanism: state, access, atomicity and time are those of the [simulation core](simulation.md), [relationship storage](relationships.md) and [temporal execution](temporal-execution.md), and authoring follows [capability composition](capability-composition.md).

Code: `engine/src/Engine.Gameplay/Items/`. `Engine.Gameplay` still references only `Engine.Simulation`. Reference content and compositions are in `engine/src/Engine.Gameplay.Examples` (`Goods.cs`, `GoodsWorld.cs`, `FarmHomestead.cs`, `SurvivalLight.cs`).

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Simulation.Tests -c Release
dotnet test --project tests/Engine.Gameplay.Tests -c Release
dotnet test --project tests/Engine.Navigation.Tests -c Release
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- inventory
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Inventory*' --job short
```

`inventory` accepts `--out file.json` and exits non-zero if an unobserved operation on existing entities allocates per call, or if storage or carried totals drift over the mixed rounds.

## Parts

| Type | Role | Optional |
|---|---|---|
| `Inventory` | The one location authority: move, release, destroy, containment queries | |
| `ItemKind<TDefinition, TState>` | Stock, collections and individual items of one definition type; transfer and conversion | |
| `ItemRules<TDefinition, TState>` | The authored representation rules of one kind | |
| `MassPolicy`, `MassReservoirs` | Additive mass totals with carry limits | yes |
| `IAccessPolicy` (`OwnerAccess`) | Who may take from or put into a holder | yes |
| `IPlacement<TPlace>`, `ItemPlacement<TPlace>`, `SpatialPlacement` | Pickup, drop and destruction into the world | yes |
| `Spawning` | Creation composed of named, dependent initialization parts | |

The policies are chosen once, when the `Inventory` is composed. Every inventory operation applies the chosen ones.

## Authoring

Definitions are immutable typed C# records in `DefinitionCatalog<T>`. A kind is composed once over one definition type:

```csharp
var world = new SimulationWorld();
var mass = new MassPolicy(world);
var inventory = new Inventory(world, mass);
var goods = new ItemKind<GoodsDefinition, Condition>(inventory, "goods", catalog, rules);
```

A new item that uses existing mechanics is a registration module and configuration, nothing else:

```csharp
public static class ScrewGoods
{
    public static IEnumerable<GoodsDefinition> Define() =>
        [new("screw", GoodsCategory.Material, 8) { Stockable = true, Stackable = true, Physical = "item" }];
}
```

The one other line is its entry in the game's central module list (`GoodsModules.Standard`). `GoodsWorld` resolves every module, then validates each definition and its references (light, physical definition) before the world exists.

`Spawning.Define<TArgs>(name, parts)` builds an exclusive creation operation from parts that each declare their claims and the parts they need. A duplicate name or a missing or later dependency is refused when composed. A refusing part leaves no entity; the returned id is default unless the creation succeeded, and is provisional until the outermost scope commits.

## Location and containment

- `inventory.locations` maps item to holder with a role: 0 is containment, 1 to 32 a game authored attachment. An item has at most one holder. `inventory.attachments` is an index of the attached subset, written only together with it.
- An item needs `Item(categories, fits)`; a holder needs `Container(accepts, roles)`. An entity may have both. Containment needs a category the holder accepts; a role needs both the item to fit it and the holder to offer it, and is occupied once.
- Cycles, including ones made by earlier staged moves of the same scope, are refused by walking the holders. There is no nesting cap.
- `Move` names the holder the caller believes the item has (`From`); another one refuses `inventory.stale-source`. Moving onto its own place changes nothing. `Release` leaves it in no holder.
- Moving a holder writes nothing for its descendants. `TryGetPosition` derives an effective position from the nearest body around an item.
- A spatial body does not decide location. An item with a body and no holder is placed in the world, and a plain `Move` refuses it (`inventory.placed`): it is taken through `PickUp`. A contained item may keep a body of its own only by game policy, and the game then maintains its pose.

## Stock, collections and individuals

| Representation | State | Identity |
|---|---|---|
| Stock | positive amount per (holder, definition), sparse | none per unit |
| Collection | `Stack<TDefinition, TState>`: definition, positive quantity, one authored state | one entity |
| Individual | `ItemOf<TDefinition>` and any components of the game | one entity |

Stock uses a relationship store with a live holder and a domain definition id; an emptied pair is removed. No operation scans the catalog or the world. A dedicated `Reservoir` remains the way to hold a continuous quantity.

`Transfer`, `Produce` and `Consume` move, create and use up stock. `CanTransfer` runs the same calculation read only; the command recomputes it under its own claims. A transfer onto itself is validated and changes nothing.

Conversions need exclusive access:

| Operation | Identity | State |
|---|---|---|
| `Materialize` | stock becomes a new collection | `Materialized(definition)` |
| `Aggregate` | the collection is destroyed | refused unless `Representable(state)` |
| `Split` | the source keeps its identity with the remainder; splitting all moves the source | partial: `TrySplit`, refused by default for a stateful kind; all: unchanged |
| `Merge` | the named survivor stays, the other is destroyed | `TryMerge`, refused by default for a stateful kind, also between equal states |
| `ConsumeFromStack` | using all destroys it | partial: `TryConsume`, refused by default for a stateful kind |

`TrySplit`, `TryConsume` and `TryMerge` author how state is divided, what remains and how two states combine. Only a `NoState` kind does any of these by default; a stateful kind without the method is refused `inventory.unmatched-state`, with nothing changed, even when two states are equal. Merging a collection with itself stays an authorized no-op. The reference rules copy freshness, which holds for every unit alike, merge equal freshness and blend it to the lower value where a definition says so. State that is an amount for the whole collection is partitioned by the first two and added by `TryMerge`.

`Split`, `Merge`, `Aggregate` and `ConsumeFromStack` refuse a collection with contents or stock of its own, and whatever `Unmatched` reports (the reference rules report batteries and containers). A collection lying in the world is refused `inventory.placed` by all of them, including a full split and full consumption: it is picked up first. There is no in-place consumption.

With an access policy, these four authorize every affected collection and each holder around it (both operands of a merge, and the source of a split even when all of it moves), and also the destination holder. A refusal is `inventory.access-denied` with nothing changed. Nothing converts automatically, and a definition may allow only some representations.

## Mass and access

`Weight(Own, Carried, Limit)` is maintained on every weighed entity. A change is one net delta at up to two starting holders, applied to them and everything around them; common holders receive the net value, so moving between two pockets of a full backpack is accepted. Additions beyond a limit refuse `mass.capacity` or `mass.overflow`; removals stay possible from a holder over its limit. No descendant is visited.

`MassReservoirs` gives `Consume`, `Produce` and `Transfer` that adjust the totals in the same scope. A resource with unit mass 0, such as charge, contributes nothing. A game that selects the policy must route every mass carrying quantity change through these, including periodic and scheduled handlers. `IReservoirOperations` lets an existing capability take either these or `Quantities.Plain`.

`IAccessPolicy.Check` answers for one holder; the inventory asks it for the holder and each holder around it. `OwnerAccess` allows anyone at an unowned holder and only the owner at an owned one. The default actor is nobody, so an owned holder refuses it. Access and capacity are independent.

## Placement, pickup and drop

A game states what being in the world means by implementing `IPlacement<TPlace>`; `TPlace` carries everything explicit about a place, such as a navigation context. Nothing is inferred from coordinates. `SpatialPlacement` is the body alone, with the game's reach and placement rules as delegates.

`ItemPlacement<TPlace>` composes `PickUp`, `Drop` and their `CanPickUp`, `CanDrop` queries, and `DestroyDropping`, claiming the union of inventory and placement access. A game with navigation adds `navigation.Members` next to the body in `Withdraw` and `Place`, and claims both (see `ItemPlacementTests`). Items need no membership. Navigation queries are still not made against staged changes.

```csharp
var placement = new SpatialPlacement(bodies, canTake, canPlace);
var inventory = new Inventory(world, presence: placement);
var items = new ItemPlacement<SpatialBody>(inventory, placement);
clock.Execute(items.Drop, new(item, holder, new SpatialBody(position, default, definition)));
clock.Execute(items.PickUp, new(item, holder, Actor: holder));
```

## Destruction

`Destroy` takes an explicit disposition: `Refuse` (only something empty), `Transfer` (contents, attached items and stock go to another holder under its rules) or `DestroyContents` (leaf first, iteratively, at any depth). The destroyed subtree leaves the surrounding totals once. `DestroyDropping` turns stock into collections and places every direct content at one place. Any refusal restores everything.

`DestroyEntity` and raw store writes are trusted operations outside these guarantees: the relationship store drops the pairs of a destroyed entity, but totals and stock are not disposed of as gameplay would.

## Outcomes

Reasons are the constants of `InventoryRejection` (`inventory.*`) and `MassRejection` (`mass.*`), plus the access policy's and placement's own. A nested refusal dooms the whole outer scope. A default or destroyed id is refused; an id this world never issued may instead be reported as misuse.

## Reference compositions

- **Farm-Punk** (`FarmHomestead`): the selected recipe initializes its own reservoirs and their mass; a blocked output, by room or by carry limit, stays the terminal `OutputBlocked`; product is packed into stock; a member reports depot stock as shared knowledge. Two collectors can act on one report and only what is really there moves. Stale knowledge authorizes nothing.
- **Zombie Survival** (`GoodsWorld`, `SurvivalLight`): scavenging into nested containers, and a flashlight attached to the hand role. The `Equipment` component and its scan over all holders are gone; a destroyed light frees the hand. Unequipping switches the light off and stows it with the holder if the holder accepts it, otherwise releases it.

## Detached projection

`StockBaseline` and `MassBaseline` project known holdings and carried weight with sparse per-branch deltas. Missing is unknown, not empty. Live and projected capacity use the same net arithmetic. See [decision-making](decision-making.md).

## Performance

Hot paths: stock lookup and transfer, entry removal and addition, containment moves, capacity checks. Target: no recurring managed allocation after warm-up and established capacity. Entity creation, exclusive conversions and observation evidence are accounted separately.

Cost of a move: the two holder chains (depth), and the holder's attached items for a role. It does not depend on catalog size, on other stock entries or on the number of descendants.

Evidence on 2026-12-29 (Windows 11 10.0.26300, i7-8650U, 8 logical processors, SDK 10.0.404, runtime 10.0.15, workstation GC, shared machine; timing is diagnostic only).

BenchmarkDotNet short job, 1,000 and 10,000 stock entries, depth 1 and 8. Means ranged widely in this short run; allocation is the finding:

| Case | Mean range per operation | Allocated |
|---|---|---|
| Stock lookup | 170–235 ns | 0 B |
| Stock transfer | 1.15–1.30 µs | 0 B |
| Stock entry remove and add | 1.26–2.99 µs | 0 B |
| Containment move | 1.25–8.95 µs | 0 B |
| Capacity refusal | 0.50–0.67 µs | 0 B |
| Split, merge, materialize, aggregate | 2.3 µs | 16 B |

`inventory` characterization, per shape: definitions 100 or 10,000; other entries 1,000 or 10,000; depth 1, 8 or 32; descendants of the moved bag 0 or 1,000.

- 5,000 warmed calls of each unobserved operation on existing entities allocated 0 B in every shape.
- Records changed per command: transfer 4 and entry remove and add 4 in every shape; move 4 at depth 1 (also with 1,000 descendants or 10,000 definitions), 18 at depth 8, 66 at depth 32: two per extra level, none per descendant.
- 3 rounds of 26,000 mixed operations each, including 8,000 conversions: 128,000–129,680 B allocated per round (64 B per conversion group of four), no collections, and unchanged entity slots, pair counts and reserved capacities. Retained managed memory after a forced full collection rose by 112 B per round, the size of the measurement's own result records.
- Base shape storage: 1,003 stock pairs in capacity 1,024; with 10,000 entries, 10,003 in 16,384. Retained memory of a populated world: about 0.29 MB (base), 2.1 MB (10,000 definitions or entries), 0.76 MB (1,000 descendants).
- Observed entry churn allocated 96 B per churn pair (48 B per command) with the subscription drained. Undrained evidence is retained until drained: 100 churns held 800 records, about 75 KB.

After the A1 correction of conversions, `inventory` was rerun with the same result: unchanged records per command, unchanged storage and retention, 0 B for the unobserved operations except 24 B in total over 10,000 containment moves of the base shape, and 320,000 B over 20,000 conversion commands (16 B each). The `*InventoryConversion*` short job gave 4.9 µs and 16 B per command; the mean differs from the earlier 2.3 µs on this shared machine and is diagnostic only.

After the A2 merge default, `inventory` gave the same allocations and records per command, and the conversion short job 1.6 µs and 16 B per command; its three conversion means so far (2.3, 4.9 and 1.6 µs) show the timing noise of this machine.

`InventoryAllocationTests` keeps the same workload and fails at one allocated byte per step or more, and requires unchanged storage over repeated conversions.

Because the drain of the flashlight now goes through attachments and the consume operation, `capability-temporal` was rerun: 1,336 B over 5,000 advancements, retained 25,014,952 → 25,016,192 B, completion queue unchanged.

## Limitations

- No crafting, economy, reservations (M069), planner, GUI, geometric packing or equipment framework. The inventory is [saved](persistence.md); a changed unit mass rejects a save that uses it.
- A capacity is judged by each operation on its own net delta, not at the end of an outer composed scope.
- Trusted writes and `DestroyEntity` can leave totals stale; a later removal may then refuse `mass.inconsistent`.
- Access covers holders. Reach applies to pickup and drop; who may reach a holder for a stock transfer is the access policy's matter.
- `DestroyDropping` uses one place for everything it drops, needs `Stackable` definitions for stock and refuses contents that already have a body.
- Whole store claims: conversions, creation and destruction are exclusive.
- Windows only; Linux and NativeAOT were not run.

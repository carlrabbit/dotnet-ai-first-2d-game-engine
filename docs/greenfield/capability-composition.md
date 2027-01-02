# Greenfield capability composition

Operative contract for gameplay authoring under `engine/src/Engine.Gameplay`, under [greenfield engineering](engineering.md). It adds no authority, execution or scheduling: state, access, atomicity and time are those of the [simulation core](simulation.md) and [temporal execution](temporal-execution.md). `Engine.Gameplay` references only `Engine.Simulation`; no SDL, multimedia or physical scene dependency.

A **capability** is reusable executable semantics: typed operations plus an authored description. It is not a component. Several capabilities may share one store, one capability may use several stores, and no entity carries a capability object or membership entry.

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Gameplay.Tests -c Release
dotnet run -c Release --project src/Engine.Gameplay.Examples -- catalog ../artifacts/greenfield/capabilities.json
dotnet run -c Release --project src/Engine.Gameplay.Examples -- describe farm.synthesis
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- capability-temporal
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Capability*' --job short
```

## Authoring a capability

1. **Definitions.** Shared data is a sealed immutable type implementing `IDefinition` (a stable authored `Name`). Collections are immutable copies. Freeze them in one `DefinitionCatalog<T>` per definition type per authored world configuration, with the domain's validator.
2. **State.** Individual configuration and state are unmanaged components; a component refers to a definition by `DefinitionId<T>`.
3. **Operations.** Define each once, with its access. Use `Composed.Atomic` for commands, with cached or static bodies so that calls do not allocate.
4. **Description.** Register the real operation instances in a `CapabilityCatalog`, with an applicability query, dependencies, configuration, guarantees, outcomes, examples and test references.

## Definition identity

`DefinitionId<T>` is a catalog identity and a one-based slot; lookup is an array access. `default` and ids of any other catalog, including an identical catalog of the same type, are rejected: `TryGet` returns false and the indexer throws. A catalog copies its input, reports every finding of its validator and duplicate or empty names in one `DefinitionException`, and issues no id if there is any. Ids are runtime values only; [persistence](persistence.md) stores names and translates them on load.

Deep immutability is an authoring obligation of the concrete definition types. It is not checked by reflection.

## Applicability, feasibility, knowledge

- **Applicability** asks whether a capability concerns a subject at all. Each capability registers a query for it, over authoritative state or definitions. It is structural: it does not depend on transient state such as a switch or a charge, which is for a further query.
- **Feasibility** asks whether a command would be accepted now. It is a command's rejection reason, or an estimate. An applicable synthesizer can be busy or short of energy; an equippable item can meet a full hand.
- **Knowledge** is what a character believes. Nothing here models it, and discovery metadata is for development tools, not for game characters.

## Composition and outcomes

Compose by calling `Invoke` with the parent's context. A parent declares `AccessSet.Union` of its parts once; access is checked against the admitted union, not per child, and a missing claim fails with `access.undeclared` and poisons the scope. Dynamic targets are claimed as whole stores.

| Inner result | Meaning |
|---|---|
| `Staged` | Accepted inside the outer scope; nothing is published yet. |
| `NoChange` | Accepted, nothing differed (top level only). |
| `Rejected` | Refused. A nested refusal dooms the whole outer scope; it is not a savepoint. |

`Succeeded()` means not rejected; only the outermost `IsCommitted` means published. Propagate a refusal with `Decision.Reject(result.Reason!)`. For an optional alternative, check with a read-only query before writing. Rejection reasons are constant strings. Request handlers return the outermost result.

## Dependencies and lifecycle

Static dependencies are validated before anything is created: catalog validators for definitions; `CapabilityCatalog.Create` for capability references; and the attach command for the components an individual needs. Missing ones are reported, never added. A capability `Requires` entry names another registered capability; self references are refused, longer cycles are not searched.

Attach and detach are ordinary commands over component membership. Detach refuses dependent work in progress or cleans it up explicitly. Low-level writes stay available to trusted code and are not intercepted.

Delayed work is a typed request. The owner stores the `RequestHandle`; the handler acts only if `context.Request` is not none, the entity still holds that state and the stored handle equals `context.Request`. This covers cancellation, detach and re-attach, destroyed and reused entities, duplicate requests and direct calls, without generation counters of their own.

## Quantities

`IReservoirOperations` supplies `Consume`, `Produce` and `Transfer` to a capability, so that a game with a mass policy can substitute `MassReservoirs` ([inventory](inventory.md)); `Quantities.Plain` is the default.

`Reservoir` is an amount of one `ResourceDefinition` in whole base units within a capacity. `Reservoir.Register` adds the `quantity.bounds` invariant. `Quantities.Consume`, `Produce` and `Transfer` are defined per store or store pair and refuse with `quantity.missing`, `negative`, `incompatible` (different resource), `insufficient` or `capacity`, without effect. Capacity is compared with remaining room, so sums cannot overflow. A transfer conserves the total; onto itself it changes nothing. Zero is accepted and changes nothing.

## Discovery

`CapabilityCatalog.ToJson()` writes every capability, or one by id, as JSON with `\n` line ends. Names, argument and result types and access claims are read from the registered operations, so they cannot drift from them; stores are named logically with mode and key range. Entries are ordinally sorted and contain no runtime ids, so equal compositions give equal bytes. Registration refuses duplicate ids, two different operations of one name, unknown or self references, a capability without an applicability query or without any other operation, and an applicability or other query whose operation declares a write, a structure claim or exclusive access (reads or nothing are allowed). The last check judges the declaration, not the body: a query composed under a parent with more authority is enforced only against that parent. Prose, example and test strings are authored and not analyzed (one test checks that the reference test names exist). Gameplay never reads the catalog.

## Reference compositions

`Engine.Gameplay.Examples` holds two small compositions in one world (`ReferenceGame`). Their policies and numbers are illustrations, not game rules. `SpawnMachine` and `SpawnTorch` create an entity with all its components in one atomic setup: a refused attachment or invalid quantity throws `setup.rejected` and leaves nothing.

**Farm-Punk synthesis** (`FarmSynthesis`):

- Start validates, spends energy and material, marks the machine busy and schedules one completion, atomically. Spent inputs are not refunded.
- `Estimate` uses the same calculation read-only: start feasibility, output and duration. Completion stays conditional on output room, and state can change after an estimate.
- A blocked output at completion is a terminal outcome `OutputBlocked`: the cleanup commits and the product is lost. A completed request therefore means "handled"; read `Synthesizer.Last` for success.
- Cancel cancels the request and clears busy. Detach refuses while busy.
- `Restock` composes two transfers into one commit.

```csharp
var game = new ReferenceGame();
var machine = game.SpawnMachine(energy: 100, material: 30);
var estimate = game.Clock.Execute(game.Synthesis.Estimate, machine);   // CanStart, 5 units, 3 s
game.Clock.Execute(game.Synthesis.Start, machine);
game.Clock.AdvanceBy(estimate.Duration);                               // completes once
```

**Zombie Survival flashlight** (`SurvivalLight`):

- The torch item holds its `Flashlight` and battery. It is equipped by being attached to the character's hand role in the [inventory](inventory.md).
- Illumination applies when the character holds a flashlight with a compatible battery (`light.illumination-applicable`), also while it is off or empty. Whether it gives light now is the separate query `light.illuminating`: applicable, on and charged.
- Equip and unequip move the item at runtime. An item has one location; unequipping switches it off and stows it with the holder if it accepts it, otherwise releases it. A destroyed light leaves the hand free.
- One fixed-step system drains held lights that are on and switches an empty one off.

```csharp
var torch = game.SpawnTorch(charge: 100);
var who = game.SpawnCharacter();
game.Clock.Execute(game.Light.EquipLight, new Equip(who, torch));
game.Clock.Execute(game.Light.Switch, new SwitchLight(who, true));
game.Clock.AdvanceBy(SimulationDuration.FromSeconds(3));               // the torch's battery: 94
```

## Indexed discovery

`catalog.Identities` enumerates without allocating. `DefinitionIndex<TDefinition, TKey>` is a frozen key-to-ID table built from authored selectors, so added definitions take part without changing the discovering policy. `Reservoir` `TryTake` and `TryAccept` apply the checked transfer arithmetic to detached values.

## Performance

Declared hot paths: definition lookup, unobserved composed commands, synthesis start and completion, the light drain. Target: no recurring managed allocation after warm-up and capacity establishment. Setup, catalog construction, description and export allocate freely. Evidence on 2026-12-26 (Windows 11, i7-8650U, SDK 10.0.404, runtime 10.0.15, workstation concurrent GC, shared machine; timing is diagnostic only):

| BenchmarkDotNet short job, 10,000 synthesizers | Mean | Allocated |
|---|---|---|
| Typed definition lookup | 1.7 ns | 0 B/op |
| Composed restock, real admission and commit | 679 ns | 0 B/op |

`capability-temporal`: 10,000 synthesizers and 10,000 held lit torches, 5,000 advancements of 30 ms after 400 warm-up: 500,000 completions, 505,000 starts, 5,000 cancels, 5,000 busy refusals, 150 drain passes. Process-wide allocation over the whole window was 1,352 B in total (1,200 B in an earlier run). Retained managed memory 18,240,584 → 18,241,840 B. Completion queue unchanged at 10,000 pending, 10,000 slots, capacity 16,384. Setup allocated about 31 MB. `AllocationTests` keeps the same workload, with composed restocks and estimates, and fails at one allocated byte per step or more.

## Limitations

- Examples only: items and containment are the separate [inventory](inventory.md) contract; no crafting, equipment framework, power network, rendering or streaming.
- No definition reload or runtime definition mutation.
- A [save](persistence.md) refers to definitions by catalog and definition name, never by id; a game has one catalog of each definition type it saves, and declares values such as a unit mass as facts.
- The one-location and busy rules hold for these commands; trusted low-level writes can break them.
- Applicability, outcomes and guarantees in metadata are authored claims, verified by tests rather than derived.
- Windows only; Linux and NativeAOT were not run.

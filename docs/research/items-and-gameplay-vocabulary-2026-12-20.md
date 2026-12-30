# Items and the AI-first gameplay vocabulary — 2026-12-20

## Status and source

Owner-agreed planning direction for Zombie survival and Farm-Punk. Source: Game Simulation discussion about the pail of nails, item granularity, optional capabilities, and the owner's clarification that this is first and foremost an AI-first engine. Reconciled with research PR #29 at `976f8f42181c6c9b9c57c10b91b5ae0400ece5af`, particularly [physical scene instances](physical-scene-instances-2026-12-19.md) and [activities and semantic commands](activities-and-semantic-commands-2026-12-20.md). Research only: no inventory implementation audit, prototype, test or operative contract change in this discussion.

## Agreed: game-authored granularity

The author chooses which objects and quantities have meaningful individual simulation identity. Do not equate physical count with entity count. A pail of 500 nails can be represented as a collection; a game may allow dividing it into collections of 300 and 200, without 500 nail entities. A hammer can be an individual object; a bundle of planks, flour, water or other resources may be represented in whatever units and granularity the game needs. A single physical item, a collection and a quantity held in another object do not require distinct mandatory engine classifications.

Splitting or transferring a collection must not imply duplicating/destroying a physical container (the pail itself may have independent identity), and merging depends on the game's compatibility rules. Containers, location, presentation and ownership are distinct concerns. World-positioned objects, abstract inventory membership, equipment and specialized bulk storage can coexist as established in the scene research; no mandate for an ECS entity or independent transform per constituent or abstract stock record. Preserve meaningful identities and quantity conservation for operations that promise conservation.

Do not predefine a universal item schema, mandatory quantity/unit/durability/capacity properties, resource taxonomy or inventory policy in the technical core. Whether a particular item is divisible, how its quantity is measured, what can be merged, what it can contain, where it may be stored and what its appearance means are game-authored semantics. They need not be supplied for an item that does not use them.

## Agreed: rich optional gameplay vocabulary in the engine project

The engine is internal and AI-first, not merely a generic ECS/command library. A minimal technical substrate alone would repeatedly force development agents to reinvent common mechanics and reason about inconsistent implementations. Provide discoverable, reusable, opinionated gameplay capabilities as part of the engine project, separately from the technical core, developed alongside actual requirements of our games. This is analogous to the asset bench's reusable semantic authoring vocabulary rather than exposing only elementary modeling operations.

| Level | Role | Examples |
|---|---|---|
| Technical core | Generic runtime and authoring mechanisms | Identity, component/storage access, spatial queries, transactions, commands/queries, persistence, scheduling, activity execution |
| Shared gameplay libraries | Optional complete semantic building blocks | Item quantity, container/storage, carrying/equipment, condition, transfer, reservation policies when reusable |
| Game-specific content and logic | Select/combine capabilities and define domain rules | Nail collection and splitting rules, cupboard stock, tool condition, construction recipes, virtual resource economy, clothing restrictions |

The middle layer is engine-project functionality even when it is not technical core functionality. Avoid forcing every object to implement all item properties or every game to adopt a common inventory representation. The examples identify likely use cases, not a finalized component catalog or mandated module/API layout. Extend the vocabulary according to actual game needs, not hypothetical third-party coverage.

The useful abstraction is a **complete semantic building block**, not just a reusable record/component: provide compatible commands and queries, executable preconditions and invariants, prospective effect descriptions where useful, structured outcomes/inspection, activity graph composition primitives, representative usage examples and independently meaningful integration tests. A cooking agent and a construction agent should be able to discover and reuse a transfer operation with the same semantics rather than recreate it. Item-specific quantities, permissions, reservations and capacity rules must remain authorable; generic command/transaction machinery should support them without imposing a universal resource model. Concrete semantics must be consistent across evaluation and execution; see the activity research. Metadata for reasoning/validation should come from these structured definitions where feasible rather than duplicated prose.

The owner subsequently agreed to [capability-oriented gameplay composition](capability-oriented-gameplay-composition-2026-12-20.md) as the primary gameplay authoring direction. A capability is a first-class discoverable semantic building block, not necessarily a single component/system; it may span state, relationships, operations, constraints and tests. Entity/component storage and ECS processing are implementation candidates, not the organizing architecture. Lightweight registration/metadata is preferred as a direction to investigate; no universal capability interface or required item schema follows.

## Agreed: practical references and established engineering terminology

Follow-up research (2026-12-20): prefer terminology backed by concrete runtime mechanisms and engineering practice, not abstract classifications of familiar gameplay. Human-led game design and AI-led implementation remain distinct; neither Operational Logics nor Gameplay Design Patterns is adopted as a foundational vocabulary or a game-authoring reference. The latter is a design/analysis catalog, not an engineering contract. The Asterism research prototype demonstrates conventional subsystems but does not establish a sufficiently useful general engineering model for our needs. No universal academic item ontology was identified.

Use existing simulation-heavy games as **selective engineering references**, not dependencies or schemas to reproduce:

| Reference | Relevant concrete evidence | Implication for our project |
|---|---|---|
| [Space Station 14](https://github.com/space-wizards/space-station-14) / [Robust Toolbox](https://github.com/space-wizards/RobustToolbox) | C# 2D ECS; technical engine separate from game content. [ECS development guidance](https://github.com/space-wizards/docs/blob/master/src/en/robust-toolbox/ecs.md) describes stack operations owned by systems (use/split, notifications and appearance updates); items, stacks, storage and inventory are gameplay concerns. | Strong reference for examining the core/gameplay boundary, system-owned behavior and composable capabilities across later implementation research. |
| [Cataclysm: Dark Days Ahead](https://github.com/CleverRaven/Cataclysm-DDA) | [Item and pocket authoring](https://docs.cataclysmdda.org/JSON/ITEM.html) and [spawn semantics](https://github.com/CleverRaven/Cataclysm-DDA/blob/master/doc/JSON/ITEM_SPAWN.md) distinguish individual item counts from quantity represented by charges, and describe configured nested containment and restrictions. | Study physical item semantics and authorable containment where useful; do not adopt its large survival-specific property schema. |
| [Vintage Story](https://github.com/anegostudios/vsapi) | [ItemStack API](https://apidocs.vintagestory.at/api/Vintagestory.API.Common.ItemStack.html) separates a shared collectible definition, stack quantity, persistent attributes and temporary attributes; [IItemStack](https://apidocs.vintagestory.at/api/Vintagestory.API.Common.IItemStack.html) supports attribute-aware equality. | Study quantity representation and equivalence when condition, freshness or other relevant state affects merging. |

The following ordinary vocabulary is suitable as a research/authoring reference for optional gameplay capabilities. It is not a mandatory classification of every entity, fixed component catalog, API naming contract or prescribed data model.

| Term | Intended semantics |
|---|---|
| Item definition / item instance | Shared authored description / individually represented object |
| Quantity / stack | Amount represented by an object or record / aggregate representation of equivalent items |
| Fungibility | Interchangeability under game-defined equivalence rules, not necessarily equal item type alone |
| Container / compartment | Containment capability / subdivision of its storage |
| Capacity | Authorable constraints on what may be held |
| Split / merge | Separate a quantity / combine compatible quantities |
| Transfer | Move material or item identity between locations or holders |
| Consumption / transformation | Reduce or remove through use / convert into another object or resource |

For the nail example, an indivisible construction resource, a divisible quantity, or a separately identified pail holding that quantity are all valid authoring choices. A split must not duplicate the pail; choose quantity units, equivalence and identity according to the game's semantics. Expose relevant semantics through structured commands, queries, preconditions, predicted effects, invariants and integration evidence so both development agents and runtime activities can reason about them.

Smart Objects and GOAP/HTN are complementary **practical** references for interaction discovery and planning, not item taxonomies; see the [activity research](activities-and-semantic-commands-2026-12-20.md). No adoption of an external implementation, planner, runtime or library boundary is decided. Source/API documentation and selected code were reviewed, not complete architectures or executed experiments.

## Consequences and open design

- Develop game content using ordinary entities/components, specialized storage where appropriate, and shared gameplay capabilities where they pay off. Game rules may be specialized without duplicating unrelated gameplay primitives. No separate resource authority is selected.
- Decide precise quantity representation, minimum increments, split/merge/transfer semantics, physical vs abstract inventory, equipment, ownership, item state, reservations and storage capacity when representative mechanics need them. No preselection of numeric types, identity granularity, universal inventory or physical geometry requirements.
- Determine discovery/registration, semantic contracts, library module boundaries and reuse strategy alongside entity/storage architecture, commands and typed activity graphs. Whether to rebuild or improve existing systems stays open.
- Validate reusable operations at their semantic boundary and in real game scenarios, not only metadata/catalog presence. Revisit existing item/logistics mechanisms before deciding implementation.

Last assessed: 2026-12-20. Revalidate when concrete item, inventory, resource, activity, ownership or core/library contracts are planned. Authority impact: research only; existing implementation contracts and milestones remain unchanged.

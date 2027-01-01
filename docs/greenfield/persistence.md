# Persistence

Accepted decisions for save and load under `engine/`. Persistence is **not implemented**, and this document does not make a milestone ready or authorize implementation.

## Verification standard (owner decision, 2027-01-01)

A loaded run **does not have to match** the run that was never interrupted. The save does not preserve memory layout: dense store order, relationship link order or free lists.

Save and load must show that:

- **State is identical right after loading**, compared by identity, not by storage position.
- **Continuing is correct:** work in progress finishes, and nothing is lost or duplicated.
- **Each subsystem has a test that continues after a load.** Comparing state alone can miss state that was never saved, such as a list held outside the authoritative stores.

Order with a defined meaning is state and is not layout. An example is the order of scheduled requests under [temporal execution](temporal-execution.md#advancement-and-ordering).

These build on, and do not replace, the other agreed persistence directions in the [architecture discussion record](../research/technical-architecture-discussions.md#agreed-persistence--concrete-technical-design--2026-12-25). Those still need to be promoted here before a milestone depends on them.

### Reasons

- No requirement asks for an exact match. The agreed concurrency direction requires repeatable isolated tests, defined conflict resolution and scheduled ordering, and explicitly not complete deterministic replay. [Simulation](simulation.md) offers no global replay.
- For a player, a run that unfolds differently after a load is still a correct world.
- The save format stays independent of how stores are laid out in memory.

### Rejected

| Alternative | Why not |
|---|---|
| Save memory order, so a loaded run repeats the uninterrupted one | Ties the save format to engine internals to meet a guarantee nothing requires. |
| Require a loaded run to match an uninterrupted run | Needs saved layout or the removal of every order dependence, including in future game code. |

Accepted cost: a forgotten piece of state is harder to detect than with exact comparison.

## Follow-up: order-dependent behaviour

Not part of save and load, and not scheduled. Each is worth changing on gameplay or clarity grounds. Found by reading code at `3d5dd97`; none was reproduced by a test, and the search may not be complete.

| Today | Possible change |
|---|---|
| A decision takes the first 8 known places in link order, and that order also breaks ties between equal plans (`DecisionGather.cs`). Start here. | Take the 8 nearest, ties by ID. |
| "Nearest facility" breaks equal distances by link order (`PerceptionWorld.cs`). | Break ties by ID. |
| "Known sacks" takes the first settlement with an answer (`FarmHomestead.cs`). | Take the latest observation. |
| Reused entity IDs depend on destruction order, and movement breaks ties by ID. | Reuse the lowest free slot. |
| Turning stock into items creates them in link order (`ItemKind.cs`). | Go in item definition order. |
| The example's decision-makers are a list outside the stores, in creation order (`DecisionWorld.cs`). | Read them from the store in ID order. |

The last item also matters to persistence: whatever its order, the list's members are state that a load must restore.

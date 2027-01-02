# Navigation and movement

Operative contract of `Engine.Navigation`, delivered by [M064](../milestones/MILESTONE-064-navigation-and-movement.md) and its amendment A01. The requirements it was built to are in [navigation planning](navigation-planning.md). Geography is planar X/Z in centimetres; model Y is never read as terrain height.

## Layout and commands

| Path | Content |
|---|---|
| `src/Engine.Navigation` | partitioning, mesh derivation, queries, movement, the activity subactivity. References Simulation, Gameplay and NetTopologySuite |
| `src/Engine.Simulation/Terrain` | exchange version 2: navigation domains and their validation |
| `src/Engine.Viewer/NavigationDemo.cs` | the rendered journey, scenes `navigation-overhead` and `navigation-oblique` |
| `tests/Engine.Navigation.Tests` | behaviour, geometry oracle, partition equivalence, demand lifetime, warmed allocation |
| `tests/fixtures/terrain/navigation.json` | the version 2 form of the terrain fixture |

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Navigation.Tests -c Release
dotnet test --project tests/Engine.Navigation.Tests -c Release -- --treenode-filter "/*/*/MovementTests/*"
dotnet test --project tests/Engine.Viewer.Tests -c Release -- --treenode-filter "/*/*/Navigation*/*"
dotnet run -c Release --project src/Engine.Viewer -- capture --scene navigation-oblique --frames 22 --out ../artifacts/greenfield/m064/capture-oblique
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- navigation --island --sensitivity --out ../artifacts/greenfield/m064/characterization.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Navigation*' --job short --artifacts ../artifacts/greenfield/m064/bdn
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- navigation-foundation [--filter Near/crates] [--retain 67108864] [--types] --out ../artifacts/greenfield/m069-f1/measurement.json
```

`ENGINE_GPU_BACKEND` (`direct3d12` or `vulkan`) selects the backend of the rendering tests; the viewer takes `--backend`.

## Exchange version 2

[Terrain content](terrain-content.md) version 1 plus a required `navigationDomains` array; the format is defined in [navigation planning](navigation-planning.md#exchange-v2-extension-shared-with-m063). `TerrainContent.Load` accepts both. Version 1 content keeps every fact it had and supplies no domain: queries over it answer `NoDomain`. Invalid geometry (self crossing or touching rings, zero length or repeated closing edges, holes outside, touching or nested, unknown context, duplicate id) refuses the whole manifest with `terrain.invalid`. Validation is exact integer arithmetic and needs no geometry library.

## Composition

```csharp
var navigation = NavigationService.Compose(world, content, bodies, profiles, new NavigationOptions()); // PartitionComplexity 32, RetainedDetailBytes 0
var movement = MovementService.Compose(navigation, coordinator, interval, policies, activityGroups);
var walkTo = group.Add(movement.ForActivity(group).Define("walk-to", pollInterval)); // before Runtime.Seal

// Physical interaction belongs to the actor, not to whoever moves it. In setup or an admitted operation that
// writes movement.Interactions:
context.Write(navigation.Members).Add(actor, navigation.Actor(ground));
context.Write(movement.Interactions).Add(actor, movement.Interaction(radius: 30, passiveRole: "solid"));
```

- `NavigationProfile`: domain ids, circular `Radius`, obstruction role and categories, material cost factors, permitted connection ids and their cost. Profiles with equal domains, radius, role and categories share geometry.
- `navigation.Members` is the component that makes a body count: `Structural(contexts...)` obstructs, in every named context; `Actor(context)` is a mover. A body without it is ignored, whatever its Y.
- `MovementPolicy`: profile, speed in cm/s, material speed factors, the `Locomotion` strategy a request starts with (`direct`) and an optional `BlockedTolerance`. It says how an actor travels, nothing about what it bumps into.
- `ActorInteraction` (component `movement.Interactions`): body circle `Radius`, `Collides` categories, `PassiveRole`. See [interaction](#physical-interaction).

## Geometry

Geometry is derived in two layers, lazily, per shared profile geometry and context.

**Partition.** A rectangle over the context's domains is halved on its longer side, at a whole centimetre, while what it has to hold weighs more than `NavigationOptions.PartitionComplexity` (default 32; a boundary edge counts 1, a restriction, material rectangle or structure 4) and at least one half sheds some of it. A side shorter than twice the halo is not cut. Open ground of any size stays one leaf; obstacles are closed in on. The threshold only tunes construction: nothing is refused for exceeding it and no passage has a minimum width because of it. A change splits or joins only where the weight changes, so the shape follows present content, not history.

**Summary** (the strategic layer). Each leaf holds the free space of its rectangle: the domain union around it, minus restrictions and structural masks (exact occupied cells, baked yaw), shrunk by the clearance, clipped to the leaf. Every connected polygon (holes kept) is a component, with the positive-length intervals it covers on each side of the rectangle. Components of neighbouring leaves are connected where those intervals overlap with positive length, however unequal the leaves; point contact never connects. The leaf also keeps the unshrunk boundaries near it, against which poses and straight segments are checked. A leaf that cannot be verified or built is unknown, never empty.

**Detail mesh.** The components, split at material boundaries and triangulated in leaf local coordinates on a 0.001 cm grid. It is derived only where a segment between two points of a component cannot be walked straight, or crosses material of another cost.

**Tolerances.** For a profile radius `r` the free space keeps `(r + 1) / cos(pi/16)` from every obstruction: 1 cm covers rounding poses to whole centimetres, the factor covers offset arcs drawn as chords. Arcs take four chords a quadrant; a single chord can span a turn of up to one and a half such steps, so a leaf whose offset then fails its clearance verification is offset again with arcs three times finer before it is declared unknown. A passage must therefore be wider than about `2.04 r + 2.04` cm (63.2 cm for `r` = 30) to appear in routes, although a circle of radius `r` would fit from `2r`. Poses and movement are validated exactly against the unshrunk boundaries with radius `r` (slack 1e-6 cm), and endpoints within the mesh margin are accepted.

## Queries

`navigation.Find(context, profile, start, goal, query)` answers `Success`, `NoDomain`, `InvalidStart`, `InvalidGoal`, `Unreachable` or `Unavailable`; nothing is snapped. It takes no entity. The caller owns `NavigationQuery`, which holds waypoints, connection steps, the leaves the route crosses (`IsCurrent`) and all scratch (`Capacity`, `TrimExcess`, `ReleaseDerived`).

Repeated or related searches keep their detail meshes under a `NavigationDemand`, passed to `Find` or `Refine`:

```csharp
using var demand = navigation.CreateDemand();
// each round of the caller's own work
navigation.Find(context, profile, start, goal, query, demand);
demand.Advance();   // gives up meshes the round just ended did not use
```

`Find` is two steps that are also offered apart, for long journeys:

| Call | Does |
|---|---|
| `Plan(context, profile, start, goal, query, corridor)` | the strategic search: which leaf components are crossed, and where. Answers every status; needs no mesh |
| `Refine(context, profile, corridor, leg, query)` | the waypoints of one leg. `false` when the corridor is stale or the leg's mesh cannot be derived: plan again |
| `Prepare(context, profile, terrain, area)` | optional: builds the partition and summaries of an area ahead of use |

A component's exits (which neighbouring components it opens onto, and along what stretch) are derived when a search first expands it and kept until it, or any leaf they were read from, is replaced. An entry into a component is not expanded when an earlier expanded entry reaches it at no greater cost than it was reached itself: any point beyond is then as cheap from the earlier one. This does not apply in leaves holding materials of differing cost.

Permitted connections are indexed per context by their authored entry. Expanding a leaf looks up the entries in its rectangle; both ends of a connection are resolved only when its entry becomes the cheapest thing left to try, and the resolved leaf and component are reused until the leaf is replaced. A connection the search never nears derives nothing, and an underivable end elsewhere does not turn an answer into `Unavailable`.

The strategic search is A* over crossing points of the shared intervals (toward the goal, the middle, and near the ends of stretches over 2 m), with costs estimated along straight lines weighted by material, a distance bound only while no connection is permitted, and connections as directed edges. Crossing points are then pulled taut through the chosen intervals, except across legs with differing material cost. Both legs beside a crossing use the same point. Routes are good, not provably shortest.

`Unreachable` needs every component reachable from the start to have been examined and none to be unknown; otherwise the answer is `Unavailable`. A mesh that cannot be derived excludes its leaf and another corridor is tried; with none, `Unavailable`. When a profile permits no connections, a search that exhausts a connected part labels it, and later questions across it are answered at once until something changes. There is no search budget.

## Destinations (M069-F2)

A request carries a `NavDestination`, a small unmanaged value: an exact point, a disc, a rectangle, or a composed area (`NavigationOptions.Areas`: polygons of up to 64 corners and discs, any one of which is acceptable). A `NavPoint` converts implicitly and keeps point semantics. Coordinates are whole centimetres within ±1e9 and boundaries are included. `RelativeTo(entity)` places the same geometry in a body's frame, turning with its yaw as its footprint does; with no context named it follows the body's one context.

```csharp
var inputs = new DestinationArea("mill.inputs", AreaPart.Rectangle(-200, -50, -120, 50), AreaPart.Disc(0, 180, 40));
// NavigationOptions { Areas = [inputs] }, then per request:
var goal = NavDestination.Region(default, navigation.Area("mill.inputs")).RelativeTo(mill);
movement.Destination.Invoke(context, new(receipt, goal));
```

- `NavigationService.Resolve` gives the `ResolvedDestination` whose `Contains`, `Distance` and `Closest` navigation, arrival and game feasibility share. Arrival is the actor's committed reference position lying in it: not its body, no capacity, no permission to act. Games define which areas suit which action.
- An exact point must be free ground (`InvalidGoal`). A region is met component by component: the search offers a whole centimetre witness wherever an expanded area meets it. `InvalidGoal` means no acceptable ground anywhere; `Unreachable` means there is some and it is not connected; `Unavailable` also covers acceptable ground for which no whole position could be shown (slivers narrower than the rounding). Occupancy never enters either answer.
- A lost or foreign target ends the request `Unreachable`/`InvalidTarget`; requesting a dead one is `movement.invalid`. A moving target keeps the route while the chosen position stays acceptable, else it is planned to again. Arrival is always tested against the geometry as it is now.
- A region is arrived at where the accepted path first takes the actor into it. When the chosen position is taken by standing actors it would be kept apart from, another in the same area is chosen under the same receipt; failing that another approach is looked for at most once a second. With all of it taken the actor keeps its preferred position and waits.
- `NavigationQuery.Filter` (an `ITerminalFilter`) is a soft preference over positions for any search; `SelectTerminal` reapplies one inside the area a corridor ends in.

A corridor leg keeps its whole admissible `Portal`; the crossing point is only preferred. `Locate` returns the leg an off-route position belongs to, never past a connection, or -1. Areas, portals and corridors are derived and never authored.

`Movement.Feasibility` answers what completing a pending transition would do now (`Feasible`, `Occupied`, `Invalid`, `NotAtEntry`, `NotPending`) with the checks completion uses. It reserves nothing; completion revalidates.

## Committed updates

A commit participant over the body and membership stores compares old and new structural state (entity, pose, definition, state, contexts, classification) and drops exactly the summaries, and their meshes, of the leaves whose halo the old or new footprint reaches; rollback and net no change drop nothing, and actor movement never does. Publication only marks and drops: it constructs no geometry. Consequences for authors:

- an operation that writes either store must also claim the other (`navigation.ReadAccess` or a whole store claim), otherwise it is refused with `access.undeclared` before mutating;
- queries are committed only: inside an atomic scope with staged structural changes they throw `navigation.staged`;
- immediate writes to these stores are journaled, and bulk `Update` does not take the deferred path.

The first rule is also what makes invalidation safe under parallel execution. The participant keeps one buffer from collecting to publishing; every writer of either store claims that store whole and reads the other whole, so any two such operations conflict (`AccessSet.ConflictsWith`), writers of disjoint entities included, and admission is held from before the body until publication ends (`Frame.Claimed`, `Frame.Commit`, `AdmissionGate`). `AdmissionTests` holds both halves.

Dropped leaves are built, split or joined by the next search that reaches them.

## Lifetime and route validity

| Data | Lives |
|---|---|
| partition, summaries and component exits | with the domain: kept until a structural change reaches them. They grow with the complexity of what was explored, not with its area (`Statistics.StrategicBytes`) |
| resolved connection ends | at most one small value per authored endpoint |
| detail meshes | while demanded: during a query, while a mover holds the leg it is walking, and while a `NavigationDemand` holds it. All holders of a leaf share its mesh |
| query and corridor scratch | with its owner; `TrimExcess` gives it back |
| mover route data | with the movement request |

A mover releases its mesh when it moves on to another leg, and when its request is replaced, cancelled or ends, its actor is destroyed, or its activity is suspended. Unheld meshes are dropped at the end of the operation or movement batch. By default nothing unheld is kept. A host may set `NavigationOptions.RetainedDetailBytes` to keep the most recently used unheld meshes up to that many bytes; it never evicts a held mesh and changes no answer. `Trim()` drops every unheld mesh and forgets failed derivations, which are then tried again.

A `NavigationDemand` keeps the meshes its own searches needed. The caller owns it and decides what a round is: `Advance` releases what was not used since the previous `Advance`; `Reset` releases all and leaves it usable; `Dispose` releases all. Nothing else releases it and no finalizer does, so a scope that is never advanced grows with the ground its searches cover, and one that is dropped undisposed keeps its meshes for the life of the navigation. A committed change drops the meshes it reaches from every holder. `Count`, `Bytes` and `Capacity` report it; `TrimExcess` gives back its own storage. The first search over new ground still derives and allocates.

A route depends on its leaves, each identified by rectangle and generation, not on any mesh. `IsCurrent` is false once one of them was changed, split or joined, so any number of changes elsewhere never stales a route and no history can overflow. A commit that leaves a split no longer worth keeping joins it then, so such a route is stale at once; splitting and building wait for the next search.

## Movement

One owner per actor. A `MovementReceipt` names a control generation (`Token`) and one request made through it (`Request`); neither is reused for the actor.

| Operation | Needs |
|---|---|
| `Direction` (normalized, zero stops), `Destination` | the current control. Each starts a new request |
| `Inspect`, `Cancel`, `CompleteTransition`, `RefuseTransition` | the current request |
| `Release` | the current control; a stale one releases nothing and succeeds |

Read the receipt of a new request with `Current(actor)`. An older one inspects as `Superseded` and its commands are refused as `movement.stale`; it never shows a later outcome. Cancelling a request that already ended keeps its outcome. `MovementStatus` is `Idle`, `Active`, `Blocked`, `AwaitingTransition`, `Arrived`, `Unreachable`, `Cancelled`, `Failed`, `Released` or `Superseded`, with a `Terminal` flag.

The coordinator runs one batch per interval: proposals from committed state, [resolved](#resolution) together and published atomically. `CompleteTransition` and `Step` can also be invoked inside a game's own atomic operation; if that is refused, pose, context and route progress roll back, and the derived route is reused or derived again. When such an operation commits after a `Step`, the next batch derives the moved actors' routes again. Elapsed semantic time is measured since the later of the last processed step and the activity's last lifecycle change; blocked and suspended time is spent, never caught up. Speed follows materials in stretches of at most 25 cm. The sub centimetre remainder is kept (at most 0.5 cm per axis) and dropped on blocking, arrival and transition.

A route belongs to its request and to where movement last left the actor, not to progress along it. A step refused for any reason, the first included, keeps the route and advances nothing. It is derived again when the request is replaced, a structural change reaches a leaf it crosses, or the actor is found somewhere movement did not put it.

The path tested is the path from the committed pose through the waypoints reached this step to the whole centimetre pose that would be published. A point within a centimetre of either end of it is left out when the straight way past is clear and, without it, the actor is still within 2 cm of it at the instant it would have been there: the rounded pose may already be past a fractional corner, and walking back to it is an artefact. A point passed at a very different time, such as where slow ground begins a centimetre before the end, stays, so the path compared against others keeps its timing. The sub centimetre remainder is independent of the path and is not travel credit.

### Physical interaction

| Pair | Kept apart when |
|---|---|
| both have an `ActorInteraction` | either one's `Collides` matches the other's categories; their circles must not overlap |
| one has none (a passive body) | the other's `Collides` matches the passive body's categories; the circle must keep off the map of the other's `PassiveRole` |
| neither has one | never |

Categories are those of the body's current physical state; all bits, the default of `Interaction`, matches every body, also one without categories. Zero names nobody, but others may still name the actor. This holds whether an actor moves, rests, is idle, was released or was never acquired. Only an explicit write of the component changes it; acquiring, redirecting and releasing movement do not. Actors in different contexts never meet. Walls and structural clearance use the navigation profile's radius, which is independent of the body radius.

Only an actor with an interaction can be acquired (`movement.no-interaction`); a mover whose interaction is removed reports `Blocked`/`InvalidStart`. There is no implicit default: a game that wants no actor collision writes `collides: 0`. An operation that writes the component declares it like any store.

**Migration** from `MovementPolicy.CollisionCategories` and `CollisionRole` (removed): give every moved actor an interaction with the profile's radius, the old categories and the old role. Actors never acquired now need one too if they are to be circles; without one they stay maps, and are now protected only from those that name them. A mover with `collides: 0` used to pass through resting actors and still does, unless the resting one names it.

### Resolution

One batch resolves all paths over the same semantic time, ending at the batch. A path is piecewise linear in time (corners and speed changes); an actor that is not moving stands for all of it, and one whose request began within the interval stands until then. A moving actor is tested against everything standing, then moving actors against each other at equal instants, so followers move with leaders and paths that cross at different times both pass. A conflicting path is refused whole and its actor stands; everything that could touch it is tested again, so refusals propagate along a queue. Of a conflicting pair the one closing on where the other started is refused, else the later in entity order. There is no sliding, partial advance, avoidance, fairness or deadlock resolution: safe stopping is a valid outcome, including permanently; only an authored [`BlockedTolerance`](#progress-and-obstruction) then ends the request. Local avoidance is a separate, optional [locomotion strategy](#local-locomotion-m069-f3) that only chooses what is proposed. Contact behaviour depends on the step interval. Nothing teleports an actor that a new structure closed over: it reports `InvalidStart`.

**Initial overlap.** Actors that already overlap, and are kept apart, may only move so that the overlap does not grow: in each stretch of a step their distance must not fall below what it was at the start of that stretch. Nobody is pushed or moved unasked. Inside a mask's occupied cells that distance is zero, so there the depth below the mask's surface (to the nearest unoccupied ground) must not exceed the depth at the start of the stretch. Depth is sampled every centimetre along the path and at its end; an excursion of up to half a centimetre between samples is possible, and cannot accumulate across steps.

**Transitions.** Movement stops at a connection's entry in `AwaitingTransition`. The game calls `CompleteTransition` (with the elevation to present, if it changes) or `RefuseTransition` (retry or fail). The pending state records which end was entered (`Mover.Connection`, `Mover.EntryAtTo`) and completion leads only to the other one. It rechecks receipt, transition generation, running owner, that the actor still stands at that entry's X, Z and context (elevation is the game's and is not compared), exit permission, clearance and occupancy, then commits pose and context together. An actor moved elsewhere meanwhile, the other end included, is refused `movement.not-at-entry` without any change; it can complete once back at its entry. A retry keeps the entry under a new transition number. Cancelling or replacing the request ends the pending transition. Direction movement ignores connections.

**Activities.** `ForActivity(group).Define` is Acquire, Go, wait until the request is terminal (polled by the waiting actor alone), require arrival (`movement.not-arrived` otherwise), Release. It waits for the request its own `Go` made: redirecting the actor through the same control, even before the activity has looked, fails it.

A run holds movement once. A second `Acquire` while it does is refused with `movement.held` and changes nothing, so movement scopes of one run cannot nest or overlap; forked branches that both move fail the activity, and cleanup releases what was acquired. Scopes one after another are fine. For the same reason the public `Release` refuses (`movement.held`) control that a live run holds. Movement is owned by the actor's run: ending, suspended or stale runs do not move at once. `ActivityRoot.Changed` and `ActivityGroup.RootClaim`/`TryReadRoot` were added for this; an actor's run counter refuses to wrap.

**Saves (M073).** A [save](persistence.md) keeps the movers and their requests, not their routes: `Route`, `Leg`, `Waypoint`, the progress basis and the local maneuver apart from `DeferredSince` and `Data` are reset on load, and routes are found again. Changed geometry does not reject a save and positions are not moved. Policies, strategies, groups, areas, contexts and connections are saved by name. A released mover names no activity group.

## Local locomotion (M069-F3)

A locomotion strategy decides how an actor gets along its guidance. It proposes; material speed, structural clearance, connections and [resolution](#resolution) decide what happens, exactly as for direct movement. Nothing it decides can overlap a pair that is kept apart.

```csharp
var movement = MovementService.Compose(navigation, coordinator, interval, policies, new MovementOptions
{
    Locomotions =
    [
        new SamplingLocomotion(),                                      // "sampling"
        new BoundaryLocomotion(),                                      // "boundary"
        new SearchingLocomotion("escalating", Locomotion.Direct),      // cheap, then a bounded search
        new GapKeeping("queueing", new SamplingLocomotion("inner")),   // speed control added to any of them
    ],
}, activityGroups);
new MovementPolicy { Name = "hurried", Profile = "walker", Speed = 200, Locomotion = "escalating" };
context.Atomic(..., movement.Switch.Invoke(scope, new MoveLocomotion(receipt, movement.LocomotionIndex("boundary"))));
```

| Strategy | Behaviour | Observes |
|---|---|---|
| `Locomotion.Direct` (default) | walks the guidance; looks at nobody | nothing, no cost |
| `GapKeeping(inner)` | slows the inner strategy to keep the free distance ahead | 3 m |
| `SamplingLocomotion` | scores eleven headings by progress, free length, continuity and time to contact with observed velocities; keeps the choice until the next reconsideration or a refused step | 4 m |
| `BoundaryLocomotion` | keeps one side round what blocks, leaves when the way on is free and nearer, tries the other side once, then waits and retries | 3 m |
| `SearchingLocomotion(cheap)` | runs `cheap`; without meaningful progress for `Patience` searches a local grid and walks the path while it stays free | 4 m |

Radii, horizons, patience and reconsideration intervals are properties of the instances; the values above are defaults, not tuned universal constants.

**Authoring.** Derive from `Locomotion` and override `Steer(ref LocomotionContext)`. It returns `Follow(share)`, `To(x, z, share)` or `Wait`. The context gives the committed pose, radius, guidance target, ground speed, semantic time, the last accepted velocity, `Progress`, the nearest observed actors (at most `MovementOptions.Neighbours`), `Clear`, `Free`, `Search`, and `Memory`. `Mechanisms.GapSpeed` and `ContinuePath` are reusable pieces; strategies compose by wrapping or calling each other. An instance is shared by all actors and must hold no per actor state: that is `Maneuver` (`Data` is free for the author), which is committed with the step. Non-finite steering is treated as `Wait`.

**What is observed** is the state committed before the batch, the same for every actor, so entity order does not give one a look at another's decision. Passive bodies appear as the circle holding their footprint. `Hard` marks pairs resolution keeps apart; a strategy's own `Avoid` categories add soft avoidance, independent of collision: a sampling walker with `collides: 0` still goes round a body but can pass through it when there is no other way.

**Guidance target.** For a routed request it is the next waypoint nobody observed stands on; connection entries and the terminal are never looked past. A held direction is steered the same way, without a route.

**Lifecycle.** `Maneuver` is authoritative state on the request and rolls back with the step or the enclosing operation. A new request, a strategy switch or a new corridor resets it; suspension keeps it. A switch keeps the receipt, destination, owner and corridor. Scratch (observations, search grid) is derived and released by `Trim`.

**Local search** is a bounded multi-goal A* on a grid of the actor's radius (at least 20 cm) within `SearchCells` cells, against structure and the observed bodies where they are now. Its goals are up to 24 places from which the retained way goes on: guidance vertices up to the next connection entry, places along the guidance past what blocks it, other points of the next portals and, for a region destination, other arrival positions, each with a probe that the way onward is free. Every edge and every retained segment, between whole centimetres, is checked against structure and against observed bodies along its length, not only at its ends.

| Outcome | Meaning |
|---|---|
| `Complete` | the kept path reaches one of the goals; movement relocates the route from there and goes on under the same request, route and receipt |
| `Partial` | the kept path ends at least one cell nearer than it began: a goal outside the window (only its proxy at the window's edge was approached) or a way with more corners than are kept (four) |
| `Deferred` | the step's allowance could not serve it; it is first in a later step |
| `Exhausted` | the search's work ran out without a usable path |
| `NoLocalSolution` | the window held no usable path |

None says anything about global reachability. A walked path is dropped when a body or structure comes to stand on its next stretch, and the next search starts from where the actor is.

**Work.** Search-specific work is bounded by `SearchWork` (4 000) per search and `SearchAllowance` (16 000) per step. One unit is paid, before the work, for each guidance vertex, sample along the guidance, portal crossing or arrival candidate considered (kept or not), and for each goal or cell prepared, body inspected, clearance asked (also during reconstruction and simplification), queue entry taken (including stale entries), node expanded and path node retraced. A guidance segment is sampled only where it lies in the search window, so its length beyond the window costs nothing. A search reserves enough to retrace its path. Only running actors wait for grants; unused grants return within the step. The shared neighbour observation is separate from the search allowance and retains at most `Neighbours` actors; the limit is not a bound on all spatial candidates inspected. Dense crowds defer searches and may return `Exhausted`; the allowance does not promise a path. `LocomotionStatistics` reports decisions, reconsiderations, searches, deferrals, work by kind (`Candidates` for the candidates considered) and largest charged work of one step.

### Progress and obstruction

`Mover.Progress` (and `movement.Report`) is committed per request: accepted distance, active and waiting semantic time (suspension excluded), the guidance length left, the best of it on the current corridor, the last instant of meaningful progress (nearer by a body radius; suspended time, also an ongoing suspension and one before the first step, is taken out of this and of `BlockedTolerance`, so `Stalled` and `Watched` count active time only) and the cumulative excursion (distance walked that did not reduce the estimate). A new corridor rebases the estimate; maneuvers and strategy switches reset nothing. `Stalled(now, patience)` is the usual authored trigger. The estimate covers the loaded waypoints and then straight legs; it is not a promise.

A refused or waiting actor is `Blocked`/`Obstructed` or `Active`/`Waiting` and stays so. `MovementPolicy.BlockedTolerance`, semantic time without progress, is the only built-in way for obstruction to end a request. It replaces `BlockedRetries`, which counted steps: a former value `n` corresponds to `(n + 1) * interval`; a very large value corresponds to no tolerance. An activity can respond first: `MoveJob.Patience` with the `movement.Watched` condition wakes it when progress has stalled, keeping run and receipt, so it can switch strategy, redirect or cancel. The stock `ForActivity(...).Define` activity fails `movement.not-arrived` once its patience passes.

## Journey estimates

A `TerrainContextId` belongs to the content that issued it. A destination, start or estimate naming another content's context is refused (`IsValid` false, `RouteStatus.InvalidGoal` or `InvalidStart`, `movement.invalid`, an unknown `Journey`), also when its ordinal exists here.

`EstimateCoarse` (straight line at the profile speed) and `EstimateRoute` (route segments, material speeds and caller-supplied connection durations) return a `Journey` naming its basis. `EstimateRoute` integrates material speed in the same 25 cm pieces as movement. Connections without a duration give `Partial`: `Duration` is the known part, `UnknownConnections` counts the rest and `IsKnown` is false; strategic cost is not time. No estimate models local delay, avoidance or traffic, and none bounds the real journey. A future coarse simulation needs only the intention, strategic progress and semantic time; local waypoints, meshes and velocities are reconstructible. Simplification keeps both ends of every crossing, so a route lists each entry and exit in order and each crossing is timed once. A crossing the content does not define, or a route that ends on a connection entry, is unknown. Call them while gathering, not from a search. Execution still plans and validates actual movement.

## Measurements

Windows 11, 8 logical processors, .NET 10.0.15, Release, shared machine. Times are diagnostic. "Uniform" is the 32 m region implementation at `6defcdb`; "A01" is `acfb789`; both measured with the same workloads.

| Workload | Uniform | A01 | Now |
|---|---|---|---|
| open 29 x 21 km, 2 km route | 227 regions, 6.4 MB | 1 leaf, no mesh, 72 kB | the same |
| walled-in goal in 2 x 2 km (`Unreachable`): expansions | 109,519 (120 MB) | 1,177 (8.0 MB) | 549 (8.1 MB) |
| 2 x 2 km, a crate every 40 m: expansions, cold allocation | 62,332, 182 MB | 138, 94 MB | 71, 94 MB |
| 400 m wall, 3 m gate, open: expansions / exits weighed / neighbour discoveries | | 2,958 / 12,396 / 56,314 over the scenario | 1,272 / 5,061 / 287 lists built |
| same, closed (`Unreachable`): expansions / exits weighed | | 3,953 / 16,483 | 1,750 / 6,926 |
| same, repeated open query | 40 B | 129 kB | 129 kB |
| same, strategic bytes | | 231 kB | 339 kB |
| 200 x 200 m, a crate every 4 m: walker expansions | | 539 | 324 |
| same, cart expansions | | 1,755 | 925 |
| 100 x 100 m, a crate every 4 m: expansions, cold allocation | 24,308, 337 MB | 218, 69 MB | 132, 68 MB |
| directed shortcut to a roof: expansions | | 402 | 198 |

Route costs equal A01's in every scenario but the 40 m crate field (280,248 to 280,275). Exit discovery counts for A01 were taken by instrumenting it: 15,836 (100 m dense), 25,694 (clearance classes), 4,517 (walled-in). Now each list is built once: at most one per component.

Connections, a 200 m square with one link up and others the route never nears:

| Other links | A01: leaves built, cold allocation | Now: leaves built, ends resolved, cold allocation |
|---|---|---|
| 0 | 38, 22.6 MB | 38, 2, 22.6 MB |
| 100 | 40, 22.8 MB | 38, 2, 22.6 MB |
| 1000 | 40, 22.9 MB | 38, 2, 22.6 MB |

Sustained demand, a 600 x 600 m area with a crate every 8 m, four successive sets of 12 routes of about 100 m, each set run for ten rounds:

| | First round | 96 warmed searches | Meshes held |
|---|---|---|---|
| each set | 57 to 69 MB allocated, 16 to 24 meshes | 40 B in total, no mesh derived | 16 to 24, 0.3 to 0.4 MB; storage capacity stops at 89 entries |

BenchmarkDotNet (short job, MemoryDiagnoser), a repeated route with a crate every 8 m:

| Length | Uniform | No demand | Demand scope | 4 MiB retained |
|---|---|---|---|---|
| 10 m | 19 us, 0 B | 2.3 ms, 300 kB | 22 us, 0 B | 21 us, 0 B |
| 120 m | 1.1 ms, 0 B | 33 ms, 3.2 MB | 0.26 ms, 0 B | 0.29 ms, 0 B |

Warmed reachability (`Plan`), routes whose legs go straight, routes under held demand and movement batches allocate nothing on the caller thread.

Repeated queries with no demand allocate as under A01. Single process samples of them vary (the cart route: 6.7 or 14.5 MB for the same 76 meshes, in both versions).

Partition threshold, 100 x 100 m dense case (cold allocation, repeat allocation, route cost): 16: 55 MB, 3.5 MB, 14,134; 32: 68 MB, 4.9 to 6.5 MB, 14,045; 64: 71 MB, 11.7 MB, 15,530; 128: 114 MB, 34 MB, 15,478; 256: 142 MB, 52 MB, 15,778.

Movement, 600 warmed batches, process wide:

| Movers | Intent | Per batch | Allocated in all 600 batches | Retained growth |
|---|---|---|---|---|
| 100 | direction | 0.8 ms | 0 B | 0 |
| 1000 | direction | 2.0 ms | 1,704 B | 0 |
| 100 | destination | 0.19 ms | 1,680 B | 0 |
| 1000 | destination | 1.7 ms | 1,680 B | 0 |
| 100 | destination, among crates every 8 m | 0.33 ms (A01: 0.31; uniform: 0.12) | 1,680 B | 0 |

Changing demand with no scope, routes of about 100 m, all succeeding:

| Workload | Per query | Kept strategic | Peak mesh | Managed heap after full collection |
|---|---|---|---|---|
| 8 x 8 km without structures, 7,500 routes | 0.03 ms (uniform 0.28) | 568 B | 0 | 0.46 MB flat (uniform 22 MB) |
| 600 x 600 m, a crate every 8 m, 2,187 routes in three passes | 8 ms (A01 17, uniform 2.7) | 1.7 MB (A01 1.5), complete after the first pass | 239 kB | 5.9 MB flat (uniform 12 MB) |

### Physical resolution and route lifetime (M069-F1)

`navigation-foundation`, Windows 11, 8 logical processors, .NET 10.0.15, Release, shared machine; 200 warmup ticks, then three cycles of 100; before is `8e80dfb`. 100, 500 and 1000 movers, 4 m and 1.3 m apart, in a 200 m square, open or with a crate every 8 m. Bytes are process wide, per cycle.

| Workload | Before | After |
|---|---|---|
| fixed destinations or blocked crowds | 0 B, rarely up to 3 kB | the same, one buffer growth of 49 kB |
| 5% retargeted each tick, open ground | at most 6 kB | at most 6 kB; requests 0 B |
| 5% retargeted each tick, crates, nothing retained | 0.35 to 78 MB | 6 kB to 55 MB |
| the same, `RetainedDetailBytes` 64 MiB | not measured | 3 kB to 2 MB; 0 or 1 mesh derived; under 2 MB retained |
| 100 / 500 actors held in place, route round a crate | 148 / 996 MB, 16 / 85 ms a tick | 0 B, 0.24 / 1.4 ms |

Attribution, by instrumenting the old step: nearly all of those bytes were inside `RefineHeld` (mesh derivation), under 0.1% in `Plan`, none in publication or reclamation. The last row was a defect: a route refused its first step was planned and derived again every tick. Retargeting among structures derives meshes because nothing holds them once their movers leave; a host that wants that bounded sets `RetainedDetailBytes`. What then remains is first derivation of newly reached ground and occasional buffer growth. Routes and ticks differ between before and after, so retargeting rows are comparable in magnitude only.

Time: open ground batches with everyone moving cost 0 to 15% more; 1000 movers all blocked head on cost 1.5 to 1.9 ms a tick against 0.9 to 1.2, because both sides are now compared through time. BenchmarkDotNet short job, direction movement: 100 movers 129 to 140 us, 1000 movers 1.32 to 1.45 ms, both 0 B.

## Limitations

- All derivation is synchronous, on the thread of the first search that needs it. `Prepare` moves summary construction, not meshes or exit lists. There is no background build and no incremental search.
- Meshes are kept only for movement, a `NavigationDemand` or an opted-in `RetainedDetailBytes`. A repeated full route over obstructed ground without any of these derives them again (0.3 to 25 ms each) and allocates.
- A strategic expansion considers every exit of its component. Dominated entries are not expanded, but entries none of which explains another all are, so a large open leaf bordering many small ones still costs up to the product of its exits and its independent entries, at worst their square. In the gate case about five exits are weighed per exit that exists. Weighted leaves get no pruning.
- Proving a goal unreachable for the first time examines every component reachable from the start. Profiles with connections do not remember the answer.
- With a connection permitted the search has no distance bound.
- Summaries and exit lists are kept for what was ever explored until it changes; there is no bound on them other than the content's complexity. Exit lists add about 100 to 150 kB per thousand exits.
- Corridor costs are straight line estimates, and routes are not pulled taut across differing material costs: a route can be longer than the best one, and has more waypoints than before.
- Routes and reachability are conservative by the margin above.
- Local avoidance is heuristic and per actor: no reciprocal or group behaviour, no deadlock resolution, no sliding, flow fields or streaming.
- A very large body radius widens every actor's broad phase.
- Elevation is ignored: a structure obstructs its contexts at any height.
- Verified on Windows with Direct3D 12. Vulkan, Linux and NativeAOT are not verified.

## Third party

[NetTopologySuite](https://github.com/NetTopologySuite/NetTopologySuite) 2.6.0, BSD-3-Clause, Copyright (c) 2006-2025 NetTopologySuite Team, Diego Guidi, John Diss, Felix Obermaier, Todd Jackson, Joe Amenta. Pinned in `engine/Directory.Packages.props`, referenced only by `Engine.Navigation`. A distribution must reproduce its license; the engine is not distributed by this delivery.

Inventory pickup/drop composes game-authored placement with body and navigation membership claims in one atomic scope. Containment alone does not imply navigation membership; see [inventory](inventory.md).

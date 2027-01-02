# Temporal execution

Operative contract for semantic time, periodic systems and scheduled requests in `engine/`, delivered by [M058](../milestones/MILESTONE-058-semantic-time-and-temporal-execution.md). It extends the [simulation core](simulation.md), whose access, atomicity, observation and admission rules apply unchanged. Code: `Coordinator.cs` and `Requests.cs` in `src/Engine.Simulation`.

## Time and authority

`SimulationInstant(long Ticks)` and `SimulationDuration(long Microseconds)` have checked arithmetic. Durations are built with `FromMicroseconds`, `FromMilliseconds` or `FromSeconds`. In a coordinated world a tick is one microsecond since the world origin; there is no calendar.

A world is **standalone** (callers supply `ExecutionStamp`s and own their meaning, as before) or **coordinated**. `world.Coordinate()` returns the `SimulationCoordinator` and is decided once, before gameplay: it fails with `time.started` after `Execute` or `Run`, and after a `Setup` that committed changes at an instant other than zero, because the coordinator's clock starts at zero and that history stays as stamped. Unstamped setup, setup stamped at zero, and rejected or ineffective setup leave the choice open. Standalone worlds keep arbitrary stamps. Afterwards `world.Execute`, `world.Setup` and `world.Run` fail with `time.coordinated`, with or without a stamp.

The coordinator is the only clock. `Setup`, `Execute`, `Run`, `Schedule`, `Cancel`, `Reschedule`, `TryGet` and `Storage` on it act at `Now`. Its host calls are serialized: a host request made while another thread advances waits until that call returns. They are refused from inside operations, invariants and observer callbacks (`operation.reentrant`) before any waiting; a callback may still dispose a subscription. As in the core, the refusal does not follow work to another thread or task, so a body that waits for such work deadlocks.

There is no wall clock, timer or engine tick. The host pauses by not advancing, and scales real time itself:

```csharp
clock.AdvanceBy(SimulationDuration.FromMicroseconds(hostElapsedMicroseconds * speed), budget: 10_000);
```

## Periodic systems

```csharp
var needs = clock.AddFixedStep(needsTick, SimulationDuration.FromMilliseconds(100), firstDue);
var move = clock.AddFixedStep(moveTick, SimulationDuration.FromMilliseconds(100), firstDue, needs);
clock.AddElapsed(cropTick, SimulationDuration.FromSeconds(60), firstDue, baseline, move);
```

The operation is `Operation<PeriodicTick, CommitResult>`; `PeriodicTick` carries `Due`, `Interval` and `Elapsed`. Occurrences are due at `firstDue + n * interval`, independent of when or whether earlier ones succeeded, and every one runs: nothing is coalesced or skipped on its own. `Elapsed` is the interval for a fixed step. For an elapsed time system it is the time since its last successful occurrence, counted from `baseline` (required, at most `firstDue`) the first time. A longer interval is the author's decision and must respect what the system's effects depend on. Systems cannot be removed or re-phased.

## Scheduled requests

A queue holds the requests of one kind. Its arguments are an `unmanaged` value, and one operation handles it.

```csharp
var completions = clock.RegisterRequests<EntityId>("completion");
clock.Handle(completions, complete);   // Operation<EntityId, CommitResult>

var start = Operation.Define<EntityId, CommitResult>(
    "start",
    AccessSet.Of(Access.Write(workshops), Access.Structure(completions)),
    (context, id) => context.Atomic(id, startBody));

// Inside startBody: ingredients, busy flag and completion are one change.
var handle = scope.Write(completions).ScheduleAfter(SimulationDuration.FromSeconds(5), id);
```

A queue has no reading members of its own: requests are inspected through the admitted context or the coordinator, so staged changes are never visible outside their scope.

`context.Write(queue)` schedules, cancels and reschedules and needs `Access.Structure(queue)`; `context.Read(queue)` inspects and needs `Access.Read(queue)`. A queue is claimed as a whole (`access.keys`). A queue is a store like any other: conflicting users serialize, everything else stays eligible to overlap, `Require` adds invariants on `Request<TArgs>` and `MutationFilter` selects it. A handler needs no claim on the queue it was dispatched from unless it changes it.

- `Schedule(due, args, order, correlation)`: `due` is not before now (`time.past`). Without a correlation the request inherits the scheduling execution's.
- `Cancel(handle)` and `Reschedule(handle, due, order)` return false, without effect, when the request is no longer pending (finished, cancelled or dispatched). A handle of another queue or world is a failed access (`request.foreign`).
- `TryGet(handle)` finds pending and dispatched requests; `CopyTo(span)` lists pending ones in no particular order.
- A `RequestHandle` is a value that can be stored in a component. A slot's generation only grows, including across rolled back schedules, so an old handle never names a later request.
- Destroying an entity does not cancel requests that name it. Handlers check `IsAlive`.

### Atomicity and evidence

Scheduling changes join the surrounding atomic scope and share its commit id, instant and correlation with the gameplay changes. Outside a scope each is its own commit. Reads inside the scope see staged requests; nobody else can, because the scope holds the queue. Rejection, a later invariant failure, an exception or a poisoned scope restores every request with its original due instant and place. A schedule an immediate commit rejects returns `default`.

A scope with no net effect is `NoChange`: schedule then cancel, or reschedule away and back, which also keeps the request's place among ties. Rescheduling to the current due instant and order does nothing.

Observed queues produce `RequestScheduled`, `RequestRescheduled` and `RequestCancelled` records, one per field (`Due`, `Order`, `Correlation`, `Args...`) with typed before and after values, and one `RequestCompleted`, `RequestRejected` or `RequestFaulted` record per dispatched request, carrying the commit id the handler returned. `MutationRecord.Request` is the handle and `Key` the slot. Outcome records have no field, so field filters do not select them. Nothing is built while the queue is unobserved.

## Advancement and ordering

`AdvanceTo(target, budget, mode)` and `AdvanceBy(duration, budget, mode)` run everything due up to and including the target, visiting only instants with work.

At one instant:

1. A **wave** is the work eligible now. Work that becomes due now after the wave started dispatching, whether scheduled or rescheduled by a handler or by the host between bounded calls, joins the next wave.
2. A wave runs level by level of predecessors. A source's level is one more than the highest level among the sources named in its `after`; a source without predecessors has level 0. A predecessor must already exist, so there are no cycles. The order holds within a wave: a predecessor's work created for a later wave runs after successors of the current one.
3. A level is dispatched in **groups** that are free of conflicts. Eligible work is considered in a fixed order: sources by registration, requests of a queue by `order` (lower first) and then insertion. An item joins the group unless its `AccessSet` conflicts with that of an earlier eligible item, joined or not. So conflicting work runs in that order, one group after another, later work never overtakes a pending conflict, and independent work overlaps. A handler whose access conflicts with itself takes one request per group. Worker arrival decides nothing.
4. A group is frozen, its requests are marked dispatched, and it is submitted to the world's admission. The next group is selected when all of it has settled.

Rescheduling places a request behind others already waiting with the same due instant and order. Requests scheduled by unordered nodes of one host `ExecutionBatch` have no defined order among themselves.

A running handler can cancel or reschedule any request not yet dispatched: one of a later level, or one of its own level that waits behind a conflict. A request dispatched in the same group or earlier is out of reach.

| `AdvanceStatus` | Meaning |
|---|---|
| `Reached` | The clock is at the target and nothing due remains. |
| `BudgetExhausted` | At least `budget` items were dispatched and more remain. |
| `SameInstantLimit` | `SameInstantWaveLimit` (default 1000) consecutive waves ran at one instant and it still has work. |
| `Faulted` | A handler threw. |

`AdvanceResult` also reports the reached instant, dispatched, rejected and faulted counts, and `DueRemaining`, the work due at that instant and not dispatched.

The budget is checked **between groups**, which are never split, so a call may exceed it by less than one group. Because of that, any sequence of bounded calls dispatches the same groups in the same order as one unbounded call. The clock does not move to a new instant once the budget is used up, and never past outstanding work. The wave count survives bounded calls and resets when the instant is settled. Nothing is dropped at the limit: raise it or cancel the work and advance again. There is no wall clock interruption or cancellation token.

A queue with due requests and no handler stops advancement with `request.unhandled`.

`ExecutionMode.Serial` runs a group's items one at a time on the calling thread with the same order and authority.

## Outcomes and faults

A handler or periodic operation returns a `CommitResult`. `Rejected` is normal gameplay refusal: the request or occurrence is consumed and counted. Any other status is success; `default` suits a handler that wrote immediately. A handler that swallows a rejected `Atomic` and returns something else has succeeded.

An exception is a fault. The rest of the group, which conflicts with nothing in it, still runs and settles; no later group starts, so no work that conflicts with the failed item runs after it, and the clock stays. Unstarted requests keep their handle, due instant and order, and unstarted periodic occurrences stay due. `clock.Fault` names the instant and every failure with its source, request handle and exception. `AdvanceTo` returns `Faulted` without doing anything until `Acknowledge()`.

- Nothing is retried and nothing is rolled back beyond the handler's own atomic scope. Immediate writes made before the exception are facts and are not repeated.
- A failed request is consumed.
- A failed periodic occurrence stays due until acknowledged and is then skipped to the next phase instant. `LastSuccess` keeps the last successful one.
- After `Acknowledge()` the pending work runs once; it sees whatever the failed handler had written immediately.
- Every selected item of a group starts, so there is no dispatched but unstarted work to restore.

To repeat failed work, the host repairs state and schedules it again.

Coalesced semantic requests and the bounded handoff build on scheduled requests; see [simulation](simulation.md).

## Cost, capacity and limits

Peeking is O(1) per source; scheduling, cancelling and rescheduling are O(log n) in an indexed binary heap. Finding the next instant and each group is linear in the number of periodic systems and queues, plus a conflict check of each eligible source against those before it; neither depends on the number of pending requests. Warmed, unobserved advancement, scheduling churn and due execution allocate nothing (`TemporalAllocationTests`).

Memory follows high water marks and is not returned: queue slots (the most requests live at once, plus those a single scope created before it ended), the group and per queue selection buffers (the largest group), and the world's pooled frames. Slot capacity doubles from 16. No history of finished requests is kept. At most `max(16, 4 * processors)` items of a group are admitted or queued at once, the rest follow in order.

Conflicting work runs one group at a time however many cores there are, and a group ends with its slowest item: a chain of conflicting work does not proceed alongside longer independent work selected with it. Operations that schedule into one queue serialize on it, including handlers that schedule their own successor.

**Settled instants, load and pause (M073).** An instant is settled when nothing is due at or before `Now`; that is a stated guarantee, and [persistence](persistence.md) captures its points there. A load sets the clock and the periodic schedules before the world runs; nothing else can move them. From the instant an explicit save selects until immutable capture handoff or reserved exact committed-point reuse, the coordinator is held; ordinary persistence never holds it, and named-file publication after handoff does not hold it. While held, advancing returns `Held` and writing host calls fail with `time.held`. Names of periodic systems are unique (`time.duplicate`), and a save refers to them by name.

Not provided: removing systems or queues, calendars, retry or recovery workflows, dependencies between individual requests, priorities across queues beyond `after` and registration order, and fairness between queues under a budget.

## Commands

From `engine/` in PowerShell 7:

```powershell
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Temporal*' --artifacts ../artifacts/greenfield/m058/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- temporal --seconds 60 --out ../artifacts/greenfield/m058/sustained.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- temporal-scaling --out ../artifacts/greenfield/m058/scaling.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- representative --filter '*Temporal*' --job short --artifacts ../artifacts/greenfield/m058/benchmarkdotnet
```

`representative` runs one BenchmarkDotNet case per workload shape. The full parameter matrix remains available without it and is not required.

## Measurements

Recorded 2026-12-26 on the corrected dispatch, on an Intel Core i7-8650U laptop (4 cores, 8 logical), Windows 11 build 26300, .NET 10.0.15 (SDK 10.0.404), Release, workstation GC, on a shared machine. Timings are diagnostic, not budgets. Allocation is counted for the whole process.

**Scaling.** 5,000 advancements after 2,000 of warmup. One advancement is 1 ms of semantic time: four periodic partitions over 10,000 entities, about nine due requests that each commit and schedule a successor, and one atomic reschedule, cancel and replacement.

| Pending | Mode | Requests executed | Allocated | Managed heap after warmup / at end | Slots / capacity |
|---|---|---|---|---|---|
| 1,000 | Serial | 45,000 | 0 B | 2,532,600 / 2,532,192 B | 1,001 / 1,024 |
| 1,000 | Parallel | 45,000 | 1,512 B | 2,554,352 / 2,555,384 B | 1,001 / 1,024 |
| 10,000 | Serial | 45,173 | 288 B | 3,815,920 / 3,815,920 B | 10,001 / 16,384 |
| 10,000 | Parallel | 45,173 | 568 B | 3,821,096 / 3,821,128 B | 10,001 / 16,384 |
| 100,000 | Serial | 45,610 | 288 B | 13,628,528 / 13,628,528 B | 100,001 / 131,072 |
| 100,000 | Parallel | 45,610 | 568 B | 13,633,792 / 13,633,824 B | 100,001 / 131,072 |

Each of the 5,000 periodic-and-request advancements also ran one change scope; pending, slots and capacity were the same at both points. The few hundred or thousand bytes are one-off totals, under 0.31 B per advancement, and do not grow with the population. Retained memory grows with it.

**BenchmarkDotNet**, `ShortRun`, one case per shape:

| Case | Op | Allocated per op | Mean |
|---|---|---|---|
| Periodic, 10,000 entities, parallel | one advancement | 0 B | 188 us |
| Schedule and execute, 10,000 pending, serial | 16 requests | 0 B | 10 us |
| Cancel and reschedule, 10,000 pending | one scope | 0 B | 0.76 us |
| Mixed, 10,000 pending, parallel | one advancement and scope | 0 B | 61 us |
| Concurrent due, 8 kinds, no extra work, parallel | one advancement | 0 B | 13 us |

**Sustained** mixed workload (the scaling shape, 10,000 pending), 60 s after 5 s warmup:

| | Serial | Parallel |
|---|---|---|
| Advancements / requests executed | 223,905 / 2,015,154 | 304,525 / 2,740,691 |
| Allocated | 0 B | 288 B (0.0009 B per advancement) |
| Gen0/1/2 collections | 0 / 0 / 0 | 0 / 0 / 0 |
| Managed heap after warmup / at end | 35,798,248 / 35,798,248 B | 35,820,536 / 35,820,536 B |
| Queue pending / slots / capacity, both points | 10,000 / 10,001 / 16,384 | 10,000 / 10,001 / 16,384 |
| Advancement p50 / p95 / p99 / max, us | 267 / 295 / 366 / 1,090 | 185 / 268 / 310 / 26,727 |

`TemporalAllocationTests` holds the warmed, unobserved allocation target for periodic, schedule/execute, cancel/reschedule and mixed shapes, serial and parallel, with 64 pending requests.

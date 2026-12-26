# Temporal execution

Operative contract for semantic time, periodic systems and scheduled requests in `engine/`, delivered by [M058](../milestones/MILESTONE-058-semantic-time-and-temporal-execution.md). It extends the [simulation core](simulation.md), whose access, atomicity, observation and admission rules apply unchanged. Code: `Coordinator.cs` and `Requests.cs` in `src/Engine.Simulation`.

## Time and authority

`SimulationInstant(long Ticks)` and `SimulationDuration(long Microseconds)` have checked arithmetic. Durations are built with `FromMicroseconds`, `FromMilliseconds` or `FromSeconds`. In a coordinated world a tick is one microsecond since the world origin; there is no calendar.

A world is **standalone** (callers supply `ExecutionStamp`s and own their meaning, as before) or **coordinated**. `world.Coordinate()` returns the `SimulationCoordinator` and is decided once, before gameplay: after `Execute` or `Run` it fails with `time.started`. `Setup` alone does not count. Afterwards `world.Execute`, `world.Setup` and `world.Run` fail with `time.coordinated`, with or without a stamp.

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
2. A wave runs in **groups** by predecessor level. A source's level is one more than the highest level among the sources named in its `after`; a source without predecessors has level 0. A predecessor must already exist, so there are no cycles. The order holds within a wave: a predecessor's work created for a later wave runs after successors of the current one.
3. A group is frozen and its requests are marked dispatched, then submitted to the world's admission in a fixed order: sources by registration, requests of a queue by `order` (lower first) and then insertion. Conflicting work therefore runs in that order, and independent work overlaps. Worker arrival decides nothing.

Rescheduling places a request behind others already waiting with the same due instant and order. Requests scheduled by unordered nodes of one host `ExecutionBatch` have no defined order among themselves.

Cancelling or rescheduling a request of a later group succeeds; a request of the same or an earlier group is already dispatched.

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

An exception is a fault. The rest of the group, which is independent work, still runs and settles; no later group starts and the clock stays. `clock.Fault` names the instant and every failure with its source, request handle and exception. `AdvanceTo` returns `Faulted` without doing anything until `Acknowledge()`.

- Nothing is retried and nothing is rolled back beyond the handler's own atomic scope. Immediate writes made before the exception are facts and are not repeated.
- A failed request is consumed.
- A failed periodic occurrence stays due until acknowledged and is then skipped to the next phase instant. `LastSuccess` keeps the last successful one.
- Work of later groups stays pending with its order.
- Every selected item of a group starts, so there is no dispatched but unstarted work to restore.

To repeat failed work, the host repairs state and schedules it again.

## Cost, capacity and limits

Peeking is O(1) per source; scheduling, cancelling and rescheduling are O(log n) in an indexed binary heap. Finding the next instant and each group is linear in the number of periodic systems and queues, not in pending requests. Warmed, unobserved advancement, scheduling churn and due execution allocate nothing (`TemporalAllocationTests`).

Memory follows high water marks and is not returned: queue slots (the most requests live at once, plus those a single scope created before it ended), the group and per queue selection buffers (the largest group), and the world's pooled frames. Slot capacity doubles from 16. No history of finished requests is kept. At most `max(16, 4 * processors)` items of a group are admitted or queued at once, the rest follow in order; an item that is free to run can therefore wait behind that many earlier conflicting ones.

A large group of conflicting handlers runs one at a time however many cores there are. Operations that schedule into one queue serialize on it, including handlers that schedule their own successor.

Not provided: persistence, removing systems or queues, calendars, retry or recovery workflows, dependencies between individual requests, priorities across queues beyond `after` and registration order, and fairness between queues under a budget.

## Commands

From `engine/` in PowerShell 7:

```powershell
dotnet test --project tests/Engine.Simulation.Tests/Engine.Simulation.Tests.csproj -c Release
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Temporal*' --artifacts ../artifacts/greenfield/m058/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- temporal --seconds 60 --out ../artifacts/greenfield/m058/sustained.json
```

## Measurements

Recorded 2026-12-26 at revision `461f90e` on an Intel Core i7-8650U laptop (4 cores, 8 logical), Windows 11 build 26300, .NET 10.0.15 (SDK 10.0.404), Release, workstation GC, on a shared machine. Timings are diagnostic, not budgets.

**Scaling evidence is missing.** M058 asks for BenchmarkDotNet `MemoryDiagnoser` results for periodic, schedule/execute, cancel/reschedule, mixed and concurrent due work at 1,000, 10,000 and 100,000 pending requests. The suites exist, but the owner had the run stopped before it finished. No benchmark table is recorded and no claim is made about how allocation or time scales with population.

Sustained mixed workload, 60 s measured after 5 s warmup. One advancement is 1 ms of semantic time: four periodic partitions over 10,000 entities, about nine due requests that each commit and schedule a successor, and one atomic reschedule, cancel and replacement, with 10,000 requests pending.

| | Serial | Parallel |
|---|---|---|
| Advancements / requests executed | 202,155 / 1,819,372 | 243,664 / 2,192,943 |
| Allocated, whole process | 0 B | 288 B (0.0012 B per advancement) |
| Gen0/1/2 collections | 0 / 0 / 0 | 0 / 0 / 0 |
| Managed heap after warmup / at end | 35,799,272 / 35,799,272 B | 35,845,104 / 35,845,104 B |
| Queue pending / slots / capacity, both points | 10,000 / 10,018 / 16,384 | 10,000 / 10,018 / 16,384 |
| Advancement p50 / p95 / p99 / max, us | 291 / 335 / 531 / 1,334 | 242 / 307 / 346 / 14,199 |

`TemporalAllocationTests` holds the warmed, unobserved allocation target for periodic, schedule/execute, cancel/reschedule and mixed shapes, serial and parallel, counting the whole process, with 64 pending requests.

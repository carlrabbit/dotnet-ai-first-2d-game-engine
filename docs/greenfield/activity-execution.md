# Greenfield activity execution

Operative contract for character-bound activities under `engine/src/Engine.Gameplay/Activities`, under [greenfield engineering](engineering.md). State, access, atomicity and time remain those of the [simulation core](simulation.md) and [temporal execution](temporal-execution.md); operations are those of [capability composition](capability-composition.md). This is not a workflow engine or a planner: nothing here chooses what a character does.

An **activity** is an immutable graph of steps over one typed unmanaged state record, run for one actor in semantic time. Its steps invoke the same operations as direct gameplay. What it committed stays committed when it is interrupted, and processes the domain owns continue without it.

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Gameplay.Tests -c Release
dotnet test --project tests/Engine.Gameplay.Tests -c Release -- --treenode-filter "/*/*/Activity*/*"
dotnet run -c Release --project src/Engine.Gameplay.Examples -- activities ../artifacts/greenfield/m061/activities.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- activity-temporal
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*Activity*' --job short --artifacts ../artifacts/greenfield/m061/benchmarkdotnet
```

## Composition

Compose once, at world construction:

1. `new ActivityRuntime(clock, transitionLimit)`.
2. `AddGroup(name)` for each static execution group.
3. Build the domains; one that announces a condition takes its group's `Notifier`.
4. Define activities and `group.Add(definition)`.
5. `Seal()`. Groups, activities and declared access are fixed afterwards. `Runtime.Groups` is a read-only view.

[ActivityWorld](../../engine/src/Engine.Gameplay.Examples/ActivityWorld.cs) is the reference composition.

## Authoring

```csharp
public readonly record struct BarricadeJob(EntityId Site, SimulationDuration StrikeTime, bool Built);

var build = Activity.Define<BarricadeJob>("zombie.build-barricade", activity => activity
    .Holding(Claim, Position, Release, Position, held => held
        .Query(IsBuilt, static (_, job) => job.Site, static (job, built) => job with { Built = built })
        .While(static job => !job.Built, strike => strike
            .Wait(static (_, job) => job.StrikeTime, cue: "barricade.strike")
            .Command(Strike, Position)
            .Query(IsBuilt, static (_, job) => job.Site, static (job, built) => job with { Built = built }))));

static WorkPosition Position(EntityId actor, BarricadeJob job) => new(job.Site, actor);
```

| Step | Meaning |
|---|---|
| `Command` | A gameplay command. Its effects and the move past it are one commit. A refusal fails the activity. |
| `Query` | A read-only operation bound into the state. |
| `Require` | Fails with an authored reason unless the state satisfies the predicate. |
| `If`, `While` | Branch and repetition over the state. |
| `Wait` | The character spends a duration. Suspension keeps the remainder. |
| `WaitUntil` | A world instant, which also passes while suspended. |
| `WaitFor` | A condition: `ActivityCondition.Polled` or `Notified`. |
| `Call` | A reusable subactivity with its own state, flattened at the call site. |
| `Fork` | Two or more branches in one actor's graph; continues when all succeeded. |
| `Holding` | Acquire, run the body, release. The obligation is recorded with the acquisition. |

`cue` is a descriptive presentation name for an impact point; nothing plays it.

Every function given to a step must be a pure function of its arguments. Release arguments are captured at acquisition, not recomputed later. A release must accept what is already released.

`Group.Add` refuses, before anything runs, with a stable `ActivityException.Code`: `activity.empty`, `activity.fork`, `activity.undefined`, `activity.recursive`, `activity.query` (a query or check without read-only access), `activity.interval` (non-positive reevaluation interval), `activity.duplicate`, `activity.sealed`. `Define` refuses `activity.redefined`; adding to a finished body is `activity.closed`. An operation of another world fails at `Add`. Binding types are checked by the C# compiler. There are no jumps and no recursion.

## Continuation and state

The whole continuation is unmanaged records in component stores of the actor:

| Store | Content |
|---|---|
| `{group}.activity` | Root header: graph, status, outcome, reason, blocker, failed node, cleanup wakeup, ticket and acquisition counters, run number. |
| `{group}.branch.N` | Node, phase, pending wakeup handle, due instant, remaining delay, condition ticket. |
| `{group}.state.{Type}.{i}` | Activity and subactivity state. |
| `{group}.hold.{Type}.{i}` | Held obligations with their release arguments. |
| `{group}.interest.{Type}.{i}` | Registered condition interest. |

Slots are assigned statically: sequential and repeated calls reuse them, simultaneous branches get distinct ones, and entering a call overwrites its slot. Records are attached and reset by `Start`; progression only writes them. There is no managed blackboard, execution stack or entity per step. Forked branches share the activity state, each step reading and writing it in its own commit.

Node ids are structural paths such as `lab.work/0.holding/body/2.lab.poison`. They are stable for an unchanged definition only. Reason ids and definition ids are runtime values. A [save](persistence.md) therefore names groups, activities and reasons, and compares the graph of each activity by node paths, node kinds, branch count and slot stores: a changed graph rejects a run in progress and loads an ended one with fresh records. State, obligation and interest records are saved, so running, suspended and ending runs carry on.

## Lifecycle

A root records the instant of its last start, suspension, resumption or end (`ActivityRoot.Changed`). `ActivityGroup.RootClaim` and `TryReadRoot` let a domain operation gate on an actor's run; [movement](navigation.md#movement) does. An actor's run counter refuses to wrap (`activity.runs-exhausted`).

One root activity per actor across all groups. `Start` is `{group}.start.{activity}` and refuses `activity.busy` while another is running, suspended or ending.

```text
Running <-> Suspended
Running -> Completed
Running | Suspended -> Cancelled          (through Ending while obligations are held)
Running -> Failed                         (through Ending while obligations are held)
```

| Operation | Effect |
|---|---|
| `Suspend` | Withdraws wakeups and registrations, keeps what remains of delays. Domain claims are retained. `ActivityRoot.Suspended` accumulates the run's suspended time at resume and end, so domains can count active time. |
| `Resume` | Delays get their remainder; a passed deadline runs now; conditions are reevaluated. |
| `Cancel` | Stops progression in one commit. Cleanup of held obligations runs as scheduled work of the same instant, one commit per release, newest first, within the activation budget. |
| `Retry` | Tries a refused release again. |
| `Recover` | Replaces a lost wakeup after an acknowledged fault. |
| `RemoveActor` | Refuses `activity.active` or `activity.obligations`, otherwise destroys the actor. Needs exclusive access. |
| `Status`, `Inspect` | Admitted reads. |

Suspension retains claims by policy: the reference barricade builder keeps the work position. A domain whose claim must lapse releases it itself.

A refused **step** rolls back as a whole. The failure is then recorded in its own commit, siblings are stopped, and cleanup follows. A refused **release** at the normal end of `Holding` does not fail the activity: the branch is `Blocked` and the root names the blocker. A refused release during cleanup leaves the activity `Ending` with the obligation. It is never reported terminal while something is held, and a terminal activity has no blocker.

Cleanup shares the transition budget. One activation makes at most `transitionLimit` steps and releases together, counting the steps that led to a failure, then stays `Ending` and schedules the rest at the same instant under the root's cleanup handle. Order, refusal, `Retry` and `Recover` apply unchanged across activations.

Trusted low-level `DestroyEntity` is not gameplay removal. It runs no cleanup; a pending wakeup then finds nothing and is refused as stale, and a reused slot is a different generation.

Terminating a character-bound activity does not cancel domain processes. The fertilizing machine keeps running.

### Lifecycle notices and pending activation

`group.Observe(factory, after)` delivers `ActivityNotice` (started, suspended, resumed, ending, terminated, cleanup blocked) with group, actor and run to an operation admitted on its own, through a queue of that group. A rolled-back transition publishes nothing. Each run terminates once; a handler may still fail, so keep authoritative state to reconcile from and check the run.

`runtime.Deferrable(activity)`, before sealing, gives a typed `DeferredActivation`. `Reserve` records one pending activation per actor across all groups, awaiting the group, actor and run being ended; superseding is explicit and raises its revision. A direct `Start` is rejected while one is outstanding. After the awaited run terminates, `Activate` revalidates, starts and consumes it in one scope; `Discard` removes it by revision. Blocked cleanup keeps it until `Retry` settles. `Activate` also refuses `Busy` while the awaited run has not ended, and `activity.obsolete` when the awaited run is no longer the one that group holds; recover from the latter with `Discard`. A notice or call naming a destroyed or reused actor finds nothing pending. If the start is refused, the earlier cancellation stays and the caller records or discards the pending activation separately; nothing retries in the same instant by itself.

Pending parameters are kept in one store per parameter type, not per activity. Beginning, superseding, discarding and entity destruction remove the record, so an actor retains at most its one outstanding parameter value. `PendingParameterAccess()` names those stores for operations that need them.

## Waits and notifications

Each wait has its own wakeup in the group's request queue; a handler checks actor, branch and request handle, so a replaced or cancelled wakeup has no effect. There is no global polling.

A **condition** is a read-only check, evaluated on entry and on every wakeup. A notified condition also registers interest through a domain command in the same commit as the check, so no transition falls between them. The domain stores the opaque `ActivityWaiter` and calls `Notifier.Notify` in the commit of its own transition, declaring `Notifier.Access`. A notification carries a ticket that is never reused; a stale or duplicate one is ignored, and a current one only causes a new evaluation. An optional fallback interval reevaluates that waiter alone. Interest is withdrawn on satisfaction, suspension, cancellation and failure. Unregistering must not refuse; a refusal during failure handling throws `activity.unregister`.

At most `transitionLimit` immediate steps and cleanup releases (default 32) run in one activation. The activity then yields at the same instant, so the coordinator's `SameInstantWaveLimit` bounds a graph that never waits. No time is invented.

## Faults and recovery

The progression handler owns one atomic scope per step and refuses to run inside another (`activity.nested-progression`). Earlier steps stay committed.

A technical fault is not a domain refusal. As specified by temporal execution, the faulted request is consumed and advancement halts until acknowledged. The continuation stays at its last commit and remains inspectable. After repair:

```text
clock.Acknowledge()
runtime.Recover(actor)
```

`Recover` refuses `activity.fault-unacknowledged`, and `activity.not-recoverable` when nothing is missing. A registered notification-only wait is healthy and is refused: it names no wakeup. A notification is named on the branch, in its own commit, before the condition is evaluated, so one consumed by a fault leaves a retired handle that `Recover` replaces. It schedules replacements for missing wakeups only; committed steps do not run again. Nothing retries automatically.

## Execution groups and access

A group has one wake queue, its own continuation stores and one handler whose static access is the union of everything its graphs invoke. Activities of one group serialize. Groups whose stores do not conflict may overlap; distinct actors or queues alone do not achieve that. `Start` and the lifecycle operations span groups and are host commands. An operation with exclusive access in a graph would make its group conflict with everything.

The reference `construction` and `synthesis` groups declare non-conflicting access.

## Reference activities

- [Construction](../../engine/src/Engine.Gameplay.Examples/Construction.cs): barricade progress belongs to the site, two work positions, progress survives interruption. A builder learns that another finished the site at the end of its own current strike; a strike on a built site changes nothing.
- [Fertilizing](../../engine/src/Engine.Gameplay.Examples/Fertilizing.cs): reusable fetch subactivity; start the synthesizer under a receipt; wait for that run while fetching more in a second branch; collect.

The synthesis process is identified by its request handle, held with the outcome in a domain-owned `synthesis-receipt` until the activity forgets it. A later run of the machine is therefore not mistaken for the intended one. Cancelled and blocked runs also end the wait, and fail the activity with `synthesis.not-produced`. One watcher per machine is this example's policy (`synthesis.watched`), not a limit of the mechanism. Numbers are illustrative.

`FarmSynthesis` takes the receipts optionally; without them its operations and declared access are as before.

## Inspection

`Runtime.Describe().ToJson()`, exported by the `activities` command, is deterministic discovery built from the compiled node tables and the actual operations: activities, groups, node ids, kinds, edges, branches, cues, fallbacks, reasons and operation references with their access.

`Runtime.Inspect` returns a detached snapshot of the authoritative records: status, outcome, reason, blocker, failed node, branches with waits and whether a wakeup is pending, bindings and held obligations. It allocates.

## Evidence (M061, Windows 11, i7-8650U, .NET 10.0.15)

Warmed, unobserved. Setup, definition and export are excluded.

`activity-temporal`: 5,000 builders on 2,500 sites and 5,000 farmers with a machine each, 100 staggered cohorts, 1,000 advancements of 40 ms after 400 warmup. 10k actors keeps every queue, store and branch kind populated at once.

| Measure | Value |
|---|---|
| Activities started / completed / cancelled with claims or receipts held | 100,000 / 97,000 / 3,000 |
| Scheduled work dispatched / refused | 549,000 / 0 |
| Process-wide allocated bytes, measured window | 384 |
| Retained managed bytes before / after | 22,889,920 / 22,890,096 |
| Construction queue pending / slots / capacity, before and after | 4,902 / 4,903 / 8,192 |
| Synthesis queue | 6,201 / 6,300 / 8,192 |
| Completion queue | 3,750 / 3,750 / 4,096 |

The 384 bytes are a fixed window total (under 0.4 byte per advancement). Branch store counts were not reported separately: records are attached at first start and only rewritten afterwards, and retained memory is flat.

Short BenchmarkDotNet runs (MemoryDiagnoser, 3 iterations), one 40 ms advancement:

| Case | Mean | Error | Allocated |
|---|---|---|---|
| `Construction`, 1,000 builders | 89 us | 22 us | none |
| `Fertilizing`, 1,000 farmers | 206 us | 116 us | none |

Timings are diagnostic, from a shared machine; they are not acceptance thresholds.

After the F01–F04 corrections the direct workload was repeated; the BenchmarkDotNet results above predate them and were not rerun. Counts, queue storage and flat retained memory were as above (22,887,992 / 22,889,112 bytes). The measured window allocated 0 to 1,256 bytes over five runs of 1,000 advancements and 1,240 bytes over one of 3,000: a fixed amount that does not grow with the window. The harness exits 1 when a window exceeds one byte per advancement, which the runs at about 1,250 bytes did. A warmed notification-only reevaluation, which the workload does not exercise, is covered by `ActivityAllocationTests`.

## Limitations

- No planning, navigation or presentation playback.
- A `Holding` release is named from state known before the acquire. To take over something another owner holds, give it an identity derived from the source, as [claim adoption](coordination.md#plans-and-activities) does.
- If a fault consumes a notification of a condition with a fallback, the fallback wakeup is still pending, so `Recover` refuses and progress resumes at the fallback.
- Purity of queries and step functions is an authoring obligation and is not checked.
- Only Windows was run. Linux and NativeAOT qualification and controlled timing and GC pause qualification are deferred to release.

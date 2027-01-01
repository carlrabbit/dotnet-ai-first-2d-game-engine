# Needs and motivational state

Operative contract for needs under `engine/src/Engine.Gameplay/Needs`, under [greenfield engineering](engineering.md), delivered by [M065](../milestones/MILESTONE-065-needs.md). State, access, atomicity and time remain those of the [simulation core](simulation.md) and [temporal execution](temporal-execution.md); operations and discovery are those of [capability composition](capability-composition.md). Nothing here chooses what a character does.

A **need** is game-authored motivational state: a deprivation that changes over semantic time, that gameplay satisfies, and that later planning can estimate. It is calculated when asked for. No need is updated periodically, and no request, event or invalidation is generated for it.

## Commands

From `engine/`:

```powershell
dotnet build -c Release Engine.slnx
dotnet test --project tests/Engine.Gameplay.Tests -c Release
dotnet test --project tests/Engine.Gameplay.Tests -c Release -- --treenode-filter "/*/*/Need*/*"
dotnet run -c Release --project src/Engine.Gameplay.Examples -- needs ../artifacts/greenfield/m065/needs.json
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- need-temporal --window 10000
dotnet run -c Release --project benchmarks/Engine.Simulation.Benchmarks -- --filter '*NeedOperation*' --job short --artifacts ../artifacts/greenfield/m065/benchmarkdotnet
```

## Authoring

1. **State.** One unmanaged record per need type, holding what is needed to evaluate it again: a baseline value, the baseline instant, the progression conditions, and for a nonlinear function the history it depends on (the origin of an isolation, the time of waking). Membership is sparse: an entity without the record does not have the need, which is not zero deprivation.
2. **Conditions and input.** An unmanaged `IEquatable` type for the conditions gameplay may change, and one for what a satisfaction is made of.
3. **Definition.** A sealed `NeedDefinition<TState, TCondition, TInput>`: stable name, unit, maximum, semantics in words, and pure functions. Shared per-individual configuration goes into a `DefinitionCatalog<T>` that the definition holds and the state refers to by id.
4. **Composition.** `new Need<TState, TCondition, TInput>(world, definition)` at world construction registers the stores `need.{name}` and `need.{name}.hold` and builds the operations once. A second need of the same name is refused by the world.
5. **Discovery.** `need.Describe(catalog)` registers the capability `need.{name}` from the actual operations.

No shared code changes for a new need. `NeedTests` composes a fourth one with different state and mathematics.

| Function | Obligation |
|---|---|
| `IsValid` | Ids known; numbers finite and within the definition's own limits. |
| `BaselineOf` | The instant of the state, not negative. |
| `Evaluate` | Deprivation at any instant from the baseline to `long.MaxValue` ticks, in `0..Maximum`, without overflow. |
| `Rebase` | The same progression from a new baseline, preserving what a nonlinear function depends on. |
| `ConditionOf`, `AcceptsCondition`, `WithCondition` | Read, validate and apply conditions. `WithCondition` gets already rebased state. |
| `AcceptsInput`, `Satisfy` | Validate and apply a satisfaction. `Satisfy` gets already rebased state. |
| `Motivate` | Authored significance, finite for any state that is read or committed. Defaults to the deprivation. No ranking between needs. |
| `PredictsThresholds`, `Threshold` | Opt in to prediction, and say per state whether it is reliable. |

Purity is an authoring obligation and is not checked.

## Operations

| Member | Kind | Access | Effect |
|---|---|---|---|
| `Applicable` | query | read state | The live entity has the need. |
| `Read` | query | read state, hold | `NeedReading`: need, subject, instant, deprivation, motivation, whether the conditions are temporary. |
| `Estimate` | query | read state, hold | Readings before and after one satisfaction at an instant. |
| `Predict` | query | read state, hold | Threshold prediction. |
| `Attach`, `Detach` | command | structure state | Membership. Detach refuses while a condition is held. |
| `Satisfy` | command | write state | Rebase to now, then satisfy. |
| `Change` | command | write state, read hold | Rebase under the old conditions, apply the new ones. The same condition is `NoChange` and does not rebase. Refused while held. |
| `Rebase` | command | write state | Move the baseline to now. |
| `Hold`, `Release` | command | write state, structure hold | One temporary condition under one owner token. |

Every command is one atomic scope and composes by `Invoke` under a parent that declares its access. A refusal dooms the parent's scope.

### Refusals

Commands reject with, and queries return as `Reason`:

| Reason | Meaning |
|---|---|
| `need.subject` | Stale, destroyed, foreign or default entity. |
| `need.missing` | A live entity without this need. |
| `need.time` | An instant before the current semantic time. Queries do not reconstruct history. |
| `need.input` | Unusable input, condition or threshold. |
| `need.held`, `need.attached` | A temporary condition is owned; the need is already there. |
| `need.state` | Stored or attached state is unusable, or its baseline is after now. |
| `need.result` | An authored function returned something out of bounds, including a non-finite motivation. Nothing was committed from it. |

A state that `Attach`, `Satisfy`, `Change`, `Rebase`, `Hold` or `Release` would commit needs a deprivation within bounds and a finite motivation at the commit instant, the same as a reading of it, so a command and the `After` of its estimate agree. An intermediate rebased state is not asked for a motivation. A refused `Release` keeps the hold. Progression can still reach a non-finite motivation later; a reading then answers `need.result`. `Detach` asks nothing of the definition.

An unavailable reading has NaN deprivation and motivation. Trusted low-level writes to the stores keep core semantics: they are not intercepted, and are diagnosed by the next operation.

## Time and precision

Evaluation is from the authoritative state at an instant at or after its baseline. The current query uses `context.Now`. A later instant gives a conditional value: it assumes unchanged progression conditions. When `Temporary` is set, the owner of the condition may release it before then.

Elapsed time is a difference of integer microseconds, so no time is lost. Values are `double`. Each rebase rounds once. For the reference needs, with deprivation in `0..100`, unchanged progression split by up to 100,000 rebases agrees with the unsplit value within `1e-8`; a test holds that for 20,000. Reads never rebase, so reading more or less often changes nothing. Saturation is not owed back: after a clamp at the maximum, progression continues from the maximum.

## Estimates and prediction

`Estimate` runs the same validation, rebase and satisfaction functions as `Satisfy`. It equals the command executed at that instant if the state and conditions have not changed meanwhile. It covers the need only: whether the command's resources or other participants will be available is not estimated. Sequences of effects are not simulated.

`Predict` is evaluated at now and answers, for deprivation **at or above** a threshold:

| Outcome | Meaning |
|---|---|
| `AlreadyReached` | Now. |
| `Predicted` | The first microsecond instant whose computed value reaches it under unchanged conditions. |
| `NoCrossing` | The threshold exceeds the maximum, or the value at the last representable instant is below it. |
| `Unknown` | Missing need or invalid input (with `Reason`), no authored prediction, or the definition calls it unreliable. |

A definition answering `ThresholdSupport.Rising` asserts that its computed value never decreases under unchanged conditions. The instant is then found by bisection over `Evaluate`, at most 63 evaluations without allocation. It is exact with respect to the computed function; near a flat approach the computed crossing can differ from the mathematical one by more than a microsecond. Falling thresholds are not offered.

No request is scheduled. A consumer that wants to act then schedules its own request and checks the need again when it runs.

## Temporary conditions and activities

`Hold` records the replaced condition together with the new one's owner. A second hold, any `Change` and `Detach` are refused while it exists, so `Release` never restores a stale condition over another change. `Release` rebases at the actual instant and keeps every satisfaction earned meanwhile. It accepts an absent hold, another owner's hold and a destroyed subject without effect, so it suits an activity's `Holding` with captured arguments.

Suspension does not release a `Holding`. Therefore hold only conditions that stand for an ongoing commitment. Exertion belongs in bounded work segments that commit their earned effects, leaving no persistent modifier.

## Reference compositions

`Engine.Gameplay.Examples` ([definitions](../../engine/src/Engine.Gameplay.Examples/ReferenceNeeds.cs), [composition](../../engine/src/Engine.Gameplay.Examples/NeedsWorld.cs)). Names, rates and policies are illustrations. No player character or clone is required.

| Need | Progression | Satisfaction |
|---|---|---|
| hunger | Linear: appetite rate times pace. | `meal.eat` consumes a food quantity and satisfies, or neither. |
| exercise | Saturating exponential towards 100. A threshold of exactly 100 is `Unknown`. | Activity `needs.train`: each timed round commits its relief. |
| social | Accelerating with isolation, scaled by company. | `company.meet` commits both participants or neither. |

Activity `needs.visit` holds a company scale of 0.25 for the visit (kept while suspended: the character is still there) and meets once per segment. Cancellation and failure release it.

```csharp
var needs = new NeedsWorld();
var one = needs.SpawnCharacter(hunger: 40, food: 500);
var meal = needs.Clock.Execute(needs.Hunger.Estimate, new NeedEstimateQuery<Nutrition>(one, new(20)));
needs.Clock.Execute(needs.Eat, new Meal(one, one, 100));
var later = needs.Clock.Execute(needs.Hunger.Predict, new ThresholdQuery(one, 70));
```

## Concurrency

Access is per store. Operations of different needs do not conflict and may run at the same time; `NeedConcurrencyTests` shows two inside their operations at once under real admission. Operations writing one need serialize, also for different characters. An activity group takes the union of its graphs' access.

## Detached projection

`NeedProjector` captures a need into a value and advances, evaluates, satisfies and changes conditions on it without touching the live need, sharing its validated calculations. A refusal leaves the projection unchanged. See [decision-making](decision-making.md).

## Performance

Declared hot paths: unobserved reads, estimates, satisfaction, condition changes, holds and composed commands. Target: no recurring managed allocation after warm-up. Setup, description and export allocate. Time passing costs nothing per character.

Measured 2026-12-27 (Windows 11 build 26300, i7-8650U, .NET 10.0.15, Release, workstation GC, shared machine; timing is diagnostic only). `need-temporal`, 10,000 characters with three needs: the dormant window advances 1 s at a time, the active window runs batches of 100 characters.

| Window | Advancements or batches | Need-driven work | Allocated (process) | Retained before / after |
|---|---|---|---|---|
| Dormant | 1,000 | 0 | 1,680 B | 9,296,400 / 9,296,400 B |
| Active | 1,000 (352,000 commands, 300,000 reads, 100,000 estimates) | - | 0 B | 9,559,416 / 9,559,480 B |
| Dormant | 10,000 | 0 | 1,680 B | 9,296,544 / 9,296,504 B |
| Active | 10,000 (3,520,000 commands, 3,000,000 reads, 1,000,000 estimates) | - | 1,680 B | 9,559,648 / 9,559,720 B |

The 1,680 B is a fixed amount that did not grow with a tenfold window; its source was not identified. The harness fails at one byte per advancement or batch, so two earlier runs exited 1: the first on the 1,000 advancement dormant window shown above, and a second, with a 10,000 dormant and 1,000 active window, on an active window of 1,680 B where the first run had measured 0 B. Population, members and queue storage were unchanged in every run.

| BenchmarkDotNet short job, 10,000 characters | Mean | Allocated per op |
|---|---|---|
| `Evaluate`: one admitted social reading | 171 ns | none |
| `ComposedMeal`: consume and satisfy, one commit (includes 1/1000 of an advancement) | 562 ns | none |

The direct workload and BenchmarkDotNet measurements above predate the F01 correction. Corrected commands validate finite motivation before committing final state; intermediate rebased states need not have finite motivation. Focused warmed allocation tests for membership, rebasing, refused results and the existing composed workload passed after correction. The full benchmark campaign was not repeated. An estimate may expose an unavailable Before and a valid After when satisfaction repairs an invalid motivational reading.

## Limitations

- No physiology, mandatory needs, planner, automatic threshold scheduling, generic modifiers. Needs, holds and reservoirs are [saved](persistence.md).
- One temporary condition per subject and need; temporary conditions do not stack.
- A destroyed entity's records are removed by the core; nothing else reacts.
- Only rising thresholds; no sequence simulation.
- Windows only. Linux, NativeAOT and controlled timing and GC pause qualification are deferred to release.

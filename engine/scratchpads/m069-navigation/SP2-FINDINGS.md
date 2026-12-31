# M069-SP2 — local navigation investigation, round 2

Exploratory results on `research/m069-local-navigation`. Nothing here is a production decision or meets a parent M069
acceptance criterion. `FINDINGS.md` beside this file is the earlier, detached round; its numbers are not comparable.

## Short answer

- **No mechanism is good enough alone.** Directional sampling (C) is the best general steering tried. Grid A* (L2) is the
  only pure mechanism that leaves the U-trap. The combination H-C+L2 adds the trap, cluster and wall corner to C,
  but loses some group-crossing arrivals and costs most in dense opposing crowds.
- **Nothing solves two-way doorways** with hard collision on. With hard collision off, direct walkers pass 16/16. The
  jam comes from refusing whole steps plus route corners everybody shares; local steering does not remove it.
- **Capable actors do not rescue a direct majority.** With 10% sampling actors among direct ones, the direct ones arrive
  0/127.
- **F1 physical authority held.** The independent oracle found no violation in 705 runs, and no F1 defect was found.

## What was built

| Part | Where |
|---|---|
| Experimental seam: `ILocomotion`, `LocomotionView`, `PathObserver` | `engine/src/Engine.Navigation/Locomotion.cs`, edits in `MovementStep.cs` |
| Policies and A, B1, B2, C | `Sp2/Strategies.cs` |
| L1, L2 and hybrid rules | `Sp2/Detours.cs` |
| Fixtures, harness, metrics, oracle | `Sp2/Cases.cs`, `Harness.cs`, `Measure.cs` |
| Study, lifetime checks, cost, replay page | `Sp2/Study.cs`, `Lifetime.cs`, `Perf.cs`, `Viewer.cs` |

The seam asks a per-actor strategy either to follow the guidance at a share of the preferred speed, or to head for a
local point. F1 then integrates, resolves and commits as before. A strategy cannot commit a pose, keep the view past
its call, or issue movement commands. Actor identity, request, receipt and route stay F1's when the policy changes.

**Control.** 24 fixtures in both creation orders give byte-identical per-tick poses, contexts, statuses and reasons on
unmodified F1 (`db245dd`), on the seam with no strategy, and on the seam with every actor on A
(sha256 `5930A659…136167F`).

**Changes to other scratchpad files.** `Baseline.cs` and `Focused.cs` now set `ActorInteraction` explicitly instead of
the removed `MovementPolicy.CollisionCategories`. The old modes compile; they were not re-run.

## Commands

From `engine/`, with `P=scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj`:

```
dotnet build -c Release Engine.slnx
dotnet test -c Release --project tests/Engine.Navigation.Tests/Engine.Navigation.Tests.csproj
dotnet build -c Release $P
dotnet run -c Release --no-build --project $P -- sp2-control  --out ../artifacts/m069-sp2/control-final
dotnet run -c Release --no-build --project $P -- sp2-study    --out ../artifacts/m069-sp2/study --sha <rev>
dotnet run -c Release --no-build --project $P -- sp2-lifetime --out ../artifacts/m069-sp2/lifetime
dotnet run -c Release --no-build --project $P -- sp2-cost     --out ../artifacts/m069-sp2/cost --sha <rev>
dotnet run -c Release --no-build --project $P -- bench --filter '*LocomotionBenchmarks*' --job short --artifacts ../artifacts/m069-sp2/bdn
```

Seeds: mixed streams 47, 48, 49; crowd jitter 47. Focused fixtures are deterministic. Study evidence is from
`458253f`; cost from `367493f`; BenchmarkDotNet from `9f55845` (the later commits change the benchmark class and add a
route-plan counter only). Cadences are 200, 100, 50 and **33** ms (30 Hz rounded to whole milliseconds).

Results: the Release build has no warnings; all engine test projects pass (1002 tests, 190 navigation); 22 lifetime
checks pass.

## Focused fixtures (10 Hz; arrived / eligible)

| Fixture | A | B1 | B2 | B2+ | C | L1 | L2 | H-B1+L1 | H-C+L2 |
|---|---|---|---|---|---|---|---|---|---|
| follow, 60 cm | 3/3 | 3/3 | 1/3 | 0/3 | 3/3 | 3/3 | 3/3 | 3/3 | 3/3 |
| opposing pair | 0/2 | 0/2 | 0/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 |
| crossing, same time | 2/2 | 0/2 | 2/2 | 1/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 |
| standing actor in the way | 0/1 | 0/1 | 0/1 | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 |
| overtaking (3 speeds, radii) | 0/3 | 0/3 | 2/3 | 1/3 | 2/3 | 2/3 | 2/3 | 0/3 | 2/3 |
| group crossing | 0/32 | 0/32 | 10/32 | 12/32 | 32/32 | 31/32 | 26/32 | 30/32 | 26/32 |
| U-trap | 0/1 | 0/1 | 0/1 | 0/1 | 0/1 | 0/1 | 1/1 | 0/1 | 1/1 |
| cluster | 0/1 | 0/1 | 0/1 | 1/1 | 0/1 | 0/1 | 0/1 | 0/1 | 1/1 |
| wall corner, waypoint stood on | 0/1 | 0/1 | 0/1 | 0/1 | 0/1 | 0/1 | 1/1 | 0/1 | 1/1 |
| door 90 cm, one way | 4/8 | 4/8 | 0/8 | 1/8 | 3/8 | 3/8 | 2/8 | 3/8 | 3/8 |
| door 180 cm, one way | 6/8 | 6/8 | 2/8 | 2/8 | 8/8 | 5/8 | 8/8 | 8/8 | 8/8 |
| doors, two way | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 |
| connection, two actors | 2/2 | 2/2 | 0/2 | 0/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 |

`B2+` is B2 with side preference, heading continuity and no retreat. Occupied goal: nobody arrives, as expected.

## By mechanism

- **A, direct.** Never gets past anything stationary and never leaves a head-on stop. Behind a slower leader it stops and
  starts (8.1 s waiting; B1 0 s).
- **B1, speed only.** Calm queues and no oscillation, but head-on pairs and simultaneous crossings become permanent
  waits. The leader-aware and 0.25 s headway variants do not change that. Useful as an opt-in queueing behaviour.
- **B2, separation.** Oscillates: 3,000–4,000 reversals in two-way doors and group crossing. Two actors bound for one
  connection entry hold each other off it (0/2). Side preference is what breaks the head-on pair; continuity or
  no-retreat alone do not. Poor default.
- **C, sampling.** 132/144 and 119/144 (reversed order) in mixed streams, 32/32 in group crossing. Sensitive to cadence:
  following at 60 cm drops to 1/3 at 20 and 30 Hz with 71–155 reversals. Prediction (`C-predict`) was not an improvement.
- **L1, geometric.** Cheap way round an isolated body. Cannot wrap a wall corner or a cluster. In crowds most searches
  fail (focused fixtures: 4,061 of 4,305).
- **L2, grid A*.** Leaves the U-trap with a 600 or 800 cm window and a 1,500 expansion budget; fails with 400 cm or 300.
  It fails the cluster in every setting tried, because this implementation rejoins only at a free point on the straight
  way (or the route) inside the window, and the actor then waits where the obstruction was first seen. That is a limit
  of this rejoin rule, not shown to be one of grid A*. Cell size 20 or 30 cm made no difference to arrivals (sweep budget 6,000); 15 cm
  found a way in the trap but the actor did not arrive.
- **Hybrids.** H-C+L2 adds the trap, cluster and corner to what C does, but loses on group crossing (26/32 against
  32/32). H-A+L2 also passes the trap, cluster and corner, and 5/8 and 8/8 in the one-way doors, but 0/3 overtaking: it
  keeps A's stop-and-start behind slower actors. H-B1+L1 is poor: B1 stops at contact, where the geometric candidates
  often do not fit (22/144 in mixed streams). Delay 0.3 or 1.0 s changed only arrival time on the single blocker.

## Mixed populations

Three seeds summed, 48 movers each in two streams among three standing actors, 40 s.

| Population | Arrived | By policy |
|---|---|---|
| all A / all B1 | 0/144 | |
| all B2+ | 82/144 | |
| all C | 132/144 | |
| all H-B1+L1 | 22/144 | |
| A/B1 half each | 0/144 | |
| A/C half each | 48/144 | C 46/70, A 2/74 |
| C 10%, A 90% | 4/144 | C 4/17, A 0/127 |
| H-B1+L1 10%, A 90% | 2/144 | H 2/17, A 0/127 |
| A, B2+, C, L2, H-B1+L1 | 60/144 | C 26/28, H 12/29, L2 9/30, B2+ 9/26, A 4/31 |

Reversed creation order gives the same picture. H-C+L2 was not part of the mixed populations.

## Hard collision and soft avoidance

- Hard off: direct walkers pass everything in the mask fixtures. Every jam here is a consequence of hard collision.
- Hard on, soft off: each strategy behaves as A.
- One side hard is enough to keep a pair apart (the F1 OR rule).
- Soft avoidance by only one of an opposing pair: C still passes; B2+ does not when hard collision is on.
- Soft only, in the two-way door: C and B2+ can do **worse** than direct walking (C 0/16 with avoidance, 16/16 without).

## Cadence

Over 5, 10, 20 and 30 Hz, A and B1 outcomes are stable. B2+, C and L2 are not: B2+ passes the opposing pair at 10 and
20 Hz only; C oscillates in the trap and in following at 20 and 30 Hz; L2 overtakes 2/3 at 5 and 10 Hz and 1/3 at 20 and
30 Hz. Any production choice needs its acceptance stated per cadence, or decisions on a semantic interval of their own.

## Cost

Indicative only, on a shared laptop (i7-8650U). `sp2-cost` times three windows of 50 ticks after 100 warm-up ticks.
Free-flowing crowds compare best, because in opposing crowds policies end in different states.

| ms per tick, 90 cm spacing | 128 one way | 512 one way | 1024 one way | 1024 opposing |
|---|---|---|---|---|
| F1 / A | 0.29 / 0.31 | 1.4 / 1.4 | 2.8 / 2.9 | 3.7 / 3.9 |
| B1 / B2+ | 0.48 / 0.39 | 2.1 / 2.0 | 4.1 / 4.2 | 4.6 / 6.1 |
| C | 0.86 | 3.9 | 8.7 | 12 |
| L1 / L2 | 0.91 / 1.08 | 4.4 / 6.1 | 11 / 17 | 18 / 21 |
| H-B1+L1 / H-C+L2 | 0.76 / 1.03 | 3.5 / 5.0 | 7.2 / 11 | 30 / 50 |

- **Allocation.** No gen0 collection in any window. F1, A, B1 and B2+ allocate 0 B per warmed tick apart from a first
  window below 100 B. Detour policies allocate as per-actor path lists and shared buffers grow: at most 2 kB per tick,
  with at most 92 kB retained growth. The grid is 961 cells, shared. A production design should bound path storage.
- **BenchmarkDotNet** (128 actors, 20 ticks, short job) agrees on order of magnitude but its error bars are too wide
  (up to ten times the mean for F1) to rank anything. A first version timed an idle world, because the walkers arrived
  during the run; those numbers were discarded.
- Route plans: C and B2 replan about once more per mover in the focused fixtures (231–240 plans for 113 movers, against
  113), because they step out of sight of a waypoint. Leg refinements were not counted.

## What a production seam (N03) would need

1. **Route look-ahead.** The current waypoint can be 5 cm ahead while the obstruction is past it. Four following
   waypoints were too few at a wall corner; the experiment passes 16. A better interface would hand out the route as a
   polyline by distance.
2. **Accepted progress, not attempted.** Strategy memory advances only when the movement batch itself commits. A batch
   staged inside a larger operation publishes nothing, even if that operation later commits.
3. **Neighbour accepted velocity** (needed by B1 lead-aware and C predict, though neither variant paid off).
4. **Walker-relative tie breaks.** With ties in world order, opposing actors both chose the same side and oscillated (L2),
   and a floating-point difference did the same for L1. Observed during development, fixed before the published runs.
5. **Detour memory is history, not derivable.** After L2 → A → L2 in the U-trap, the search from the pose part way round
   failed 52 times of 53 and the actor waited. A switch or save/load must decide whether that memory survives.
6. **Stood-on waypoints and goals** need a policy: rejoin past them, wait, or report.
7. Policy assignment here is game-side and outside simulation state, so it does not roll back.

## Limitations

- The mechanisms were debugged against these same fixtures, so results are optimistic for them. No held-out set exists.
- Narrow doors are chaotic: changing the route look-ahead from 4 to 16 points during development moved L2 in the
  one-way 90 cm door from 8/8 to 2/8. Do not read single door numbers as rankings.
- No study run started with overlapping actors, so non-deepening of overlap rests on F1's own tests.
- The oracle covers hard pairs; passive bodies are sampled, not solved exactly.
- A local step that reaches its point early stands for the rest of the tick.
- Traces record goals and detour waypoints, not the structural route waypoint.
- Passive neighbours are seen as enclosing circles when gathering, then measured against their real map.
- A strategy's clearance queries take the navigation lock per segment.
- Linux was not run. No human has reviewed the replay for movement quality.

## Recommendation for the planner

| Mechanism | Suggestion |
|---|---|
| Seam: per-actor policy, speed share or local point, accepted-progress callback, route look-ahead | Support |
| C, directional sampling | Candidate general steering; first settle cadence sensitivity |
| L2 behind an explicit hybrid (H-C+L2) | Game-author option; needs a better rejoin rule and a cost bound under density |
| B1 | Game-author option for queues |
| L1 | Cheap option for sparse blockers only |
| B2, H-B1+L1 | Do not take forward as they are |
| Two-way doorways | Needs coordination or a change to physical refusal; outside local steering |

Durable test candidates: the seam with no strategy equals F1 byte for byte; a strategy heading into an actor or a wall
is refused; a rejected batch leaves strategy progress; switching, cancelling and replacing keep or clear the right
things; an opposing pair passes under walker-relative ties; a stood-on route waypoint is rejoined past.

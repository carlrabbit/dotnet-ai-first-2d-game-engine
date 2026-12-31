# M069 navigation scratchpad — findings

The harness targets the engine as it was then: build it at `06e1e74`, not against the delivered
[M069-F1](../../../docs/milestones/MILESTONE-069-F1-navigation-foundation.md) API.

Exploratory research for the M069 planner. It is not production code, not a durable test and not evidence for any
M069 acceptance obligation.

- Engine measured: `a4046bad5df064f47342a96c315f99e321d99bf0` (no `src/` or `tests/` change since).
- Harness that produced the published evidence: `06e1e74`.
- Host: one shared Windows 11 developer machine, SDK 10.0.404, .NET 10. Timings are indicative only.
- Review package: `<GamesRoot>/Review/Engine/M069/navigation-scratchpad` (`manifest.json` lists digests;
  `replay-simulate.html` and `replay-guidance.html` are self contained).

## Commands (from `engine/`)

```powershell
dotnet build -c Release scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj
dotnet run -c Release --project scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj -- simulate --out ../artifacts/scratchpads/m069 --sha (git rev-parse HEAD)
dotnet run -c Release --project scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj -- guidance --out ../artifacts/scratchpads/m069 --sha (git rev-parse HEAD)
dotnet run -c Release --project scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj -- scale --out ../artifacts/scratchpads/m069 --sha (git rev-parse HEAD)
dotnet run -c Release --project scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj -- bench --filter '*' --job short --artifacts ../artifacts/scratchpads/m069/bdn
```

The baseline was also checked with `dotnet test -c Release --project tests/Engine.Navigation.Tests/Engine.Navigation.Tests.csproj`
(156 of 156 passed).

## What is real and what is substituted

| Part | Status |
|---|---|
| Baseline movement, routing, structural clearance, material estimator, arrival | **Real** engine through `NavWorld` / `MovementService` |
| Conservative resolver in the harness | Reproduction. Matches the real engine exactly (0 cm) in 56 of 56 comparisons: 14 scenarios, hard collision on/off, both ID orders. Direct locomotion, circle bodies only |
| Aligned resolvers, locomotion A and B, sliding | **Detached** substitutes |
| Broad phase | Own sparse cell index, not `SpatialIndex` |
| Clearance in the detached simulation | Real `IsClear` where a room has walls; a rectangle test in open rooms (agreed on 80,000 random segments) |
| Guidance | Real `Find` waypoints; refresh and destination areas are detached |

The oracle is an all-pairs quadratic-root check of every selected trajectory and shares no code with the resolver.

## Correctness findings (engine or rule level)

1. **`Journey.EstimateRoute` is materially wrong across material boundaries.** It takes one material sample at
   the midpoint of each whole route segment. Real movement and a 25 cm integration agree exactly; the estimate does not.

   | 30 m straight route at 2 m/s, mud at half speed | Real | Estimate |
   |---|---|---|
   | 10 m plain then 20 m mud (E08) | 25 s | 30 s |
   | 4 m mud under the midpoint only | 17 s | 30 s |
   | 13 m mud that the midpoint misses | 21.5 s | 15 s |
   | no mud | 15 s | 15 s |

2. **A sub-centimetre rounding sliver can wedge an actor.** The next path starts at the rounded pose and goes back
   to a fractional waypoint. In `E04-doorway-90-one-way` a 0.39 cm detour turned 60.21 cm of separation into
   59.88 cm, and the whole step was refused while the neighbour stayed. Found because the reproduction diverged
   until it followed the same rule. Any time-aligned design needs a stated rule for this.
3. **Unknown connection duration discards the whole estimate.** A found 3-waypoint route through stairs returns
   `Unknown`, length 0. This confirms N06's concern.
4. **The draft's "either policy protects a pair, including stationary participants" changes current behaviour.**
   The real engine lets a mover that ignores others pass through a wary holder and a wary resting actor. The durable
   test `CollisionTests.A_resting_actor_obstructs_only_those_whose_policy_names_it` asserts the directed rule for a
   resting actor. In random asymmetric populations the current rule produced about 7,000 pair-ticks of overlap when
   judged by the draft rule, and none with symmetric policies. **Planner decision needed.**
5. **Following is over-refused, as the draft predicted.** In the 60 cm / 20 cm case the real engine moves only the
   leader, in either creation order. Time-aligned resolution moves both.

## S1 — time-aligned resolution (SP-02)

- Stop-the-whole-proposal with a worklist recheck: **0 oracle violations** across scenarios, parameter and cadence
  sweeps, 200 random cases × 20 ticks × 4 overlap/asymmetry combinations, and scaling up to 1024 actors.
- It recovers initial overlap without deepening, keeps asymmetric pairs safe under the either-policy rule,
  stops a 32-long queue behind a static body with 32 restrictions, and banks no blocked distance.
- **Prefix clipping is not recommended.** Cutting to contact wedged a perpendicular crossing that stop-whole
  resolved at 10 Hz, and bought no real doorway progress. AC-18's "safe stopping" is sufficient.
- **Victim choice.** "Stop whoever is closing" and the draft's "higher ID first" are both safe. Outcomes were equal
  in the scenarios except one-way 90 cm doorway (3 vs 2 of 8 arrivals). In random populations closing-first
  travelled 8–18% further. Either is defensible.
- **Local sliding is a trap if added naively.** A slid motion leaves the proposal's swept bounds, so pairs are never
  formed: the oracle found 273–423 violations. With candidate reach widened to every direction it is safe, and lets
  A pass the perpendicular crossing at 10–30 Hz. It does not open any doorway, does not resolve the fast crossing
  at 10 Hz, and jitters (746 reversals in one case). Not justified as a default.

## S2 — A (direct) against B (separation plus gap speed) (SP-03)

Same guidance, resolver (stop-whole) and seeds. 128 actors, 50 s, seeds 47–49:

| Mean travel per actor | A | B | B no-retreat |
|---|---|---|---|
| sparse, 4 m²/actor (cm/s) | 51–53 | 144–154 | 109–117 |
| dense, 1 m²/actor (cm/s) | 8–9 | 53–55 | 24–25 |

Actors give up after 2 s without movement and take a new destination, so this measures sustained traffic, not
completion of fixed tasks.

B is clearly better in open mixed traffic. It is **not** uniformly better:

- **Head-on (E02): unmodified B stands still.** No gap, weight or headway variant passes. A 0.5 passing-side bias
  passes (2 of 2 in 3.2 s).
- **Doorways: unmodified B jitters every tick.** Speed control looks only forward, so when separation outweighs the
  goal the actor retreats at full speed and is pulled back. Sixteen actors travelled about 1 km in 60 s with 5,644
  reversals, and the count grows with tick rate. A single B actor passes normally.
- **Withholding the backward component** ("no-retreat") removes the jitter but loses progress: see the table, a new
  stall at the perpendicular crossing at 10 Hz, and 2 of 8 through the 180 cm one-way door.
- **Heading continuity damps the jitter without blocking retreat.** At 0.5 it cut two-way doorway reversals from
  5,644 to 244 (90 cm) and 4,684 to 136 (180 cm), and with side bias to 66 and 80. It still passes nobody there, and
  alone it lowered the one-way 180 cm result from 4 to 2 of 8.
- **One-way 180 cm door:** A 6 of 8, B 4 of 8, B with bias and continuity 6 of 8 (17 s).
- **Following:** B opens a start wave and travels less than A. With a delayed follower 1 of 3 arrive, against 3 of 3
  for A.
- The draft's starting values (120 cm, 0.8, 0.5 s) are reasonable; no single-parameter change fixes the cases above.

**Independent policies.** Soft-only A passes through everything. Soft-only B can still stall by choice (head-on,
permanent blocker, two-way doorways), and does not guarantee separation in mixed populations. Mixed A/B works but A
ignores B's concessions. Hard collision off with avoidance on is therefore a distinct, legitimate configuration.

**Legitimate outcomes, not failures:** no variant passes a 90 cm two-way doorway, and nothing passes either two-way
doorway with hard collision. Both directions are routed along the same corner line and meet head on.

## S3 — cadence (SP-04)

- Unobstructed travel is identical at 5/10/20/30 Hz (14.0 s; the real 30 Hz run uses 33 ms and shows 14.025 s).
  No tunnelling in the fast crossing, no displacement banked while blocked.
- **Behaviour at contact depends on cadence.** The **real engine** resolves the perpendicular crossing at 5 and
  10 Hz and **deadlocks it permanently at 20 and 30 Hz**: finer steps approach closer, until both straight paths are
  closing. Time-aligned stopping shows the same class of outcome. It is safe, but actors can stay stuck forever.
- No candidate is better on this evidence. Keep the interval configurable; 10 Hz remains a reasonable start.

## S4 — scale, allocation, retention (SP-04)

200 warmup and 300 measured ticks; BenchmarkDotNet short job at 512.

| 1024 actors, detached, ms/tick | sparse | dense |
|---|---|---|
| Conservative reproduction, A | 0.81 | 0.70 |
| Aligned stop, A | 0.91 | 1.00 |
| Aligned stop, B | 3.6 | 4.4 |

| BDN, 512 actors, µs/tick | sparse | dense |
|---|---|---|
| Conservative, A | 390 | 337 |
| Aligned stop, A | 568 | 646 |
| Aligned stop, B | 1589 | 2235 |

- Detached warmed ticks allocate nothing (BDN reports none for all eight cases). Longer runs show only occasional
  buffer doubling; capacities are bounded by the peak pair count. Retained managed memory at 1024 is about 0.75 MB.
- B costs neighbour observations: about 78 per actor per tick in the dense 1024 case. Aligned A dense 1024 does about
  3,400 pair checks, 1,000 conflicts and up to 1,005 restrictions in one tick, so the worst case is one per actor.
- **Real engine warmed movement allocates after new destinations.** With none issued every tick is 0 B, even mostly
  blocked. With them, some ticks allocate blocks of about 15 KB, averaging 0–1.3 KB (sparse) and 2–4.9 KB (dense)
  per tick. The structure responsible was **not isolated**; it should be before the AC-15 budget is set.
- Real engine with A and hard collision is mostly blocked under this traffic: 67–82% of actor-ticks sparse, 97–98% dense.
  Its 2.2–2.6 ms/tick at 1024 includes routing and is not comparable with the detached timings.

## S5 — destinations, guidance, estimates (SP-05)

- **Exact point occupied:** the real engine stays `Blocked/Obstructed`, as expected.
- **Area descriptor (detached selection, real routes and movement):** free and moved targets arrive. Gone target,
  unreachable and fully occupied stay distinguishable. A 40 cm sampling grid reported "occupied" where a 2 cm grid
  found a free point, so **finite sampling must not decide unreachability or occupancy**.
- **Choosing a free terminal is not enough.** In two cases the chosen point was free but the structural route passed
  through standing bodies, and the real engine blocked. Local guidance has to go around them, or the outcome is a
  truthful local blockage.
- **Waypoint refresh:** after displacement past an interior wall, stale waypoints clipped 94 times and never arrived;
  one refresh when the next waypoint was not clear arrived. No mesh change.

## Recommendations for production

1. Time-aligned circle sweeps, monotonic stop-whole restriction, recheck of affected pairs. Keep candidate bounds a
   superset of every motion a restriction may produce.
2. Do not add clipping or sliding by default.
3. Decide the either-policy rule (finding 4) and the rounding rule (finding 2) before readiness.
4. Ship A and B as agreed, but revisit B's definition: it needs a passing-side bias, and its retreat behaviour needs a
   complete answer: no-retreat and heading continuity each damp the jitter but cost progress somewhere. Side bias
   with continuity was the best combination measured. This is the main open question of the investigation.
5. Share one bounded-step material integration between movement and estimation.
6. Do not promise that safe stopping resolves itself. Contact deadlocks occur with two actors in open ground, so the
   authored waiting tolerance and truthful blocked outcome (N05) matter.

## Proposed durable tests

- Following case moves both actors, in both ID orders.
- Same-time versus different-time crossing within one tick.
- Independent swept-distance oracle over seeded random populations, including asymmetric and overlapping ones.
- A restriction chain behind a static body; no banked distance after unblocking.
- The either-policy outcome, whichever is decided.
- The rounding-sliver configuration.
- Estimate equals executed duration for the three material layouts.
- Warmed movement allocation **with** new destinations being issued.

## Limits and unresolved risks

- No production code; aligned resolution and B have not run inside the engine (ownership, journal, rollback,
  connections and activities are untested with them).
- Circles only. Mask bodies were exercised in the real baseline; the detached simulation approximates them.
- One machine, short benchmark job with wide error bars; no Linux.
- Parameters were varied one at a time (plus three combined variants). ORCA and sampling strategies were not built;
  whether B's doorway behaviour is a "consequential deficiency" that justifies them is a planner question.
- The waiting metric counts only ticks without movement or fraction, so a creeping actor is not counted as waiting.
- DES, region-aware production search and the settlement fixture were out of scope.

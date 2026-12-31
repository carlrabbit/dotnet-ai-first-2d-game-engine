# M069-SP3 — local navigation investigation, round 3

Exploratory results on `research/m069-local-navigation-sp3`. Nothing here selects a production algorithm or meets a
parent M069 acceptance criterion.

## Short answer

- **Keeping a maneuver until it is finished is what changed the picture.** Boundary following (W) and the improved local
  search (L2+) arrive far more often than anything in SP2: 124/132 and 122/132 on the focused fixtures, against 87/132
  for directional sampling (C) and 36/132 walking directly (A).
- **They also arrive on two-way doorways**, which nothing did in SP2 (W 14/16 and 15/16, L2+ 13/16 and 16/16). This is
  not good doorway behaviour: walkers take paths several times the direct distance (up to 6.6 and 6.9 times), W by
  wandering along the edges of the map.
- **Predicting the other's movement matters in crowds.** P arrives 230/288 in mixed streams; the same sampler treating
  everybody as standing arrives 178/288 (held-out seeds: 203 against 149). On the focused fixtures they are level.
- **Holding a passing side did not help** in any total.
- **The ORCA reference (D), with two adaptations, is competitive in crowds**: 251/288 in mixed streams, level with C
  (251) and close to W (257). It has no way out of concave obstacles. **Leader following (F) adds nothing to direct
  walking** in any total.
- **A few capable actors still do not rescue a direct majority.** With 10% P or D among direct walkers, the direct ones
  arrive 0/254 (development seeds) and at most 2/252 (held out).
- **An earlier D result was wrong.** A bug in my adaptation made D look poor (52/132); see "Order of work".
- **Physical authority held.** No violation in 1766 study runs; no F1 defect found.

## What was built

| Part | Where (`Sp3/` unless said) |
|---|---|
| P, D, W, F, held intentions | `Strategies3.cs`, `Geometry.cs` (contact time, half planes) |
| L2+ and the shared allowance | `Search3.cs` |
| Policies and their values | `Policies.cs` |
| Fixtures; held-out layouts and seeds | `Cases3.cs`, `HeldOut.cs` |
| Independent oracle and its analytic checks | `Oracle3.cs`, `Verify.cs` |
| Study, lifetime, cost, replay | `Study3.cs`, `Lifetime3.cs`, `Perf3.cs`, `../Sp2/Viewer.cs` |

The engine is unchanged from SP2: no source or test file under `engine/src` or `engine/tests` differs.

| Candidate | Values used |
|---|---|
| P | headings 0, ±15, ±30, ±60, ±90; full and half speed, current velocity, stop; horizon 0.6 s |
| D | 10 nearest, horizon 1.0 s, half the correction each, 2 cm radius margin, 1° tie break only when constrained |
| W | probe 40 cm or 1.5 steps; gives up after 20 m, 12 s, a return to its entry, or a moved anchor |
| F | leader strictly ahead within 3 m, heading dot > 0.7; dropped after 0.5 s stopped or 1 s without progress |
| I | the passing side held 100, 300 or 600 ms |
| L2+ | 6 m window, 20 cm cells, 1500 expansions; ends at a clear corridor 1 m nearer, else a partial way |

## Controls

- Unmodified-F1, unchanged seam with no strategy, and seam with all A: the same 24 fixtures × 2 orders are byte
  identical (sha256 `5930a659…136167f`), as in SP2.
- All 705 SP2 study runs rerun with identical arrivals, times, distances and waiting.
- The SP3 harness reproduces SP2's focused A, C, L2 and H-C+L2 (96 runs, no difference).

## Commands

From `engine/`, with `P=scratchpads/m069-navigation/M069.Navigation.Scratchpad.csproj` and
`O=../artifacts/m069-sp3`:

```
dotnet build -c Release Engine.slnx
dotnet test -c Release --project tests/Engine.Navigation.Tests/Engine.Navigation.Tests.csproj
dotnet build -c Release $P
dotnet run -c Release --no-build --project $P -- sp3-verify   --out $O/verify
dotnet run -c Release --no-build --project $P -- sp2-control  --out $O/control
dotnet run -c Release --no-build --project $P -- sp2-study    --out $O/sp2-rerun --sha <rev>
dotnet run -c Release --no-build --project $P -- sp3-tune     --out $O/tune
dotnet run -c Release --no-build --project $P -- sp3-study    --out $O/study --sha <rev>
dotnet run -c Release --no-build --project $P -- sp3-lifetime --out $O/lifetime
dotnet run -c Release --no-build --project $P -- sp3-cost     --out $O/cost --sha <rev>
dotnet run -c Release --no-build --project $P -- bench --filter '*Sp3Benchmarks*' --job short --artifacts $O/bdn
```

Study, cost and BenchmarkDotNet evidence are from `0769b9c`. Development seeds 47, 48, 49; held-out
61, 62, 63. Release build without warnings; all engine test projects pass (1002 tests, 190 navigation); 27 analytic
checks, 22 SP2 and 77 SP3 lifetime checks pass. Windows only.

## Order of work, and what changed after the freeze

1. Held-out layouts and seeds committed (`4972286`) before any strategy was run.
2. Development on focused fixtures and seeds 47–49 only; values frozen (`63e3a7a`) before the first held-out run.
3. After the freeze: a namespace alias in `HeldOut.cs` (no layout change); W's trace heading now applies on publication
   (all 1474 development runs identical); two crowd populations (P-snapshot, P-h1.2) added as comparisons after the
   held-out results had been seen. No value was changed.
4. Also after the held-out results: **a D bug was fixed** (`0769b9c`). D made its own wall check even when
   unconstrained, and stood where a whole-centimetre pose sat beside a corner. It now follows as A does. D's totals rose
   (focused 52 to 81, mixed 139 to 251), so D's figures below, held-out ones included, are not first-run results. The
   same check was probed in P on development data: its totals did not change.

## Focused fixtures (10 Hz; arrived / eligible)

| Fixture | A | C | L2 | H-C+L2 | P | D | W | F | C+I300 | P+I300 | L2+ | H-P+L2+ | H-W+L2+ |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| follow, 60 cm | 3/3 | 3/3 | 3/3 | 3/3 | 3/3 | 2/3 | 3/3 | 3/3 | 3/3 | 3/3 | 3/3 | 3/3 | 3/3 |
| slow leader | 3/3 | 3/3 | 2/3 | 3/3 | 2/3 | 3/3 | 2/3 | 3/3 | 3/3 | 2/3 | 3/3 | 2/3 | 2/3 |
| stopped leader | 0/2 | 2/2 | 0/2 | 2/2 | 2/2 | 1/2 | 1/2 | 0/2 | 2/2 | 1/2 | 2/2 | 2/2 | 1/2 |
| opposing pair | 0/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 | 0/2 | 2/2 | 2/2 | 2/2 | 2/2 | 2/2 |
| standing actor | 0/1 | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 | 0/1 | 1/1 | 1/1 | 1/1 | 1/1 | 1/1 |
| stop and go | 0/1 | 1/1 | 0/1 | 1/1 | 1/1 | 1/1 | 1/1 | 0/1 | 1/1 | 1/1 | 0/1 | 1/1 | 1/1 |
| overtaking | 0/3 | 2/3 | 2/3 | 2/3 | 2/3 | 2/3 | 2/3 | 0/3 | 2/3 | 2/3 | 2/3 | 2/3 | 2/3 |
| group crossing | 0/32 | 32/32 | 26/32 | 26/32 | 26/32 | 26/32 | 31/32 | 0/32 | 23/32 | 24/32 | 29/32 | 27/32 | 31/32 |
| transverse | 0/7 | 7/7 | 7/7 | 7/7 | 4/7 | 7/7 | 7/7 | 0/7 | 7/7 | 5/7 | 7/7 | 7/7 | 7/7 |
| U-trap | 0/1 | 0/1 | 1/1 | 1/1 | 0/1 | 0/1 | 1/1 | 0/1 | 0/1 | 0/1 | 1/1 | 1/1 | 1/1 |
| irregular U (both) | 0/2 | 0/2 | 0/2 | 2/2 | 0/2 | 0/2 | 2/2 | 0/2 | 0/2 | 0/2 | 2/2 | 2/2 | 2/2 |
| cluster | 0/1 | 0/1 | 0/1 | 1/1 | 0/1 | 0/1 | 1/1 | 0/1 | 0/1 | 0/1 | 1/1 | 1/1 | 1/1 |
| wall corner | 0/1 | 0/1 | 1/1 | 1/1 | 0/1 | 0/1 | 1/1 | 0/1 | 0/1 | 0/1 | 1/1 | 0/1 | 1/1 |
| door 90, one way | 4/8 | 3/8 | 2/8 | 3/8 | 0/8 | 2/8 | 8/8 | 4/8 | 2/8 | 0/8 | 8/8 | 8/8 | 8/8 |
| door 90, two way | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 14/16 | 0/16 | 0/16 | 0/16 | 13/16 | 10/16 | 14/16 |
| door 180, two way | 0/16 | 0/16 | 0/16 | 0/16 | 0/16 | 4/16 | 15/16 | 0/16 | 0/16 | 0/16 | 16/16 | 16/16 | 16/16 |

Nobody arrives on an occupied goal, as expected. The other fixtures are in `summaries.jsonl`.

## Totals

| Set | A | C | H-C+L2 | P | D | W | F | L2+ | H-P+L2+ | H-W+L2+ |
|---|---|---|---|---|---|---|---|---|---|---|
| focused (132) | 36 | 87 | 87 | 74 | 81 | 124 | 34 | 122 | 116 | 125 |
| reversed subset (75) | 2 | 39 | 38 | 33 | 38 | 68 | 2 | 57 | 57 | 68 |
| held-out layouts, both orders (60) | 10 | 53 | 57 | 47 | 56 | 59 | 14 | 54 | 57 | 59 |
| mixed streams 47–49, both orders (288) | 0 | 251 | 274 | 230 | 251 | 257 | 0 | – | 261 | – |
| held-out streams 61–63, both orders (288) | 0 | 250 | 268 | 203 | 252 | 253 | 0 | – | 261 | – |

## By mechanism

- **W, boundary following.** Best arrivals nearly everywhere, including the lopsided held-out hook that L2+ misses.
  The price: many abandoned traces (1152 of 1368 maneuvers on the focused fixtures), 825 reversals, long excursions, and
  loss of overtaking at 30 Hz (0/3). Its arrivals in enclosed or bounded worlds depend on the world having edges to
  follow. No convergence guarantee with moving obstacles.
- **L2+, partial search.** Several acceptable ends and a partial way make the search almost never fail (13 of 2110
  against 3638 of 4210 for L2), and it works with a 4 m window where L2 fails. Fails the held-out hook and the
  stop-and-go fixture.
- **P.** Fewer waits and refusals than walking directly, few side flips; no way out of concave obstacles. Horizon
  0.3 s is worse; 1.2 s is level on fixtures and better on held-out streams (232 against 203).
- **D.** In its plain form an exactly head-on pair only brakes, and whole-centimetre poses turn grazing solutions into
  refusals. A walker-relative 1° tie break and a 2 cm margin take it from 55 to 81 of 132 (tie break alone 70, margin
  alone 63). Strong in crowds; no way round the trap, cluster, corner or narrow two-way door. Many updates have no
  velocity satisfying all constraints (1782 on the focused fixtures). Taking the whole correction for unmoving peers
  made little difference (84 against 81; mixed 257 against 251). This is an adaptation with no wall half planes and
  whole-step refusal underneath, so ORCA's published guarantees do not apply.
- **F.** Keeps a file together (stream 4/4) but has no way past anything stationary or head-on; without a leader it is A.
  Pure alignment is the same.
- **Held intention (I).** C+I300 is below C (77 against 87), P+I300 about level with P. It did not remove C's cadence
  oscillation. At 10 Hz a 100 ms hold is the same as none.

## Heterogeneous populations

Development and held-out streams agree. Arrived by policy, both orders, held-out seeds in brackets:

| Population | Capable | A |
|---|---|---|
| half P, half A | 75/140 (60/140) | 4/148 (8/148) |
| half D, half A | 69/140 (69/140) | 4/148 (8/148) |
| 10% P | 7/34 (16/36) | 0/254 (2/252) |
| 10% D | 8/34 (10/36) | 0/254 (2/252) |

In the eight-policy mixture, H-C+L2 arrives 29/30 (36/36), C 35/40 (35/40), W 28/34 (31/36), H-P+L2+ 29/30 (34/36),
P 33/42 (26/38), D 27/36 (27/34), A 11/42 (10/38), F 8/34 (2/30).

## Hard collision and soft avoidance

With hard collision off and soft avoidance off, everybody arrives. With hard on and soft off, everybody behaves as A.
Soft only, W and F arrive 26/26, C 7/26, P 8/26 and D 12/26: predictive and sampling avoidance can do much worse than
walking through each other when nothing forces them apart.

## Cadence (10 / 20 / 30 Hz)

- W and L2+ stay successful on the trap and two-way door at all three; W loses overtaking (2/3, 1/3, 0/3).
- C and C+I drop from 3/3 to 1/3 in close following, with up to 155 reversals. P loses one there.
- P loses an overtaking arrival at 30 Hz, and D its 4/16 on the two-way door at 20 and 30 Hz. A hold of 100 to 600 ms
  did not fix the close-following cases.

## Search allowance

One search per update for everyone (against up to 32 unlimited) kept arrivals close on the small runs (streams-47:
46/48 to 41/48, mean journey 13 s to 23 s; 90 cm two-way door 13/16 to 16/16). Four per update cost little. An allowance
of 3000 expansions rarely bound. `Exhausted` (ran out of budget) and `Enclosed` (nothing to gain in the window) are
counted apart; neither means the destination is unreachable.

## Cost

Indicative only, shared laptop (i7-8650U). Three windows of 10 s after 10 s of warm-up; goals are 60 s away, so nobody
has arrived. Opposing crowds end in different states per policy, and A and F1 are jammed (no progress) there.

| ms per tick, 90 cm | 128 one way | 512 one way | 1024 one way | 1024 opposing |
|---|---|---|---|---|
| F1 / A | 0.28 / 0.29 | 1.3 / 1.4 | 2.8 / 3.0 | 3.9 / 4.1 |
| C / P | 0.73 / 0.71 | 3.8 / 4.0 | 8.2 / 9.1 | 11 / 31 |
| D / W | 0.98 / 0.70 | 7.1 / 2.9 | 17 / 6.4 | 29 / 13 |
| F | 0.89 | 4.4 | 9.8 | 13 |
| L2 / L2+ | 0.93 / 1.04 | 5.6 / 6.4 | 13 / 18 | 21 / 45 |
| L2+ with allowance | 1.07 | 4.4 | 9.0 | 16 |
| H-C+L2 / H-P+L2+ | 0.98 / 1.21 | 4.7 / 7.1 | 10 / 16 | 47 / 58 |

The allowance (16 searches and 8000 expansions per update) cut L2+ at 1024 opposing from 45 to 16 ms, deferring
262,859 requests over 300 ticks; progress was not worse (12 against 8.5 cm/s, both nearly jammed).

- **Allocation.** No collection of any generation in a measured window. F1, A and most free-flowing cases allocate 0 B
  per tick; the largest figure is 1.4 kB per tick, from per-actor path lists and shared buffers growing. Retained growth
  at most 142 kB. Zero allocation is not demonstrated for the search policies.
- **BenchmarkDotNet** (128 actors, 20 ticks, short job) allocates nothing except 8–169 B for D, L2+ and H-P+L2+. Its
  error bars are too wide to rank by time.
- Route-leg refinements are not counted; route plans are.

## Lifetime and rollback

Switching, cancelling, replacing and retiring while a trace, detour, held side or leader is in hand behave, as do
connections (F cannot pass a standing actor, by design).

A rejected composed batch leaves pose, mover and accepted progress. The check found that W rotated its trace heading in
such a batch; this is fixed. **Still true:** choices made at decision time (entering or leaving a trace, choosing a
leader or a side, a search result, its place in the queue) are written when decided, so a rejected batch could create
them. Observed cases did not change, but nothing prevents it. A production seam needs pending-then-commit state (R05),
and policy assignment is still outside simulation state.

## Limitations

- Point guidance only: N01/N02 areas and portals are not implemented, so every doorway result is conditional.
- W and L2+ were developed against fixtures resembling the held-out ones; five held-out layouts and three seeds are a
  small test.
- Open, bounded worlds. No large map, dead end corridor or unreachable-in-practice goal at scale.
- The oracle covers hard pairs; passive bodies are the 40 cm square of the fixtures. Over 154 million pair ticks it saw
  no zero-duration displacement and no initial overlap, so those paths are verified only by the analytic checks. Pairs
  farther apart than 6 m per second of window are not examined.
- D has no wall constraints; P's passive neighbours are enclosing circles.
- No person has judged the movement; several successful runs look implausible (see the two-way door replays).
- Elastic paths (E) were not done. Linux was not run.

## Recommendations by reusable mechanism

| Mechanism | Suggestion |
|---|---|
| Candidate-relative time to contact | Keep in any sampling strategy |
| Partial, multi-ended local search with retry and a shared allowance | Carry forward; the allowance should be part of the design |
| Kept-side boundary following | Carry forward as a game-author option; needs a bound on excursion before it is usable |
| Directional sampling (C) | Still a sound cheap baseline; cadence sensitivity unresolved |
| Reciprocal half planes (D) | Worth carrying as a crowd option beside C; needs wall constraints and a principled margin |
| Held passing side, leader following | Do not take forward as they are |
| Two-way doorways | Further work on area or portal guidance (N01/N02) before judging local rules |
| Production seam | Needs pending-then-commit strategy memory and route look-ahead |

Before production: one more round on bounded excursion (how far a detour may go before giving up) and on doorways with
area guidance. No single winner.

Candidate durable tests: the seam with no strategy equals F1 byte for byte; a rogue strategy is refused; a rejected
batch leaves every piece of strategy memory; a switch or cancel drops the maneuver; the contact-time and timed-path
cases in `Verify.cs`; an opposing pair passes under walker-relative ties.

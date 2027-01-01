# Research — M073-SP1: feasibility of atomic dirty capture

Status: current. Planner and owner review pending. Research only: nothing here is a project requirement.

Last verified: 2027-01-02, engine revision `4d49d0344ebf3211abc8c036564eb4bd12966e63` (PR 51).

Related authority: `docs/greenfield/persistence.md` (the M073 contract under reconsideration), `docs/greenfield/performance.md`.

## Question

What does it cost to copy all changed logical records at a settled instant, compared with the simulation work that
changed them? Can a sustainable simulation workload still make that copy excessively expensive?

## Bottom line

- **One step, one capture: cheap in relative terms, not free.** Capture costs about 0.1 to 0.5 times the cheapest
  engine mutation that dirtied the records. It reached 0.67 times against parallel bulk mutation, and 1.0 times
  against bulk mutation of a fragmented store.
- **Absolute cost follows the number of dirty records.** Component records on this machine: 0.05 to 1 ms for
  10,000, 0.7 to 5 ms for 100,000, and 7 to 80 ms for 1,000,000. The ends of each range are small records in a
  freshly built store and large ones in a fragmented or sparsely dirtied one. Long sequences cost more.
- **Yes, a sustainable workload can produce an expensive capture.** Capture is bounded by the dirty set accumulated
  since the last capture, not by the work of one step. 10,000 targeted writes per step among 1,000,000 records is a
  1.8 ms step. Capturing every 100th step cost 15 ms, 8 times that step, on an ordered store, and an estimated
  50 ms on a fragmented one.
- **Atomic capture looks viable up to about 10^5 dirty records per capture** on this class of hardware, and
  problematic around 10^6. Whether 10^6 must be supported is a product decision that this research does not make.

## What was built

`Engine.Simulation` is compiled from its own sources, unchanged, except `Persisting.cs`. Its replacement,
`Engine/Persisting.Tracked.cs`, routes `Store.MarkChanged(key)`, which every mutation path already calls, to a per
key tracker instead of M073's block flags. The difference is in `results/persisting-override.diff`. Nothing under
`engine/src` changed, and the block tracker is not used or measured.

- **Tracker** (`Engine/Tracking.cs`), two variants: **Flags**, one byte per key, which capture scans with vector
  instructions (cost O(capacity + dirty), ascending key order); **List**, the same flags plus an appended list of
  dirty keys (O(dirty), mutation order, one shared interlocked counter).
- **Capture:** inside `SimulationCoordinator.Persist`, the boundary M073 uses. It discovers, copies and empties the
  dirty set into a reusable buffer. Component record: key, generation, kind (9 bytes) and value. Dense: key and
  value. Sequence: key, generation, kind, count (13 bytes) and all items. A removed record is a header only.
- **Mutations:** through the coordinator and operations with declared access: single `Set` calls, the same inside
  one atomic scope, bulk `Update`, partitioned `Update` in a parallel batch, periodic fixed steps, destroy and
  create. Every mutation increments a field, so it changes state.
- **Verification** (`verify`): a shadow copy updated only from captures equals the authoritative stores after
  random set, no-change, revert, add, remove, destroy, create, capacity growth and rejected scopes, for component,
  dense and sequence stores and both trackers. One record per key per capture. 1.1 million checks pass.
- **Measurement:** a phase harness (`Study.cs`) times mutation and capture separately with the three tracking
  variants interleaved, and keeps every sample (`results/study.jsonl`, tables in `results/study-tables.md`).
  BenchmarkDotNet suites (`Benchmarks.cs`, `results/bdn/results/`) cross-check it. Capture times agree where they
  overlap, for example 1,000,000 × 128 B all dirty: 19 to 21 ms in both.

## Findings

Unless said otherwise: observed, component store, random scattered keys, times are medians on a shared laptop.

### 1. Tracking overhead on mutation

- Rewriting an already dirty record costs one flag test. It is not separable from noise where keys are cache
  resident. In one BenchmarkDotNet case (10,000 sparse records among 1,000,000) it read 1.16 ms untracked, 1.36 List
  and 1.41 Flags, about 20 to 25 ns per write, probably the extra cache line; the error bars are wide.
- First mark, Flags: 0 to 4 ns per write up to 100,000 records, up to about 10 ns at 1,000,000.
- First mark, List: 5 to 10 ns per write, 20 to 120 ns where 1,000,000 records are written in random order.
- BenchmarkDotNet, 1,000,000 records, all written (no tracking → Flags → List): single writes 29.5 → 31.8 → 42.0 ms,
  bulk 22.7 → 23.9 → 30.1 ms, atomic 74.0 → 78.0 → 84.8 ms.
- **The List variant destroys parallel mutation.** 1,000,000 records in four partitions: 15.8 ms untracked, about
  16 ms with Flags, about 50 ms with List (the shared counter).
- No recurring managed allocation from tracking or warmed capture in any case (the atomic path at 1,000,000 shows
  3 to 4 B per operation in BenchmarkDotNet, with and without tracking).

### 2. One step: capture relative to the mutation that caused it

32 B records, all dirty, ordered store, Flags:

| records | single writes: mutate / capture | atomic | bulk |
|---|---|---|---|
| 10,000 | 0.47 / 0.11 ms (0.22×) | 0.76 / 0.12 (0.15×) | 0.33 / 0.11 (0.31×) |
| 100,000 | 4.9 / 1.3 ms (0.25×) | 8.7 / 1.3 (0.14×) | 3.4 / 1.2 (0.34×) |
| 1,000,000 | 42 / 11 ms (0.25×) | 72 / 10 (0.14×) | 28 / 11 (0.35×) |

- Across sizes and proportions the ratio stayed near 0.1 to 0.5 for targeted writes. The atomic path is lowest
  because its journal already copies every record once. The exception is a few writes into a very large store with
  Flags, where the scan dominates (up to 2×, below 0.15 ms).
- A bulk system that visits everything and changes little makes capture negligible (0.01×).
- Bulk over a claimed key range, the cheapest way to change records, gave up to 0.65×.
- Parallel bulk mutation, all 1,000,000 dirty: 15.8 ms step, 10.7 ms capture (0.67×). Capture is single threaded.

### 3. What the cost scales with

- **Dirty count and locality, hardly the population.** 10,000 dirty records cost about 0.1 ms in a 10,000 record
  store and 0.4 to 0.9 ms in a 1,000,000 record store (sparser keys, more cache misses).
- **Discovery with nothing dirty**, per store: Flags 0.6 µs (16k keys), 4.4 µs (131k), 45 µs (1M); List 0.14 µs,
  which is the coordinator boundary alone. The Flags scan matters only for very many large, idle stores.
- **Per record, high dirty proportion, ordered store:** component 7 to 8 ns (8 B), 10 to 13 ns (32 B), 19 to 20 ns
  (128 B); dense 3 to 6 ns. At 1% of 1,000,000: 35 to 110 ns.
- **Bytes:** payload plus 9 B per component record. At 8 B records the metadata (9 MB per million) exceeds the
  payload (8 MB).
- **Cold caches** (64 MB touched between step and capture): small dirty sets cost up to about 3 times more per record;
  large ones are unchanged.

### 4. Repeated writes coalesce

The same 1,000, 10,000 or 100,000 keys written 1, 4 or 16 times before one capture: capture time stays flat, so its
ratio falls from about 0.18× to 0.01×. Coalescing works. It helps only when writes repeat.

### 5. Accumulation over steps: the problem case

Periodic coordinator steps, each changing *other* random keys, then one capture. 1,000,000 records of 128 B, 1%
(10,000) written per step by single writes, step 1.8 ms:

| steps since last capture | records captured | MB | Flags | List |
|---|---|---|---|---|
| 1 | 10,000 | 1.4 | 0.49 ms | 0.39 ms |
| 10 | 95,610 | 13.1 | 4.5 ms (2.6× a step) | 7.4 ms (4×) |
| 100 | 634,317 | 86.9 | 15.3 ms (8×) | 53.6 ms (30×) |

- At 0.1% per step (0.30 ms step), 100 steps: Flags 5.0 ms (16×), List 10.7 ms (35×).
- With bulk steps (about 20 ms, the whole store visited) capture stayed below one step with Flags (at most 16 ms).
- The same keys every step: capture stays under 1 ms after 100 steps.
- Amortised over the interval, capture falls (Flags: 0.47× of a step at interval 1, 0.08× at interval 100). The
  spike grows. **Cadence trades total cost against worst pause.**
- The one-step row rewrites the same keys each time (warm), so compare ratios against the 100 step row.

List is worse here because mutation order is random in memory; Flags visits keys in ascending order.

### 6. A fragmented store is about four times worse

The fixtures create entities in order, so slot order equals key order and ascending-key capture reads memory
sequentially. A long-lived world with removals does not stay like that. After removing and re-adding every component
in random order, all 1,000,000 dirty:

| record | ordered store | fragmented store |
|---|---|---|
| 32 B | 11 ms | 52 ms |
| 128 B | 20 ms | 76 to 79 ms |

- At 100,000: 32 B 1.3 → 2.1 to 3.0 ms; 128 B 2.0 → 5.3 ms. At 10,000: no difference (fits the caches).
- After a bulk step, List appends in storage order, and captured the fragmented store in 22 ms (32 B) and 36 ms
  (128 B). This suggests that **capture in slot order** would recover much of the loss. It was not built or
  measured: it needs a separate pass for removed keys.
- The accumulation study was not repeated on a fragmented store. The 50 ms in the bottom line is an estimate:
  634,000 records × about 80 ns.

### 7. Sequences: the logical record is the whole sequence

- Changing one 8 byte element of a 512 element sequence captures 4,109 bytes.
- Per step the ratio stays below 1, because the engine's undo journal already copies the whole sequence on every
  change: 10,000 owners × 512, all changed: mutate 6.8 to 9.4 ms, capture 5.3 ms. BenchmarkDotNet: capture adds 65
  to 74% to the step (512 items), 5 to 13% (8 items).
- 100,000 × 64 all dirty: 6.9 to 7.5 ms for 52 MB.
- Accumulation adds up sequence bytes, not changed bytes. Long, rarely and slightly changed sequences are the worst
  fit for this record granularity.

### 8. Memory and buffer growth

| 1,000,000 records | 8 B | 32 B | 128 B |
|---|---|---|---|
| buffer used when all dirty | 17 MB | 41 MB | 137 MB |
| buffer held (doubling) | 34 MB | 67 MB | 268 MB |
| first capture into an empty buffer | 14 ms, 67 MB allocated | 24 ms, 134 MB | 72 ms, 537 MB |
| warmed capture, 0 B allocated | 7 ms | 10 ms | 20 ms |

- Tracker: Flags 1 B per key (1 MB per million), List 5 B per key.
- The buffer never shrinks. Asynchronous writing needs at least a second buffer while the first is being written
  (arithmetic, not measured): 274 MB of buffers even when sized exactly, against 203 MB of state at 128 B.
- Growth must not happen at the settled instant: preallocate.

## Is the problematic workload sustainable?

Mutation time is only the floor of a step: real gameplay also decides what to write. Judged on that floor, with a
60 Hz frame (16.7 ms) as orientation and **not** as a threshold:

| workload at 1,000,000 records | step | capture | sustainable simulation? |
|---|---|---|---|
| 10,000 targeted writes per step, captured every 100 steps | 1.8 ms | 15 ms ordered, ~50 ms fragmented (estimate) | **Yes**, and the capture is a stall |
| 1,000 targeted writes per step, captured every 100 steps | 0.3 ms | 5 ms ordered | Yes |
| 100,000 targeted single writes per step (32 and 128 B), captured every step | 9 to 14 ms | 4 to 8 ms | Marginal at 60 Hz: the step alone is most of a frame |
| all written every step | 22 to 170 ms | 7 to 80 ms | No at 60 Hz, whatever persistence does |

So the worst pauses do not require an unsustainable simulation. They require many records, a low write rate, distinct
keys and a long interval between captures, which is an ordinary shape for a large persistent world.

No current engine example comes near 10^6 records. At the order of 10^4 component records, capture is about 0.1 ms
when everything is dirty, and the concern does not arise.

## Challenges to the proposed architecture

1. **The synchronous cost has no bound from the step, only from the population.** Coalescing does not bound it.
   The only lever within atomic capture is cadence, and a shorter interval raises durable write volume (1.4 MB per
   step in the example above, about 80 MB/s at 60 steps per second). Inferred: if the writer cannot keep that up,
   the next capture waits and grows, up to the whole population. Writing was not measured.
2. **M073's bounded copy buffers do not carry over.** They rely on splitting a pass and holding the clock. Atomic
   capture must fit the whole dirty set in one go, so buffers must be sized for the worst case, twice for
   asynchronous writing, or a second mechanism is needed when it does not fit.
3. **"Logical record" and "cheap capture" conflict for long sequences.** Either accept whole-sequence records, or
   give them finer logical keys.
4. **Do not use an appended key list** as the tracker without solving its parallel contention and its capture order.
   A flag or bit per key was better wherever it mattered here; the list only wins at nearly idle large stores.
5. **Physical storage order is part of the cost.** Any estimate from freshly built worlds is optimistic by up to 4
   times at large sizes.

Options that a planner could weigh, none tested here: state a maximum dirty population per capture and preallocate
for it; capture often enough to stay under it; capture in slot order; split one atomic capture across threads
(probably limited by memory bandwidth). If 10^6 dirty records with a frame-sized pause budget is a requirement,
these results do not show that atomic capture meets it, and the consistency mechanism should be reopened.
Copy-on-write was neither built nor assessed, as it is not authorized.

## Uncertainty and limitations

- One laptop, shared, not controlled. 11 to 25 rounds per case, BenchmarkDotNet short jobs with wide error bars.
  Differences of a few ns per write are noise, and some sparse rows show negative "overhead".
- Timings of very small captures (below a few µs) are at the limit of the harness.
- Fixtures do mutation only, so capture-to-step ratios for real gameplay are lower than reported. Absolute capture
  times are unaffected.
- Not captured: relationship and request stores, the entity table, store headers, clock and scheduler state. A real
  capture is larger. Encoding, identity and name translation, hashing, SQLite and the writer were out of scope.
- The tracker marks a record that an atomic scope touched and restored. That is conservative, not minimal.
- Tracking was measured for one tracked store at a time.
- One fragmentation pattern (fully random), which is a worst case; real worlds lie between the two columns.
- Linux was not run.

## Implications

- The decision depends on a number that the project has not stated: how many records may be dirty at one capture,
  and what pause is acceptable. This report does not propose thresholds.
- If the proposed design goes on, a keyed flag tracker, preallocated buffers and a fragmented-store measurement
  belong in its acceptance evidence.

## Revalidation triggers

Changes to store layout or slot management, to `MarkChanged` call sites or the journal, to the record encoding, a
parallel or slot-ordered capture, target hardware, or a first game population above 10^5 saved records.

## Authority promotion

None. No operative document was changed by this research.

## Reproduce

See `results/environment.txt` for host, commands and the provenance of each result file.

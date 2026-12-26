# Greenfield performance engineering

Operative cross-cutting policy under [greenfield engineering](engineering.md). Applies to new and changed engine functionality; completed milestones remain historical evidence. Existing ready milestone obligations are preserved; reconcile affected acceptance criteria explicitly rather than silently expanding in-flight work.

## Objectives and allocation policy

Prioritize predictable steady-state execution, low managed allocation pressure and short GC pauses over startup speed or maximum throughput alone. Allocation volume is a leading indicator, not proof of pause behavior.

Designate recurring rendering, simulation and high-frequency query paths as hot paths in the owning subsystem contract or milestone. Target zero recurring managed allocations on these paths after initialization and capacity establishment, for the declared workload. Any necessary recurring allocation requires an explicit justified budget. Entity/activity creation, streaming and persistence may allocate intentionally within workload-specific bounds. Authoring tooling has no special allocation restriction unless a concrete workload warrants one. Do not trade correctness, ownership safety or unbounded retained memory for zero allocations. No blanket bans on LINQ, closures, boxing or other language features; optimize based on evidence.

## Isolated benchmarks

Use BenchmarkDotNet in Release for managed performance-sensitive operations, with MemoryDiagnoser mandatory for managed hot-path benchmarks. Report allocated bytes per operation, Gen 0/1/2 collection metrics where available (with their units), and execution time. Parameterize representative workload sizes and relevant complexity dimensions; include realistic state, not only empty or trivial cases. Document operation units and workload composition. Keep fixture generation, initialization and unrelated work outside measurement; ensure mutable workloads remain representative across invocations. Use normal warm-up and steady-state measurement; separate cold-start benchmarks are not required absent a product requirement. Asset loading and initialization can be measured separately when consequential.

## Integrated runtime measurement

For consequential recurring loops, measure representative sustained execution with normal scheduling and production-like GC settings. Use workload-specific instrumentation and runtime diagnostics (e.g. EventPipe) to report managed allocation rate and bytes per frame/tick, collection frequency, GC pause durations, retained managed memory trend, and frame/tick latency (median, P95, P99 and maximum, with sample count and duration). Distinguish managed allocations from native/GPU memory and data-transfer volume. Include worker-thread allocations where applicable; identify measurement scope and overhead. Use sufficiently long runs to observe relevant collections; absence of observed pauses is not proof of absence. Separate forced GPU synchronization and diagnostic captures from normal loop latency. Evaluate GC configuration with representative workloads rather than prescribing a mode without evidence.

## Acceptance and regression

The planner identifies sensitive paths, representative workload dimensions, required evidence and concrete allocation budgets or justified exceptions in the owning milestone/subsystem contract. Timing budgets follow actual game requirements; do not invent universal frame rates, entity counts or thresholds. Implementers choose techniques and report results against those criteria. Use focused allocation regression checks where reliable; timing comparisons require comparable hardware, runtime, configuration and workloads, with noise and uncertainty acknowledged. Record commands, environment, workload, measurement units and results; preserve evidence under the existing artifact policy. Do not claim integrated performance from microbenchmarks alone.

No universal benchmark runner, performance service, mandatory cold-start suite or speculative regression infrastructure is required. Extend existing measurement facilities as actual subsystem work warrants. Completed M054 evidence is not retroactively invalidated.

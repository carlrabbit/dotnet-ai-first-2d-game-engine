# Greenfield engineering authority

Applies to new implementation under engine/ and its explicitly assigned milestones; legacy work retains existing root authority and active obligations. This scope supersedes legacy architecture, scenario runner, canonical wrapper, receipt, artifact and mandatory human-review requirements for greenfield work only. No legacy deletion or migration authorized. Guide v1.3.0 remains pinned planning methodology; ready milestone and matching ledger govern delivery. No new profile extension or snapshot modification. Research is context, not authority.

Use engine/Engine.slnx, src/, tests/, benchmarks/; scoped Directory.Build.props and Directory.Packages.props, net10.0, nullable, implicit usings, deterministic builds, warnings as errors; root SDK and MTP runner initially retained. Direct dotnet restore/build/test from engine/ and dotnet run -c Release --project for host/benchmarks; document exact working commands. Central compatible package pins; no Raylib or legacy references. No speculative empty projects. Core must not depend on SDL; multimedia must not depend on simulation. Coordinate shared files across milestones; do not overwrite concurrent work.

TUnit integration-first, focused unit tests where useful, direct C# APIs, native checks where consequential, BenchmarkDotNet and workload-specific measurement. No predecessor receipts or custom universal validation runner. Native evidence cannot be replaced by structural checks. Windows active, Linux qualification deferred; no persistent host changes. Generated outputs use ignored local staging or the [shared artifact workspace](shared-artifacts.md). New generated binary fixtures are not committed; existing fixtures remain pending verified migration. Ordinary review images/audio/reports are evidence, not mandatory workflow gates. Preserve truthful ledger and completion notes. Update operative subsystem contracts with delivery.

## Validation and test lifecycle

[Validation policy](validation.md) governs test retention, default suite eligibility, change-impact selection and specialized qualification. A documented command is not automatically a recurring milestone gate.

## Performance engineering

[Performance engineering](performance.md) defines mandatory hot-path allocation policy, steady-state measurement methodology and workload-specific acceptance planning for greenfield work.

## Profile-specific engineering policy

Base applies throughout. Reusable greenfield engine components follow dotnet-library engineering expectations (solution, scoped configuration, explicit test strategy and real-boundary validation); no public package, external API compatibility or public documentation requirement is activated. Artifact-first-runtime applies to greenfield artifact tooling as defined in ../ENGINEERING.md: structured inputs, provenance, regeneration and inspectable evidence where relevant, not a mandatory CLI, scenario framework, receipt or dual-runtime design. The existing supported product CLI profile remains legacy-scoped; internal executable hosts and developer commands do not activate it. If a new supported CLI or distribution surface is introduced, define its contract and qualification in that delivery. Maintain concise operative subsystem specs and architecture, terminology where needed, milestone index and engineering commands; use existing root indexes to discover them. Explicitly required human acceptance may be recorded concisely; no default formal review workflow. Separate documentation sync and release qualification; qualify actual supported distribution mechanisms when introduced. Windows native integration is active; Linux is deferred, not claimed verified. No legacy platform receipt ledger applies to greenfield.

This authority is adopted for greenfield scope only; no draft milestone authorizes implementation.

## Subsystem contracts

- [Multimedia](multimedia.md): architecture, exact build, test, host, benchmark and regeneration commands, limitations (M054, M055, M057, M063).
- [Simulation core](simulation.md): state authority, access, atomicity, observation and execution contracts, commands, measured limits (M056).
- [Temporal execution](temporal-execution.md): semantic time, clock authority, periodic and scheduled execution, ordering, faults and measured limits (M058).
- [Physical scene](spatial.md): metric pose, physical definitions, producer import, spatial queries, placement and measured limits (M059).
- [Activity execution](activity-execution.md): activity authoring, continuation, waits, lifecycle, recovery, inspection, commands and measured limits (M061).
- [Resolved terrain content](terrain-content.md): exchange v1–v3, runtime consumption, static selection and measured limits (M062, M064, M067, M063).
- [Navigation and movement](navigation.md): exchange v2 domains, mesh queries, committed updates, movement, activity integration, commands and measured limits (M064; M063 clearance correction).
- [Needs and motivational state](needs.md): need authoring, progression, satisfaction, estimates, commands and measured limits (M065).
- [Relationship storage](relationships.md): directed pair storage, endpoint policies, access, evidence, commands and measured limits (M066).
- [Geography Bench](../../engine/benches/geography/GEOGRAPHY.md): offline geographic authoring over the reference atlas and produced asset catalog, export v3, commands and limits (M063). Developer tooling under `engine/benches/geography`; not a runtime dependency.
- [Knowledge and perception](knowledge-perception.md): knowledge revision, sensory queries, segment obstruction, static physical content, commands and measured limits (M067).
- [Items, resources and inventory](inventory.md): item authoring, stock and collections, containment, mass and access policies, pickup and drop, destruction, commands and measured limits (M068).

## Scratchpads (owner-agreed 2026-12-29)

Scratchpads are AI-first exploratory development environments for investigating actual engine and game code. Unlike authoring benches, they produce findings and evidence rather than production input artifacts; unlike durable tests and benchmarks, they need not start with established acceptance expectations. Use direct source references, reproducible experiments (including seeds where relevant), machine-readable results and review-bench-compatible human-facing artifacts. Findings may become durable tests, benchmarks, gameplay changes or architectural decisions. Experimental code has no mandatory long-term retention. No mandatory DSL, dedicated GUI or universal execution framework. Directory conventions, shared utilities, report formats and tooling emerge from concrete use; no standalone infrastructure milestone is required. Decision-policy conflict, sensitivity and behavioral analysis is a motivating application, not a restriction on scope.

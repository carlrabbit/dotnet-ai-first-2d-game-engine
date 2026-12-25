# Greenfield technical architecture discussions

Updated 2026-12-25. Planning research, not operative implementation authority. See [implementation transition](engine-implementation-transition-2026-12-24.md) and [research index](../RESEARCH.md). Record owner-agreed directions, open engineering choices and subsequent revisions here; link detailed notes rather than duplicating conceptual research. Status is discussion maturity, not milestone readiness.

| Topic | Status | Next decision |
|---|---|---|
| State authority and storage | Direction established | Typed heterogeneous stores; sparse-set candidate only; exact layout and technology open |
| Mutation and atomicity | Agreed 2026-12-25 | Controlled immediate and staged atomic writes; concrete commit mechanism open |
| Observability and agentic testability | Agreed 2026-12-25 | Exact scoped attributable transitions; implementation and performance evidence open |
| Concurrency and execution coordination | Next discussion | Access boundaries, scheduling, parallelism, ordering and determinism |
| Capability authoring and composition | Open technical design | Typed C# authoring, discovery and composition |
| Activity execution | Open technical design | Continuations, interruption and semantic operation integration |
| Temporal execution and fidelity | Open technical design | Coordinate full fidelity, DES and future statistical advancement |
| Physical scene and spatial representation | Open technical design | Sprite metadata, spatial indexing and scene state |
| Persistence | Conceptually settled | Concrete save and continuation representation |
| Renderer and multimedia | Open technical evaluation | Backend selection and presentation integration |
| Authoring benches and human review | Agreed 2026-12-25 | Concrete domain boundaries, production contracts and review representation open |
| Engineering and guide adaptation | Open concrete planning | Fresh guide profile, tests, repository structure and retirement of legacy authority |

## Agreed: state mutation and observation — 2026-12-25

Build on [core state authority research](core-state-mutation-and-observability-2026-12-20.md). One logical authority with heterogeneous typed stores; ordinary entity attributes may use sparse sets, not a selected storage implementation.

- Controlled immediate mutations for ordinary simulation updates and staged atomic mutations for interdependent operations share the same authority and observation contract. Immediate writes commit individually; staged operations publish all or none. Neither requires manufacturing semantic commands for ordinary system updates.
- Instrument the controlled storage/commit boundary automatically, not gameplay algorithms. Attribute committed changes to subject/state address, origin, simulation time, commit and relevant ordering/correlation. Support component and field-level observation, lifecycle and specialized store changes. Distinguish rejected operations and no-ops from actual committed changes.
- Exact scoped subscriptions capture every relevant committed transition, including repeated writes to the same field across commits; do not silently sample or collapse them. Internal uncommitted staging is not authoritative history. Atomic commits expose no partial success. Observers cannot reenter authoritative writes; enabling observation must not change simulation outcomes.
- Observation capability is mandatory; recording and retention are selective. Avoid detailed payload allocation, serialization and history retention when not requested. Bulk mutation optimizations must preserve exact subscribed evidence. Benchmark representative observed and unobserved workloads.
- Do not expose unrestricted writable references or backing storage to gameplay authors. Prevent mutable reference/collection aliasing from bypassing authority; read-only references require appropriate lifetime and immutability guarantees. Generated descriptors and analyzers are candidates, not selected requirements.
- Direct C# integration tests arrange state, execute actual gameplay, assert final state and exact transitions/invariants as relevant. Permanently test mutation coverage, rejected atomic operations, repeated transitions, specialized stores, observer isolation and lossless exact subscriptions. Prefer structural invariant enforcement where possible; observations complement it.

Open: exact typed APIs, state equality and value lifetime rules, atomic commit/rollback across stores, subscription implementation/library, generator scope, bulk mutation design and performance budgets. No compiled prototype or benchmark evidence yet.

## Agreed: authoring benches and human review — 2026-12-25

Supersedes the comprehensive game workbench and Blazor/WASM candidate direction in [game-led engine pivot](game-led-engine-pivot-2026-12-10.md) and earlier workbench research. A bench is an AI-first domain-specific toolset preparing source input artifacts for the engine and games, with reusable authoring primitives, knowledge, production and validation. A GUI is not a defining requirement. Agents use source, CLI and APIs; benches may produce review artifacts instead of dedicated human interfaces.

- Sprite modelling and audio production are independent bench projects; other authoring benches (e.g. geography, world composition, game rules) belong in the engine repository. Exact domain boundaries and artifact formats remain open.
- Runtime inspection, simulation experimentation, benchmarking and testing are engineering tools, not authoring benches by default. They may also produce review artifacts.
- The Review Bench is the deliberate human-first exception: low-ceremony web presentation of ordinary assets (images, animation/video, audio, reports, documents), notes and progress tracking. Gameplay itself is reviewed in the game, not embedded in the Review Bench. No enforced review workflows, mandatory preview acknowledgement, correction-cycle machinery or milestone transition authority.
- Development UI is separate from game UI; neither depends on the other's UI framework. TypeScript/browser technology is preferred for human-facing development UI; Bun is a candidate for tooling. Authoring technology is domain-appropriate, including C# where engine semantics matter. No universal bench SDK, common artifact format or mandatory GUI. Blazor and .NET WASM are no longer preferred or required.
- Renderer evaluation is informed by bench production contracts and authoritative review/validation needs, not by a requirement to embed a game renderer in a web editor. Exact capture/preview mechanisms and backend remain open.

## Proposed discussion sequence

Concurrency and execution coordination next, then capability/activity authoring and temporal execution; prepare and review a coherent first real core milestone when consequential dependencies are resolved. Physical scene, renderer and workbench may be planned in parallel. This is a discussion sequence, not an approved milestone roadmap. Do not require exhaustive technical design before real implementation. Promote agreed requirements into operative authority before execution.

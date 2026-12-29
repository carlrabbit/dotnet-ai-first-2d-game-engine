# Milestone — Game-authored reservations and coordination

**ID:** M069
**State:** Planned — open scope, not ready

## Intent

Investigate optional game-authored reservation semantics. Scope may be inventory-local or cross-domain, depending on actual game requirements.

## Established constraints

Reservations are optional gameplay mechanics. Competitive characters may race for resources; atomic inventory operations must remain correct without reservations. Shared knowledge of intentions, ownership/access and enforceable temporary claims are distinct. Reuse existing simulation authority, relationships, activities and knowledge where appropriate.

## Open planning questions

Investigate individual items and quantities, production inputs and outputs, work targets, facilities and other scarce opportunities where relevant. Determine claim granularity, exclusivity, partial claims, feasibility versus authorization, lifecycle (completion, cancellation, suspension, destruction, expiry), shared knowledge and competitive behavior. Determine whether domain-specific capabilities suffice or shared semantics are justified. Avoid speculative generalization.

## Readiness

Roadmap placeholder only. No implementation authorization, acceptance criteria, execution ledger, API or dependency order selected. Complete guide-required investigation, owner decisions, planning and critical review before readiness. Inventory must not depend on M069.

Authority: docs/PROJECT-GUIDANCE.md, Resource competition and reservations (2026-12-29).

## Owner-agreed direction — 2026-12-29

Reservations coordinate cooperating decision-makers; they do not constrain authoritative domain mutations or guarantee feasibility. Game-authored acquisition, release, invalidation, suspension and expiration policies reuse existing typed relationships, atomic operations, activity Holding and semantic scheduling. Current scope: exclusive subjects and currently available quantities/capacity; no future capacity booking or interpersonal participation reservations. Competitive races remain valid. Demonstrate and characterize game-authored coordination, including atomic multi-claim acquisition, lifecycle, ordinary world changes and allocation/storage costs. No dedicated reservation subsystem; justify any missing primitive by concrete evidence. Discuss jointly with objectives and decision-making; formal readiness remains pending.

This supersedes earlier open questions about universal reservation semantics and enforceable domain claims.

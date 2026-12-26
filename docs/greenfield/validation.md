# Greenfield validation and test lifecycle

Operative policy under [greenfield engineering](engineering.md), consistent with the pinned guide's risk-proportionate validation model. Applies to greenfield work only.

## Retention and execution are separate decisions

| Purpose | Retention and execution |
|---|---|
| Durable regression | Retain discriminating checks of lasting behavioral contracts, protected invariants and plausible consequential regressions. Repeatable checks belong in the ordinary automated suite where their prerequisites and cost are appropriate. |
| Implementation verification | Establish correctness of a particular delivery, migration or correction. Execute during relevant implementation/review; retain as regression coverage only when lasting value justifies maintenance. |
| Specialized qualification | Retain useful native, hardware, interactive, platform or operational checks as explicit commands or focused test selections. Execute when the affected boundary or release scope warrants it. |
| Investigation | Temporary diagnostics, experiments and exploratory workloads run on demand. Discard temporary test code when no durable value remains; retain required findings/evidence. |

These purposes are not mutually exclusive test technologies. A durable native integration test may require a specialized execution environment. A one-off check may later earn regression status. A product guarantee can outlive the particular test that originally established it.

## Default suite and selection

Use TUnit integration-first and direct commands. Default automated tests must be repeatable under their documented prerequisites, independent of incidental foreground focus, human interaction and unrelated host state. Real native integration is appropriate where it determines correctness; do not replace it with a fake to make a suite pass. Document necessary native prerequisites and select capable-host tests explicitly when the ordinary environment cannot support them.

Select development and completion checks by changed behavior, dependencies, affected interactions, protected invariants and consequence of failure. Use relevant existing evidence when its material inputs are unchanged. A full suite may be economical for broad changes or inexpensive coverage; it is not an unconditional milestone gate. Historical milestone smoke commands, captures, benchmarks, regeneration and device qualification are not automatically recurring requirements. Keep release qualification separate unless explicitly required earlier.

Use existing project selection, TUnit filters and direct commands where sufficient. No mandatory test registry, classification metadata, new runner, receipt system or per-obligation test mapping.

## Test design and maintenance

The planner identifies material failure modes and discriminating verification, including necessary real boundaries, prerequisites and intended retention where consequential. The implementer owns test design and execution, may create temporary diagnostics, and should promote only durable useful assertions. Consolidate or replace tests when equivalent relevant guarantees and real boundaries remain covered; remove obsolete tests when the protected behavior is intentionally retired. Never delete or weaken a failing test merely to obtain a pass. Explain consequential coverage changes and report executed checks, outcomes and unavailable prerequisites truthfully.

Existing explicit ready milestone obligations remain effective until reconciled by the planner. Completed milestones remain historical evidence. Apply this policy to new work and focused review of existing coverage; no blanket legacy migration or test rewrite is authorized.

## Proportionate regression execution

After focused correction checks, ordinarily run the affected durable suite once. Repeat specific concurrency-sensitive or unstable tests only for an identified risk, with a stated purpose; do not routinely repeat entire suites. Reuse valid prior evidence for unchanged paths and avoid unrelated subsystem qualification. This governs execution effort, not removal of useful durable coverage; existing ready obligations remain binding unless explicitly amended.

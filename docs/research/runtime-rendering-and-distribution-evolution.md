# Runtime, Rendering, and Distribution Evolution — Conversation-Led Reconstruction

> **Planning reset — 2026-12-10:** Renderer choice is explicitly reopened, including retaining the baseline or replacing it. The historical candidate list is not a current verified comparison. Reassess external distribution assumptions for an internal game-led engine and coordinate renderer feasibility with workbench previews. See [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md). This notice changes planning interpretation only, not operative authority.

## Status

Current reconstructed planning context; non-authoritative.

## Question

How did runtime/rendering choices evolve, which principles survived individual library choices, and what should future renderer/distribution planning avoid reopening unnecessarily?

## Early runtime evaluation

The original runtime investigation considered several .NET-compatible paths.

Historical evaluation sequence:

```text
raylib-cs
    fastest way to prove the agentic runtime loop

MonoGame
    stronger mature .NET 2D runtime candidate

SDL3 / Silk.NET-style lower-level stack
    maximum control if required

FNA
    technically credible XNA-compatible alternative

Stride
    capable C# engine but more editor/engine architecture than desired
```

These were evaluation choices, not permanent project commitments.

## Why Raylib won the first slice

Raylib was attractive because it is:

- small;
- direct;
- easy to host;
- easy to isolate behind an adapter;
- suitable for headless/graphical split experiments;
- low-friction for agent implementation;
- enough to prove rendering/input/audio integration.

The project intentionally accepted building more engine infrastructure itself in exchange for architectural control.

## Durable renderer principle

The most important outcome was not "Raylib forever".

It was:

```text
authoritative semantic state
→ backend-neutral projection
→ renderer adapter
```

The renderer should not own gameplay truth.

This principle now also appears in:

- animation projection;
- audio projection;
- UI projection;
- review/preview tooling;
- headless structural evidence.

A future renderer migration should preserve this boundary rather than rewrite simulation semantics around renderer APIs.

## Debug versus packaged representation

Early planning distinguished two representations.

### Development / agent-facing

Optimized for:

- readable stable IDs;
- JSON/structured diagnostics;
- event logs;
- scenario tooling;
- inspection;
- provenance;
- source-location context;
- rich validation.

### Packaged / player-facing

Potentially optimized for:

- compact IDs;
- generated dispatch;
- precomputed tables;
- binary/compiled resource forms;
- stripped diagnostics;
- lower reflection/dynamic overhead.

The central rule was:

```text
same semantic engine
different representation
```

Do not create a second game runtime with different rules.

## Packaging as equivalence, not just file copying

Distribution planning increasingly treated export as a semantic-equivalence problem.

A valid standalone representation should preserve:

- authored content identity;
- deterministic scenario behavior;
- commands/events;
- save/load semantics;
- significant projections;
- runtime paths independent of source checkout;
- no creator-machine absolute paths.

This led to standalone export work where the product host is intentionally smaller than development tooling.

## Headless versus graphical product paths

Headless validation should exercise the same runtime/content authority without requiring a graphics device.

Do not create a separately implemented "headless engine".

Preferred structure:

```text
same game/runtime services
├── graphical adapter path
└── explicit headless startup path
```

This is both an agentic-development requirement and a CI/distribution requirement.

## Platform strategy

The project evolved from Linux-heavy development to a Windows active-development epoch while retaining Linux as a supported target.

The durable lesson is to separate:

- architecture portability;
- active platform verification;
- deferred inactive-platform debt;
- execution-harness capability.

A renderer or audio failure in one remote/noninteractive environment is not automatically a product incompatibility.

## Distribution scope discipline

Early export work deliberately avoided premature complexity such as:

- installers;
- public release automation;
- signing;
- AppImage/Flatpak/Snap;
- trimming;
- NativeAOT;
- single-file publication;
- auto-update;
- broad platform matrix.

The first useful question was:

> Can the game run standalone outside the repository with equivalent semantics?

Future distribution work should continue to add complexity only when product needs justify it.

## Runtime content closure

A packaged game should contain only runtime-required content and configuration.

It should not accidentally ship:

- source code;
- tests;
- research;
- guide metadata;
- workbench curation inputs;
- development artifacts;
- repository engineering scripts.

Generated/promoted presentation content should eventually enter runtime through explicit project authority, not raw authoring workspace paths.

This is one reason M049's promoted-content consumption work matters before broader audiovisual packaging.

## Future renderer evolution

A future renderer may be justified by:

- performance;
- richer rendering features;
- platform support;
- shader/material requirements;
- better batching;
- advanced UI/presentation needs.

But the migration criterion should be capability/value, not dissatisfaction with Raylib's minimalism alone.

A renderer change should ideally leave:

- simulation;
- asset identity;
- animation semantics;
- UI semantic model;
- headless inspection;
- review evidence contracts

largely unchanged.

## Current UI implication

The M052–M054 UI direction explicitly targets:

- headless semantic UI;
- Raylib;
- future next-generation renderer.

That track is therefore also a practical test of whether renderer-independent presentation architecture is holding.

## Superseded assumptions

Treat as historical exploration:

- MonoGame as the assumed inevitable long-term choice;
- needing a fully custom SDL/Silk layer before concrete evidence;
- debug/release being separate engines;
- packaging meaning only `dotnet publish`;
- requiring every supported platform to be fully revalidated on every milestone.

## Open questions

Still appropriate for future planning:

- whether/when Raylib should be replaced;
- whether FNA/MonoGame/SDL-style foundations offer material advantage now;
- Windows standalone export;
- final distribution format;
- trimming/AOT;
- public release pipeline;
- installer/store integration;
- asset/content reachability closure;
- runtime update/patch strategy;
- final platform support matrix.

## Related current authority

- render-projection contracts;
- Raylib debug-client/adapter contracts;
- platform-verification policy;
- standalone export authority;
- product shell;
- asset promotion/runtime-consumption authority;
- `docs/research/platform-and-development-context.md`

## Freshness

Reconstructed through 2026-12-10.

Revalidate before a renderer migration, platform-matrix expansion, or production distribution/release milestone.

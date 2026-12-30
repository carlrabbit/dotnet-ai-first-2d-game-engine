# Extensibility and Gameplay Authoring Evolution — Conversation-Led Reconstruction

> **Planning reset — 2026-12-10:** Reconsider the shared core (ECS-like, simulation, CQRS-like) and speculative external extension/SDK needs against our own selected games. Earlier authoring architecture is evidence, not the chosen future core. See [Game-led engine pivot](game-led-engine-pivot-2026-12-10.md). This notice changes planning interpretation only, not operative authority.

## Status

Current reconstructed planning context; non-authoritative.

## Question

How should game-specific behavior extend the engine, which extensibility ideas were considered, and what remains open?

## Early question

The project repeatedly faced a boundary question:

Should major game logic live:

- inside the engine;
- as an optional engine subsystem;
- as a plugin;
- as consumer game code;
- as script/behavior modules?

The answer evolved toward explicit composition rather than a universal dynamic plugin model.

## Optional first-class subsystems

The clearest example is abstract/discrete-event simulation.

The chosen direction was:

```text
optional first-class engine subsystem
+
standalone-capable headless host
+
explicit composition
```

not:

```text
mandatory engine kernel
```

and not:

```text
generic dynamic plugin framework
```

This allowed the subsystem to be reusable, independently testable, and still deeply integrated through shared world/time/command/event/persistence contracts.

Future large capabilities should consider this pattern before introducing a generic plugin mechanism.

## Shared semantic contracts

Subsystem integration should happen through explicit contracts such as:

- typed identity;
- commands;
- factual events;
- immutable snapshots;
- activities/reservations;
- semantic time;
- persistence;
- projections;
- extension interfaces.

A subsystem should not require intimate knowledge of renderer/UI internals merely to participate in game semantics.

## ECS evolution

Early discussions asked whether the engine needed a more elaborate ECS once gameplay logic became substantial.

The direction that emerged was pragmatic rather than orthodox.

Useful ECS-like properties:

- stable entity IDs;
- typed components;
- explicit ownership;
- efficient queries/projections;
- deterministic iteration;
- systems that mutate through validated boundaries;
- source-generated plumbing where useful.

Rejected pressure:

- rewrite into archetype ECS merely because the project is a game engine;
- make every transient job/activity a durable ECS entity;
- let subsystem-local stores become parallel authority.

Current runtime authority should be extended only when concrete new capability justifies it.

## Game-specific CQRS / CRQS thinking

The project used CQRS-like language early, but explicitly avoided enterprise CQRS architecture.

The intended pattern is:

```text
Command
    requested semantic mutation

System / handler
    validates and applies

Event
    factual committed result

Query / projection
    read-only view
```

Avoid in hot/runtime paths:

- MediatR-like pipelines;
- reflection-heavy routing;
- boxed generic messages;
- JSON dispatch;
- asynchronous enterprise handler chains.

The terminology matters less than the semantic separation.

## Source generators

Source generators were considered a strong fit for repetitive deterministic infrastructure:

- typed IDs;
- registries;
- command/event metadata;
- dispatch tables;
- serializers;
- schema bindings;
- projection metadata;
- static validation tables.

The guiding rule remains:

```text
generate boring plumbing
do not generate hidden game design
```

Generated behavior should remain understandable through source contracts and artifacts.

## Scripting and behavior languages

C# was the natural default because:

- the engine is .NET-native;
- implementers already operate in C#;
- static typing helps agents;
- debugging/testing/tooling are strong;
- game/engine code can share contracts directly.

F# was discussed as a possible specialist language for:

- rule-heavy logic;
- state transitions;
- data-oriented transformations;
- declarative logic.

It was never established as a required scripting layer.

Future planning should not add F# merely because it was historically considered.

## "Scripting" may not require a separate scripting runtime

One important implication of the .NET stack is that consumer gameplay behavior can often be ordinary compiled C# modules.

A separate interpreted scripting language should require a concrete need such as:

- runtime modding;
- hot reload beyond normal development;
- user-authored rules;
- sandboxing;
- distribution without compilation.

Absent that need, ordinary typed consumer code is simpler.

## Provider versus consumer behavior

Reusable concepts belong in engine/provider capability.

Game-specific behavior belongs in consumer/game code unless evidence shows it is broadly reusable.

Examples:

Engine/provider:

- deterministic activity execution;
- reservations;
- navigation;
- persistence;
- animation projection;
- sound projection;
- semantic UI primitives.

Game-specific:

- settlement victory/loss rules;
- population departure policy;
- narrative progression;
- game-specific resource recipes;
- scenario-specific objectives.

This boundary should remain explicit during planning.

## Dynamic plugins

A general dynamic plugin framework was repeatedly rejected/deferred.

Reasons:

- unnecessary indirection for in-repository agentic development;
- harder authority/discovery/versioning;
- more runtime failure modes;
- explicit compile-time composition is sufficient for current use.

This does not prohibit future mod/plugin support.

It means such a system needs a concrete product requirement.

## Agent discoverability

A key agentic concern was whether agents could learn engine usage without book-length instructions.

The preferred answer is architectural:

- small typed contracts;
- stable naming;
- examples near the capability;
- good diagnostics;
- discoverable CLI/help;
- deterministic validation;
- generated metadata where useful.

Do not compensate for an opaque API with enormous prompt instructions.

## Open questions

Future planning may still need to decide:

- public extension API stability;
- consumer repository separation;
- SDK/NuGet distribution;
- hot reload;
- modding/plugin support;
- sandboxed user content;
- gameplay DSLs;
- whether F# earns a concrete role;
- how much code generation is worthwhile after measurement.

## Related current authority

- entity/component runtime authority;
- command/event/query contracts;
- simulation subsystem ADRs;
- provider/consumer workspace authority;
- source-generator implementation where current;
- `docs/research/planning-and-dogfood-lessons.md`

## Freshness

Reconstructed through 2026-12-10.

Revalidate before introducing a new scripting runtime, plugin framework, public SDK, or major ECS storage redesign.

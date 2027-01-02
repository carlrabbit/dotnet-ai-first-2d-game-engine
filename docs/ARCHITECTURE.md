# Architecture

## Authority

This document indexes structural design documents for the engine.

## Greenfield architecture

- [Multimedia subsystem](greenfield/multimedia.md): SDL3 GPU, input and audio foundation under `engine/`, independent of the legacy documents below.
- [Simulation core](greenfield/simulation.md): headless state authority, commits, observation and execution coordination under `engine/`.
- [Temporal execution](greenfield/temporal-execution.md): single clock authority, periodic systems and discrete events on the simulation core.
- [Physical scene](greenfield/spatial.md): metric bodies, produced geometry, derived spatial index and placement on the simulation core.
- [Resolved terrain content](greenfield/terrain-content.md): immutable planar terrain content and view-indexed static sprites, apart from simulation state.
- [Capability composition](greenfield/capability-composition.md): gameplay authoring over the core, without further state or execution authority.
- [Activity execution](greenfield/activity-execution.md): character-bound work as records of the world, progressed through typed request queues and existing operations.
- [Needs and motivational state](greenfield/needs.md): authored needs as typed sparse state, calculated from semantic time and satisfied by ordinary operations.
- [Relationship storage](greenfield/relationships.md): sparse typed associations as one more store of the simulation core.
- [Knowledge and perception](greenfield/knowledge-perception.md): knowledge as relationships, sensing over the spatial index and static content, evaluation apart from acquisition.
- [Items, resources and inventory](greenfield/inventory.md): one location relationship, sparse stock and optional policies composed over the core.
- [Navigation and movement](greenfield/navigation.md): structural routing, native spatial destinations, selectable local locomotion, physical authority and qualified journey estimates.
- [Coordination claims](greenfield/coordination.md): optional typed claims over relationships, live admission, revision-scoped obligations and detached projections.
- [Objectives and decision-making](greenfield/decision-making.md): detached search and projections outside authority, revision-checked commitment inside it; `Engine.Search` and `Engine.Planning` are optional.

- [Persistence](greenfield/persistence.md): optional session over authoritative stores, atomic dirty-record captures, single-flight SQLite transactions, checked named-save publication and fresh-world restoration.

## Current architecture documents

- `docs/architecture/repository-profile.md`
- `docs/architecture/system-shape.md`
- `docs/architecture/runtime-evaluation.md`
- `docs/architecture/game-folder-model.md`

## Initial architecture direction

The engine should behave more like a domain-specific compiler plus deterministic runtime than a traditional editor-centric engine.

Primary architectural seams:

```text
contracts
engine core
runtime adapter
debug runtime representation
packaged runtime representation
validation
scenario runner
asset pipeline
source generation
tools / CLI
game content
behavior modules
```

# Sprite animation and synchronization — 2026-12-20

## Status and scope

Owner-agreed planning direction for both Zombie survival and Farm-Punk. Source: Game Simulation discussion of sprite animation, the owner's correction against precise physical-contact/AAA-style animation, the two playback cases and actor-animation-led compatibility. Reviewed existing research in PR #29 at `7d3297f2aa724d75c5e4eb2d99954e1da1765e66`, particularly [asset bench integration](asset-bench-integration-2026-12-19.md), [extended 2D appearance](extended-2d-appearance-2026-12-19.md), [physical scene instances](physical-scene-instances-2026-12-19.md) and [activities and semantic commands](activities-and-semantic-commands-2026-12-20.md).

Scene management and sprite composition are sufficiently discussed at the architectural research level for now; concrete algorithms and contracts remain open. No new bench capability audit, runtime experiment or implementation authorization.

## Extended-2D animation boundary

The bench authors motions and produces registered sprite sequences and relevant metadata offline. The runtime selects, plays and composes authored sequences; it does not calculate skeletal poses, perform runtime IK, require exact hand-to-knob alignment, warp motions, or provide AAA-grade animation blending/choreography. A general pitch/roll or rigid-body animation system is not a goal. Dedicated combined motions are preferable to speculative upper/lower-body blending; reconsider only against actual game requirements.

Distinguish ordinary actor motion (walk, work, idle), object articulation (door opening, machine operation), optional coordinated motion, and conventional dynamic 2D transforms/effects. Free yaw in the direct-overhead game applies coherently to registered sprite components; oblique presentation uses produced directions as appropriate.

## Two cases for interacting participants

| Case | Presentation |
|---|---|
| Concurrent playback — normal baseline | Play the available actor activity sprite sequence and the object's animation at the same time. They need no authored timing/pose compatibility or precise physical contact. |
| Authored synchronized playback — optional enhancement | When compatible pre-authored sequences exist, select them and play them against their shared authored timeline. |

For example, opening a cupboard normally plays a generic interaction gesture alongside its door-opening sequence. If a compatible actor door-pulling motion and object opening sequence are available, use their authored synchronized timing instead. An object without a sequence can use its state-dependent static appearance. Lack of specialized synchronization is not a gameplay failure or a requirement to produce a new animation before the interaction works.

## Motion-led compatibility, not object-category contracts

The game owns the semantic activity or interaction and requests appropriate presentation. An authored actor motion may advertise synchronization compatibility; another participant's authored motion may explicitly support that same contract. The bench provides compatibility information rather than the engine deducing it from models, object categories, geometry, bone names or game activity identifiers. The game selects appropriate available motion(s); the runtime handles playback.

Illustrative example, not a schema: an actor's pull-hinged-door animation advertises `humanoid.pull-door.v1`. A cupboard, refrigerator or locker may each provide an opening sequence compatible with that motion; an unrelated opening sequence falls back to concurrent playback. A target sequence may support multiple contracts if genuinely authored as compatible. The identifier follows the authored motion, not the cupboard or a particular game activity. One semantic Open interaction can choose pulling, pushing or sliding motions; a motion may also serve multiple activities. No one-to-one mapping between activities and animations is required. Participant roles and timelines can be neutral rather than mandating an actor for every synchronized sequence.

This permits incremental production of specialized motion without rewriting activity implementations. No requirement for exact physical contact follows from synchronized timing.

## Composition synchronization is different

A character's body, clothing and compatible animated equipment resolve frames from its active motion and playback position. They are primarily sprite composition, not separate gameplay participants or independent physical transforms. This synchronization is fundamental to coherent composition, unlike optional synchronization with an independently animated target. Production compatibility must account for actual motion, registration, projection, direction, timing and compatible appearance/body configuration; exact validation and metadata remain open. Do not assume rig-name equality alone establishes compatibility.

## Simulation and presentation

Semantic commands, activity progress, physical position and articulation state remain authoritative even headless, off-screen or in accelerated simulation. Animation availability, current frame and presentation cues must not determine whether an activity succeeds or commit its world effects. Timing markers may support visual/audio cues without requiring rendered playback for simulation. A stationary open door or sleeping actor can resolve an appropriate static frame; continuous playback of invisible entities is unnecessary if equivalent presentation can be recovered when needed.

Preferred lightweight playback capabilities for later design: sequence/frame selection, looping and temporal control, composition synchronization, optional authored interaction synchronization and state-based visual selection. Candidate techniques (not chosen requirements) include immediate switches, authored transitions, reversible sequences where suitable, and movement-speed-aware locomotion sampling. Avoid generalized blend trees or choreography infrastructure.

## Remaining questions

- Revalidate the actual bench publication contract and determine whether existing animation identity, events, timing and anchor metadata suffice or whether an explicit motion compatibility extension is needed. Earlier bench evidence is recorded in the integration research; compatibility export is not asserted to exist today.
- Define production and import compatibility validation, appropriate fallback selection, timeline and frame sampling, loop/transition semantics, interruption and presentation recovery, and interaction with the activity system during concrete integration planning.
- Test representative clothed locomotion, concurrent opening and optional synchronized opening using produced sprites when implementation is planned. No visual or performance result is asserted, and no new test gate is established.

Last assessed: 2026-12-20. Revalidate at bench production/export, renderer, activity/presentation, or game motion requirement changes. Authority impact: research only; existing implementation contracts and milestones remain unchanged.

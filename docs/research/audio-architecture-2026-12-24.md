# Audio architecture — 2026-12-24

## Agreed direction

Keep conceptual audio architecture lightweight. Representative audio assets and sound-design experience are currently limited. Defer detailed technical decisions until multimedia framework selection and practical evidence. No custom audio processing engine or elaborate backend-independence abstraction is required.

## Triggers and playback

Support animation-synchronized sounds (e.g. footsteps and hammer strikes), semantic gameplay events, persistent activity/state sounds (e.g. machinery), geographic region ambience and music events, game-state music transitions and UI sounds. Playback need not depend on animation execution. Game owns asset selection and contextual trigger policies; engine supports animation synchronization. Delegate decoding, playback, streaming, mixing, volume, looping, fading and spatialization where supported to established audio facilities. Raylib audio is a candidate if Raylib is selected; dedicated audio libraries remain possible. No backend selected.

Allow optional world position or source entity context on sound triggers to accommodate future spatial audio. Distance attenuation, stereo panning and obstruction-based muffling are deferred, not initial requirements. No full acoustic simulation requirement.

## Simulated noise

Audio presentation and simulated noise/perception are independent. The same semantic gameplay event can trigger playback and a simulation stimulus without either depending on the other. Muting, disabling playback or headless execution must not alter simulated perception or behavior. Music and other presentation-only audio do not automatically produce simulation stimuli. See navigation-perception-and-knowledge-2026-12-24.md.

## Asset authoring and remaining investigation

Audio asset authoring is separate research: existing libraries, procedural synthesis, generative services and programmatic music composition are candidates, not selected pipelines. Runtime architecture must not depend on the authoring approach. Evaluate backend facilities and representative assets before designing advanced audio features. Exact trigger contracts, asset formats, playback lifecycle and backend integration remain open.

Research only; no implementation authority or milestone changes.

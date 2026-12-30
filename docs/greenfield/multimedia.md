# Multimedia subsystem

Operative contract for `engine/` multimedia, delivered by [M054](../milestones/MILESTONE-054-extended-2d-multimedia-foundation.md) and extended by [M055](../milestones/MILESTONE-055-appearance-animation-composition.md) and [M057](../milestones/MILESTONE-057-transparent-sprite-effects.md). Scope and authority follow [greenfield engineering](engineering.md). The library has no dependency on simulation or legacy projects; the viewer host's `yard-overhead` and `yard-oblique` scenes present [physical scene](spatial.md) bodies.

## Layout

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Multimedia` | Library: package and baked-effect import, timelines, appearance composition, transparent effects, camera, preparation, GPU renderer, input, audio. |
| `src/Engine.ShaderCompiler` | Build-time HLSL to DXIL and SPIR-V with SDL_shadercross. Not referenced at runtime. |
| `src/Engine.Viewer` | Internal host: capture, window, smokes. Not a supported product CLI. References simulation only for the yard scenes. |
| `tests/Engine.Multimedia.Tests` | TUnit tests and committed fixture packages. |
| `benchmarks/Engine.Benchmarks` | BenchmarkDotNet CPU benchmarks and frame measurement on a real device. |
| `dependencies/sprite-bench.json` | Pinned producer URL, revision, package schema and baked effect schema. |

## Commands

Run from `engine/` in PowerShell 7.

```powershell
dotnet build -c Release Engine.slnx
dotnet test --solution Engine.slnx -c Release
dotnet run -c Release --project src/Engine.Viewer -- info
dotnet run -c Release --project src/Engine.Viewer -- capture --scene overhead --out ../artifacts/greenfield/m054/overhead --frames 11
dotnet run -c Release --project src/Engine.Viewer -- window --scene oblique
dotnet run -c Release --project src/Engine.Viewer -- input-smoke --out ../artifacts/greenfield/m054/input-smoke.json
dotnet run -c Release --project src/Engine.Viewer -- audio-smoke --out ../artifacts/greenfield/m054/audio-smoke.json
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- gpu --out ../artifacts/greenfield/m054/gpu-measurement.json
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- --filter '*' --artifacts ../artifacts/greenfield/m054/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- --filter '*CharacterBenchmarks*' --artifacts ../artifacts/greenfield/m055/benchmarkdotnet
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- gpu --backend vulkan --out ../artifacts/greenfield/m055/gpu-vulkan.json
dotnet run -c Release --project src/Engine.Viewer -- capture --scene rain --out ../artifacts/greenfield/m057/rain --frames 45
dotnet run -c Release --project src/Engine.Viewer -- window --scene rain
dotnet run -c Release --project src/Engine.Viewer -- capture --scene smoke --out ../artifacts/greenfield/m057/smoke --frames 75
dotnet run -c Release --project src/Engine.Viewer -- window --scene smoke
dotnet run -c Release --project src/Engine.Viewer -- present-check --backend vulkan --out ../artifacts/greenfield/m057/present-vulkan.json
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- gpu-effects --backend vulkan --out ../artifacts/greenfield/m057/gpu-effects-vulkan.json
dotnet run -c Release --project benchmarks/Engine.Benchmarks -- --filter '*EffectBenchmarks*' --artifacts ../artifacts/greenfield/m057/benchmarkdotnet
tests/fixtures/production/regenerate.ps1
```

The appearance GPU tests write frame sheets to `artifacts/greenfield/m055/frames/<backend>/` and the effect tests to `artifacts/greenfield/m057/frames/<backend>/` (ignored output).

`present-check` is specialized qualification for changes to the target format, composition or presentation: it shows a mixed frame and compares the pixels on the desktop with the offscreen readback. It needs Windows and an unlocked, unobstructed, standard-dynamic-range desktop, and exits 1 on a mismatch or an unpresented frame.

`ENGINE_GPU_BACKEND=direct3d12|vulkan` selects the backend used by the tests; `--backend` does the same for the viewer and the frame measurement. Native tests need a real GPU and fail without one. `input-smoke` also checks real focus loss and return by giving the focus to a second window of its own; it exits 3 when keys and pointer pass but the session cannot grant keyboard focus, so text and focus could not be exercised. Start it from an interactive terminal: a background process is refused the foreground.

### Validation selection

Commands above are available capabilities, not a mandatory sequence. Follow [validation policy](validation.md). Retain the TUnit input behavior tests and native SDL queue round-trip as durable regression coverage; the latter initializes SDL without video or audio and does not require foreground focus. The viewer's interactive `input-smoke` is specialized qualification, selected for changes affecting native input, window/focus lifecycle, relevant SDL dependencies or applicable release qualification. It is not a default automated test or a gate for unrelated simulation or appearance work. Apply the same change-impact principle to device audio, captures, benchmarks and fixture regeneration. Real offscreen GPU tests remain meaningful durable integration coverage on a capable host; select them when affected, not as an unconditional cross-subsystem gate. Preserve M054 historical evidence and explicit active obligations.

## Dependencies

Versions are pinned in `engine/Directory.Packages.props`: SDL3-CS 3.4.20 (edwardgushchin) with its Windows runtime (SDL 3.4.20), Windows Mixer (SDL_mixer 3.2.4) and, for the build only, Windows Shadercross; StbImageSharp for PNG decoding. `NativeVersions.Query()` reports what is actually loaded.

`MIX_LoadRawAudio` is declared by the engine: the 3.2.4.15 binding takes `in IntPtr` where C takes `const SDL_AudioSpec*`. Recheck on upgrade.

## Timelines, playback and events

`SpriteTimeline` keeps the producer's authored schedule; nothing is inferred from a frame rate and no images are interpolated. Sampling takes the last frame whose timestamp is not after the position. Before zero the first frame holds; a loop wraps (its duration is frame zero); a one-shot holds its terminal sample from its duration on; a static package is frame zero. `FrameAtProgress` samples a normalized value independently of any clock.

`Playback` is a pure function of a caller-supplied presentation clock (origin, position, rate), so offscreen instances need no ticks. Pause, resume, seek and rate changes are relative to the given time. Reverse playback is rejected.

Events are presentation only. `EventsBetween(previous, current)` yields occurrences in `(previous, current]` of unwrapped clip time over every loop cycle; an event authored at a loop's endpoint occurs at each multiple of the duration, before the next cycle's time-zero events. `AppearanceInstance.EventsSince(now)` remembers the last queried position: starting at zero includes time-zero events, starting later or seeking replays nothing, and progress-driven sampling reports none. A long unqueried gap reports every occurrence in it; `Seek` to discard them.

## Appearance composition

`AppearanceDefinition.Prepare` takes components (body, clothing, equipment, or a whole object), their variants and each variant's package per motion, and resolves every name and convention once. Indices from `ComponentIndex`, `VariantIndex` and `MotionIndex` are what recurring code uses. `AppearanceInstance` is the per-entity state: selection, visibility, motion, clock, position, scale, facing (top-down yaw or produced oblique direction), orientation and palette. All selected components share these and one sampled frame; packages keep their own registration, so no root or partition offset is applied twice. The game decides what is worn and what plays.

A selection of two or more components is valid only if one compatibility set is declared by every instance of every selected package (pairwise overlap is not enough) and the packages agree on clip identity and start, pixel scale, elevation, depth range, lighting, views, orientations, asset/composition kind, timing, events and synchronization. Values are compared structurally, never as joined text. This compares published metadata and the author's assertion; it is not a proof that pixels fit. A prepared definition copies the component, variant and clip lists it is given, and the collections exposed by definitions, packages, timelines and material tables are read-only. Image pixel buffers (`RgbaImage.Pixels`) stay ordinary arrays and must not be modified. Failures name the components and differing fields (`appearance.compatibility.set`, `.motion`, `.conventions`, `appearance.motion.missing`) and leave the instance unchanged. No other animation is ever substituted. A compatible replacement continues at the current phase; hidden components stay selected.

`SelectVariants(seed, motions)` draws one weighted variant (or none, with `NoneWeight`) per component from a process-independent hash, backtracking to a choice that is compatible for the listed motions.

## Synchronized interactions

Concurrent playback needs no shared contract. A synchronized interaction has one `SharedTimeline`, owned by the game: `new SharedTimeline(now, time, rate)`, with `Pause`, `Resume`, `Seek` and `SetRate` acting on every participant. `TryJoin(motion, setId, role, anchor, timeline, now)` follows an authored membership: the clip position is always `timeline.TimeAt(now) - startSeconds`, whatever the participant's sampling rate, so offsets hold through pauses, rate changes and seeks. Before the offset the first frame holds; a timeline created with a later clock value schedules a start.

While joined, the instance's own `Pause`, `Resume`, `Seek`, `SetRate` and `SetProgress` throw `sync.controlled`; `Play` leaves the interaction. A variant replacement must keep the same membership offset and placement or is rejected with `sync.membership.changed`. Events passed over by a shared seek are not replayed; after seeking back before them they are reported again when time passes them. Joining late does not replay either.

A standalone (asset) package is placed at `anchor + position * scale` in the produced orientation matching its authored rotation (`sync.orientation.unavailable` if the profile has none). A composed package is already placed: it only takes the anchor, and its package-wide time is `T - sync start + clip start` at shared time T. Without a matching membership `TryJoin` returns false and changes nothing; play concurrently or show a static target. There is no contact solving, and the shared frame has a position but no facing of its own.

## Recoloring

Recolorable materials are identified by declaration identity, never by color or package-local number. At load, local ids are remapped to dense indices of the atlas's `MaterialTable` and stored in an R8G8 array that holds only recolorable sprites. A `PaletteSet` holds one sRGB tint per (palette, material); palette zero is the identity; an instance selects a palette. The fragment shader decodes the sRGB color, multiplies the linear tint and encodes again, only for a nonzero id with a set tint. Other pixels keep their produced bytes; alpha and depth never change. A changed set uploads one small storage buffer; textures are never duplicated or touched.

## Allocation

After capacity is reached, effect submission and preparation and the renderer's submission of prepared frames, mixed or not, are also hot paths with a zero budget; tests assert it, including window presentation. After capacity is reached, appearance resolution, sampling, event queries, variant, visibility and palette changes, `TryJoin` and `FramePreparer` work allocate no managed memory; this is asserted by a test and reported by `CharacterBenchmarks`. Loading, spawning, `SelectVariants`, capacity growth and thrown diagnostics allocate. Native submission is measured separately (`managedBytesPerSubmission` in the frame measurement; 0 on the delivery host, not a guarantee).

## Lifecycle

Nothing initializes SDL implicitly; package loading, camera, preparation and actions are pure managed code. `SdlRuntime` reference-counts subsystems and the last disposal calls `SDL_Quit`. `GraphicsDevice` owns the device and counts live GPU objects (`LiveResources`); `SpriteRenderer`, `RenderTarget` and `GameWindow` release theirs, including after partial construction failures. `AudioEngine` owns its sounds and tracks, which can also be disposed individually. Failures throw `MultimediaException` with a stable `Code`. Graphics and input calls belong on the thread that created the device or window.

## Sprite packages

Only producer schema 3 as published at the pinned revision, orthographic, with color and depth channels. Loading validates manifest references, tuple closure, path confinement, dimensions, binary coverage equal in both channels, zero depth in uncovered pixels and a zero blue depth channel, and decodes everything up front. It also imports and validates the frame schedule, events, orientations, resolved profile with lighting, per-instance compatibility sets, clip and synchronization, and the optional recolor dictionary and rasters. Earlier schema-3 manifests without these fields are rejected (`asset.manifest.invalid`); regenerate them. PNGs must be RGBA8; bytes are used as stored, with no color conversion or premultiplication.

Depth: `q = 256 R + G`, `d = depthMin + q / 65535 * (depthMax - depthMin)`, larger is nearer.

## Camera, placement and compatibility

`Camera(azimuth, elevation, pixelsPerUnit)` with `Target` (world point at the viewport center) and `Zoom`. The basis is `C` toward the camera, `R` screen right, `U = C x R`; screen `x = dot(P - target, R)`, `y = -dot(P - target, U)`, times `ppu * zoom`. Exact top-down at azimuth 0 gives `R = +X`, screen down `= +Z`. `WorldToScreen`, `ScreenToViewPlane` and `ScreenToGround` are the forward and inverse mappings.

A `SpriteInstance` places a package origin in the world. Layers baked into a package keep their own offsets; manifest instance roots are never added again. Sprite depth is `dot(position - target, C) + scale * d`.

| Rule | Code when violated |
|---|---|
| Package `pixelsPerUnit` equals the camera's (zoom is separate) | `scene.incompatible.scale` |
| Package elevation equals the camera's | `scene.incompatible.elevation` |
| Without an explicit `Direction`, a view with the camera azimuth must exist | `scene.incompatible.view` |
| `YawDegrees` only at elevation +90 (counter-clockwise on screen) | `scene.incompatible.yaw` |
| `Scale` is uniform and positive | `scene.scale` |

An explicit `Direction` of another azimuth at the same elevation shows the object facing differently. It is not checked against the camera azimuth.

## Composition

All packages given to `SpriteRenderer` reside in one color and one depth `Texture2DArray` sharing a shelf-packed layout (material-id rasters in a third, separately packed one), so the opaque sprites of a frame are one instanced draw of one quad per non-empty layer (see Transparent effects for blended ones). The fragment shader picks the texel under the pixel center, discards uncovered texels and writes depth; the test is strictly greater into D32 float.

Draw order is the tie rank: higher layer priority, then ascending qualified layer id, then ascending instance id. Priority never overrides unequal depth.

Precision: each frame maps the conservative depth extent of its instances, plus one unit of margin, to `[0, 1]`. Equal stored `q` in one package at one transform yields identical GPU depth, so ties resolve by rank. Depths from different packages or origins are compared as computed floats: values closer than float precision (about `span * 6e-8` units) may tie or order either way, and positions that are mathematically coplanar in an oblique view may differ in the last bit.

`FramePreparer` is the reusable form of preparation: `Begin`, `Add` / `AppearanceInstance.AddTo`, `Complete`, then `SpriteRenderer.Render(target, frame)`. The list overload of `Render` reuses one preparer owned by the renderer, so both forms are suitable for recurring frames. A rejected `Add` or `AddTo` invalidates the frame: further submissions, `Complete` and every result throw `scene.frame.rejected` until the next `Begin`.

`SpritePreparer.Prepare` is a one-shot convenience for tools and tests. It allocates a preparer and a result on every call and must not be used in recurring frame preparation.

Interactive and offscreen use the same `Render` into a `RenderTarget`; a window only adds a nearest-filtered blit of that target to the swapchain. `ReadPixels` and `FrameCapture` produce PNG images and numbered sequences. Offscreen still needs a GPU.

### Production lattice registration (M063)

A producer composes modules of one production profile on a common raster: each origin rounds to a whole pixel (`floor(p + 0.5)`) from one double precision projection. A `StaticSpriteField` reproduces this for its own placements that are unrotated, unscaled and lie on that lattice (their projection is within 1/64 pixel of a whole pixel relative to the world origin). Their pixel positions are kept as integers, one shared sub pixel phase follows the camera, and the fragment shader selects the source texel from the screen pixel, so joins neither open nor overlap under pan, odd or even viewports and fractional zoom. Depth is still the physical placement depth plus the decoded local depth; no geometry is snapped. Everything else (ordinary `SpriteInstance` submissions, moving sprites, yawed, scaled or off lattice placements) is drawn as before and has no such guarantee. Registered and unregistered sprites can therefore differ by up to a pixel where they touch.

Fractional placement samples each sprite independently and need not match a voxel rerasterization. Coincident surfaces in different partitions resolve by the tie rank, or by the last bits of their computed depths (see Precision above), which can differ from the color a producer's single combined raster chose at the same depth. The registration check accepts such a pixel only when it shows another candidate's own sample within twice that precision of the winner; every other difference is reported as unexplained.

## Transparent effects

For flat, partially transparent visuals: rain, splashes, smoke puffs and other baked flip-books. Particle evaluation belongs to offline authoring; the engine has no emitter, particle lifecycle or imported emitter behavior. The game spawns, moves, times and expires effects in its own C#.

### Visuals

`EffectVisual.Create(name, pixelsPerUnit, elevationDegrees, viewAzimuths, timeline, images, orientationCount)` prepares an immutable visual. Images are straight-alpha sRGB RGBA8 crops, each with the offset of its top-left from the effect origin in sprite pixels, ordered view, then orientation, then frame. The timeline is an ordinary `SpriteTimeline`. Input pixels are copied; an image without coverage takes no atlas space. Invalid input fails with `effect.invalid`. Offsets and edges are limited to 16384 px.

This is separate from sprite packages: the importer still requires binary coverage and depth, and effects never enter the color/depth pages. `RendererOptions.Effects` names the visuals to make resident in one RGBA8 texture array (`SpriteRenderer.Effects`, an `EffectAtlas`). Without any, the renderer creates no transparency resource.

### Submission

`FramePreparer(atlas, renderer.Effects)` accepts `AddEffect(in EffectInstance)` beside `Add`. An `EffectInstance` is a value: numeric `Id`, visual, world position, `Frame` (usually `visual.Timeline.FrameAt(age)`), `Orientation`, optional `Direction`, `YawDegrees`, uniform `Scale` and `Opacity` in [0, 1]. Nothing is retained and nothing ticks offscreen. View, pixel scale, elevation and top-down-only yaw follow the camera rules above. Invalid submissions reject the frame as sprites do, with `scene.opacity`, `scene.instance.duplicate` (ids are unique among the effects of a frame), `asset.selection.range`, `atlas.not-resident` and the placement codes. A frame containing effects can only be rendered by the renderer whose effect atlas it used.

### Depth and order

An effect is flat: every pixel has the depth of its position, `dot(position - target, C)`. It is drawn only where strictly nearer than the opaque sample, so opaque wins equal depth, and it writes no depth. Effects blend farthest first; equal depths by ascending id, so the larger id is on top. Submission order never matters. A baked volume flattened this way cannot interleave per pixel with objects that intersect it.

The frame's depth interval is derived from opaque sprites only, so their depth mapping and ties are the same with and without effects. An effect outside the interval is clamped to it, which changes no comparison. "Equal" means equal computed floats, with the precision limits given under Composition; oblique positions that are coplanar on paper may differ in the last bit.

### Color

Composition is source-over in linear light; alpha is linear coverage and `Opacity` multiplies it. A frame with visible effects draws opaque sprites as before into a second RGBA8 attachment, accumulates effects premultiplied and linear in an R16G16B16A16_FLOAT layer that shares the depth buffer, and composites both into the target as straight-alpha sRGB. Pixels without an effect contribution are copied byte for byte. Elsewhere the opaque or clear color is read as straight sRGB with linear alpha; color under zero alpha is not preserved there. `ReadPixels` stays straight-alpha sRGB and presentation blits those bytes unchanged.

A frame without a visible effect (none submitted, or all empty or at zero opacity) takes the opaque path into the target with no extra pass. Against a double-precision reference, tests hold one contribution within 1 level and four within 2 (below a quarter alpha, premultiplied linear contribution within 2/255). No bound is claimed for arbitrarily long stacks.

Each nonempty class is one instanced draw, plus one composite draw when effects are visible: at most three draws.

### Resources

`SpriteRenderer.Resources` reports atlas, effect texture and retained instance, effect and palette buffer bytes; each buffer has an upload transfer buffer of the same size. Effect instances are 64 bytes; buffers grow to powers of two and are not shrunk. `RenderTarget.TransparencyBytes` is 12 bytes per pixel, allocated by the first frame with visible effects and kept until the target is disposed. `FramePreparer.EffectCapacity` is the retained CPU capacity. `FrameStats` adds `Effects`, `EffectQuads` and `EffectBytes`.

### Baked producer effects

`BakedEffectPackage.Load(directory)` reads the producer's offline package, `schemaVersion` 1 and kind `baked_particle_effect` ([producer contract at the pinned revision](https://github.com/carlrabbit/ai-sprite-asset-bench/blob/fd6d39d438e499c2a6ab88c82a9591c2c7ed16b3/docs/PARTICLES.md#baked-effect-production-m0027)), into an ordinary `EffectVisual`. It is import only: no particle data, emitter or evaluator, and nothing of the producer at runtime. The producer's resource packages (`particle_visual`, `particle_effect`) are not read.

- Checked: orthographic projection, units, sRGB, linear source-over and straight alpha; the resolved profile; one sequence for every orientation and view; frame indexes, times and durations; `once` or `loop`; `playSeconds` equal to the summed durations; integer offsets and canvas sizes; 8-bit RGBA images of the stated size under package-relative paths. Failures use the importer's `asset.*` codes.
- `Views` index `EffectInstance.Direction` and `Orientations` index `EffectInstance.Orientation`; with `Direction` unset the view matching the camera azimuth is chosen. The camera must have the baked `pixelsPerUnit` and elevation.
- Time zero is the producer's `fromSeconds`, and frame boundaries are the running sum of the produced (APNG-rounded) durations. A loop wraps at `playSeconds`. A one-shot keeps its last frame's hold through one closing timeline entry with the same image, so `Visual.FrameCount` is `SourceFrameCount` + 1 and it has played once its age reaches `Visual.Timeline.DurationSeconds`. The game decides to remove or restart it.
- Images keep their straight alpha and the union canvas of their sequence. An empty frame keeps its time and draws nothing.
- `Context` (subject, animation, pose, duration) is provenance for registration. The engine does not evaluate it: a game that composes an effect baked against a subject (the producer's moving steam valve, for example) matches pose, time, orientation and origin itself. The bake hides particles behind that subject only as it was evaluated; there is no arbitrary depth interleaving.

The committed example is the producer's smoke plume with its `review` profile (two views, two orientations, 66 frames, 5.4833 s once). The viewer's `smoke` scene places it behind, in front of and beside an opaque figure baked at the same 100 px per unit and elevation 20 (`SmokeStacks`). The rain streak and splash (`RainEffects`) and the mathematical test visuals remain synthetic.

## Input

`SdlInputSource` translates SDL events into `InputEvent`s, which carry the SDL event timestamp (not presentation or simulation time). `InputState` keeps held state and accumulates press/release counts, pointer and wheel deltas and text until `BeginFrame`. `ActionResolver` maps events to typed button, axis and delta actions per context. Consumed (`UiCapture`) and text-entry presses never start actions; releases are never consumed. Automated players use `Press`, `Release`, `SetAxis` and `AddDelta`.

Transitions:

- Turning capture or text entry on releases the held controls of the consumed class (text entry consumes keys only). Semantic presses and axes are not affected. Turning it off restores nothing: a control still down must be pressed again, and key repeats do not count.
- Focus loss releases everything, semantic input included. Input already received in that frame is still delivered.
- A context switch releases everything and discards undelivered press counts, deltas and text. The next frame reports exactly one release for each action the previous frame showed as held, and nothing else from the old context.
- `InputState` is raw device state and is not affected by capture, text entry or context.

## Audio

`AudioEngine.OpenDevice()` plays on the default endpoint; `CreateOffline()` mixes float PCM into memory with `Render(frames)`. Sounds are reusable across tracks. Audio is presentation only.

The engine owns every `Sound` and `AudioTrack` it creates. Dispose them when no longer needed; disposing the engine releases whatever is left, and disposing anything twice is harmless. A track plays only sounds of its own engine (`audio.ownership` otherwise). Disposing a sound stops and detaches every track it is assigned to, whether or not that track is playing; the track stays usable. Disposing a track leaves its sound loaded. `LiveSounds` and `LiveTracks` report what is held. Not thread safe.

## Fixtures and regeneration

`tests/fixtures/packages` holds complete producer packages (about 11 MB):

- M054 scenes at 32 px per unit: humanoid overhead (11-frame reach) and oblique, escarpment modules and combined, meadow columns and combined.
- `layer_*`: independently produced body, clothing (two variants) and equipment of one adult, their combined reference, a static body and a composition with different clip starts (80 px per unit, elevation 25).
- `tint_*`: recolorable figure with and without neutral detail, the same figure painted in the tint colors, and a swatch using one of the materials under another local id (elevation 20).
- `cupboard_*`: actor (16 fps), cabinet, locker and looping rattle (10 fps), an unrelated wave and the coordinated composition (side view, 50 px per unit).

All but the M054 profiles and `production/swatch.ts` are the producer's own reference sources and profiles. `provenance.json` records producer revision, tool versions and every command. `regenerate.ps1` needs git, Bun and Blockbench (it opens the editor). Each run clones the pinned revision into its own new temporary directory and removes only that; `-Checkout <path>` clones from a local repository, which is only read. Regeneration at the M055 pin reproduced the six M054 packages' color and depth bytes; cross-host byte identity is not promised. Changing the pin is an explicit edit of `dependencies/sprite-bench.json` followed by regeneration and tests.

`tests/fixtures/effects` holds the baked smoke plume and its opaque companion sprite (the producer's `visitor` under `production/effect-profiles.ts`), about 0.5 MB, with their own `provenance.json`: revision, tool versions, selected profiles, commands, and file counts, manifest hashes and content digests. `production/regenerate-effects.ps1` regenerates both with the same tools and isolation as above; `-Checkout` works likewise.

The pin moved to `fd6d39d` for baked effects. `packages/provenance.json` still records `e6aa0e994b4fd7b61f200fc6ac11a19c75992e5d`, where those packages were produced; regeneration of all 23 into a scratch directory at the new pin was byte-identical to them.

## Performance measurement coverage

Follow [performance engineering](performance.md) for new or changed hot paths. M054 CPU benchmarks use BenchmarkDotNet MemoryDiagnoser for sprite preparation (overhead 100/2,000 and oblique 100/1,000 instances) and package loading. Preparation setup is outside the measured operation. The GPU measurement uses 60 warm-up and 300 measured frames and reports median, P95 and maximum preparation, submission and submit-to-fence timings, plus texture and instance-data volume. It waits for completion each frame; this is isolated device evidence, not normal asynchronous game-loop latency. Instance bytes are not managed allocations. The M054 GPU measurement does not report managed allocations per frame, GC collections or pauses, or P99 latency. Extend allocation and resource evidence, including sustained-loop allocation measurements where consequential, when next changing renderer hot paths; define workload-specific budgets in that delivery. On the shared development machine, timing and GC frequency/pause measurements are diagnostic only; controlled timing qualification is separately planned. Texture and instance-data sizes remain useful deterministic workload metrics. Existing M054 results remain historical evidence.

## Limitations

Windows x64 only; Linux and NativeAOT are unqualified. No GPU timestamps (completion is timed by fence). Static residency: every frame of every loaded package, including every variant, is uploaded at construction, one mip level, no streaming. Only sprites of a `StaticSpriteField` are culled ([terrain content](terrain-content.md)); ordinary submissions are not. All layers of an instance share one transform. Blending exists only for flat effects: no transparent sprite-package materials, additive or other blend modes, particle simulation, rigs or IK, lighting, game UI or gamepad input. At most 64 compatibility sets per definition and 65535 materials per atlas. Audibility of device playback is not measured. Known defect: on Vulkan (Intel UHD 620) the first frame with effects on a new renderer and target can occasionally appear without them; accepted by owner as non-blocking, tracked in [issue #36](https://github.com/carlrabbit/dotnet-ai-first-2d-game-engine/issues/36); subsequent frames correct in observed cases, recurrence on target recreation or buffer growth unqualified. See `.execution/M057.md`. A baked effect uploads every view, orientation and frame: the smoke example takes 32 MiB of effect texture (two 2048² pages) from under 0.5 MB of PNG. Symbolic links inside a package directory are not rejected. The one-shot `SpritePreparer.Prepare` allocates more than it did in M054.

Registered comparisons with a producer combined render are exact only on a common lattice and encoding; fractional placement, rotation and resampling are not claimed to match. Coincident surfaces in different partitions resolve by the tie rank.

## Delivery findings
M054 accepted 2026-12-25. Producer CLI profile selection and coincident-surface ordering are tracked in [sprite bench #35](https://github.com/carlrabbit/ai-sprite-asset-bench/issues/35). Intentional overlays may need explicit composition semantics; no near-depth tolerance or bias is currently promised. Retain native ABI tests on SDL upgrades. Native foreground/focus qualification requires an interactive desktop; unattended offscreen and offline tests remain independent of foreground focus.

M055 accepted 2026-12-26 (PR #33). At the tested frames, views and lattice, engine composition of independently produced layers matches the producer's combined render pixel for pixel, the cupboard participants match the coordinated composition at four shared times, and tinted pixels differ from the painted reference by at most 1 channel level. Depth priority still decides only between equal stored codes; author covering layers geometrically proud.

M055 reported 114 tests passing on each D3D12 and Vulkan; warmed appearance resolution and preparation report zero managed bytes at 100, 1000 and 5000 characters. One draw for 15000 quads. Timing is descriptive on shared development hardware, not a gate. M054 input qualification retained for unchanged input code; M055 unattended text/focus checks were not exercised. Demo caller-side list allocations and one-shot preparation allocations are outside the reusable preparation result. See `.execution/M055.md` for evidence and limitations.

M057 accepted 2026-12-26 (PR #34): 135 tests on each of D3D12 and Vulkan, opaque captures byte-identical to the M055 baseline, on-screen color matching readback on both, and zero managed bytes over sustained rain workloads. See `.execution/M057.md`.

Planner acceptance: retain opaque-only depth normalization and clamp effect depths outside the interval while sorting by actual depth. Separate RGBA8 opaque and RGBA16F premultiplied effect attachments preserve opaque bytes; additional 12 bytes/pixel retained after first effect frame, at most three draws. Reported zero recurring managed allocations includes caller, preparation and submission at 1,000/10,000 effects and mixed workload; 100,000 characterization only. Native failure injection incomplete for lazy attachments/buffers and unsupported format. Planner reviewed source and reported evidence, not independent native execution.

M057 A01 accepted 2026-12-26: combined M056/M057 Release build without warnings, 233 tests passed in final runs on each backend (Vulkan intermittent first-use defect separately tracked), genuine smoke bake and opaque companion at producer pin fd6d39d438e499c2a6ab88c82a9591c2c7ed16b3, 23 existing physical packages regenerated byte-identically. Native smoke captures matched across backends. Owner accepts observed single-frame visual defect without correction; no root cause established or broader reliability claim. Planner reviewed source and reported evidence, not independent execution.

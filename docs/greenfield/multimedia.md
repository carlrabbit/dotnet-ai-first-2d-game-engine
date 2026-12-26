# Multimedia subsystem

Operative contract for `engine/` multimedia, delivered by [M054](../milestones/MILESTONE-054-extended-2d-multimedia-foundation.md). Scope and authority follow [greenfield engineering](engineering.md). It has no dependency on simulation or legacy projects.

## Layout

| Path under `engine/` | Content |
|---|---|
| `src/Engine.Multimedia` | Library: package import, camera, preparation, GPU renderer, input, audio. |
| `src/Engine.ShaderCompiler` | Build-time HLSL to DXIL and SPIR-V with SDL_shadercross. Not referenced at runtime. |
| `src/Engine.Viewer` | Internal host: capture, window, smokes. Not a supported product CLI. |
| `tests/Engine.Multimedia.Tests` | TUnit tests and committed fixture packages. |
| `benchmarks/Engine.Benchmarks` | BenchmarkDotNet CPU benchmarks and frame measurement on a real device. |
| `dependencies/sprite-bench.json` | Pinned producer URL, revision and package schema. |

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
tests/fixtures/production/regenerate.ps1
```

`ENGINE_GPU_BACKEND=direct3d12|vulkan` selects the backend used by the tests; `--backend` does the same for the viewer and the frame measurement. Native tests need a real GPU and fail without one. `input-smoke` also checks real focus loss and return by giving the focus to a second window of its own; it exits 3 when keys and pointer pass but the session cannot grant keyboard focus, so text and focus could not be exercised. Start it from an interactive terminal: a background process is refused the foreground.

### Validation selection

Commands above are available capabilities, not a mandatory sequence. Follow [validation policy](validation.md). Retain the TUnit input behavior tests and native SDL queue round-trip as durable regression coverage; the latter initializes SDL without video or audio and does not require foreground focus. The viewer's interactive `input-smoke` is specialized qualification, selected for changes affecting native input, window/focus lifecycle, relevant SDL dependencies or applicable release qualification. It is not a default automated test or a gate for unrelated simulation or appearance work. Apply the same change-impact principle to device audio, captures, benchmarks and fixture regeneration. Real offscreen GPU tests remain meaningful durable integration coverage on a capable host; select them when affected, not as an unconditional cross-subsystem gate. Preserve M054 historical evidence and explicit active obligations.

## Dependencies

Versions are pinned in `engine/Directory.Packages.props`: SDL3-CS 3.4.20 (edwardgushchin) with its Windows runtime (SDL 3.4.20), Windows Mixer (SDL_mixer 3.2.4) and, for the build only, Windows Shadercross; StbImageSharp for PNG decoding. `NativeVersions.Query()` reports what is actually loaded.

`MIX_LoadRawAudio` is declared by the engine: the 3.2.4.15 binding takes `in IntPtr` where C takes `const SDL_AudioSpec*`. Recheck on upgrade.

## Lifecycle

Nothing initializes SDL implicitly; package loading, camera, preparation and actions are pure managed code. `SdlRuntime` reference-counts subsystems and the last disposal calls `SDL_Quit`. `GraphicsDevice` owns the device and counts live GPU objects (`LiveResources`); `SpriteRenderer`, `RenderTarget` and `GameWindow` release theirs, including after partial construction failures. `AudioEngine` owns its sounds and tracks, which can also be disposed individually. Failures throw `MultimediaException` with a stable `Code`. Graphics and input calls belong on the thread that created the device or window.

## Sprite packages

Only producer schema 3, orthographic, with color and depth channels. Loading validates manifest references, tuple closure, path confinement, dimensions, binary coverage equal in both channels, zero depth in uncovered pixels and a zero blue depth channel, and decodes everything up front. PNGs must be RGBA8; bytes are used as stored, with no color conversion or premultiplication.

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

All packages given to `SpriteRenderer` reside in one color and one depth `Texture2DArray` sharing a shelf-packed layout, so a frame is one instanced draw of one quad per non-empty layer. The fragment shader picks the texel under the pixel center, discards uncovered texels and writes depth; the test is strictly greater into D32 float.

Draw order is the tie rank: higher layer priority, then ascending qualified layer id, then ascending instance id. Priority never overrides unequal depth.

Precision: each frame maps the conservative depth extent of its instances, plus one unit of margin, to `[0, 1]`. Equal stored `q` in one package at one transform yields identical GPU depth, so ties resolve by rank. Depths from different packages or origins are compared as computed floats: values closer than float precision (about `span * 6e-8` units) may tie or order either way, and positions that are mathematically coplanar in an oblique view may differ in the last bit.

Interactive and offscreen use the same `Render` into a `RenderTarget`; a window only adds a nearest-filtered blit of that target to the swapchain. `ReadPixels` and `FrameCapture` produce PNG images and numbered sequences. Offscreen still needs a GPU.

Fractional placement samples each sprite independently and need not match a voxel rerasterization. Coincident surfaces in different partitions resolve by the tie rank, which can differ from the color a producer's single combined raster chose at the same depth.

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

`tests/fixtures/packages` holds complete producer packages (about 7 MB, 32 px per unit): humanoid overhead (11-frame reach) and oblique, escarpment modules and combined reference, meadow columns and combined reference. `provenance.json` records producer revision, tool versions and commands; `production/profiles.ts` holds the authored profiles. `regenerate.ps1` needs git, Bun and Blockbench. Each run clones the pinned revision into its own new temporary directory and removes only that; `-Checkout <path>` clones from a local repository, which is only read. On the delivery host it reproduced the committed bytes exactly. Cross-host byte identity is not promised. Changing the producer pin is an explicit edit of `dependencies/sprite-bench.json` followed by regeneration and tests.

## Performance measurement coverage

Follow [performance engineering](performance.md) for new or changed hot paths. M054 CPU benchmarks use BenchmarkDotNet MemoryDiagnoser for sprite preparation (overhead 100/2,000 and oblique 100/1,000 instances) and package loading. Preparation setup is outside the measured operation. The GPU measurement uses 60 warm-up and 300 measured frames and reports median, P95 and maximum preparation, submission and submit-to-fence timings, plus texture and instance-data volume. It waits for completion each frame; this is isolated device evidence, not normal asynchronous game-loop latency. Instance bytes are not managed allocations. The M054 GPU measurement does not report managed allocations per frame, GC collections or pauses, or P99 latency. Extend allocation and resource evidence, including sustained-loop allocation measurements where consequential, when next changing renderer hot paths; define workload-specific budgets in that delivery. On the shared development machine, timing and GC frequency/pause measurements are diagnostic only; controlled timing qualification is separately planned. Texture and instance-data sizes remain useful deterministic workload metrics. Existing M054 results remain historical evidence.

## Limitations

Windows x64 only; Linux and NativeAOT are unqualified. No GPU timestamps (completion is timed by fence). Static residency: every frame of every loaded package is uploaded at construction, one mip level, no streaming or culling. All layers of an instance share one transform. No animation system, lighting, particles, game UI or gamepad input. Audibility of device playback is not measured. Symbolic links inside a package directory are not rejected.

## Delivery findings
M054 accepted 2026-12-25. Producer CLI profile selection and coincident-surface ordering are tracked in [sprite bench #35](https://github.com/carlrabbit/ai-sprite-asset-bench/issues/35). Intentional overlays may need explicit composition semantics; no near-depth tolerance or bias is currently promised. Retain native ABI tests on SDL upgrades. Native foreground/focus qualification requires an interactive desktop; unattended offscreen and offline tests remain independent of foreground focus.

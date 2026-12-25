# Milestone — Extended-2D Multimedia Foundation

**ID:** M054
**State:** complete
**Type:** feature

## Implementation responsibility
Own the coherent delivery; use the planning context to investigate and adapt technical choices, preserve outcomes and record consequential deviations. No live planner required.

## Goal and architecture
Retained C# SDL3 GPU/window/input and SDL3_mixer foundation using edwardgushchin/SDL3-CS, offline SDL_shadercross. Independent of simulation and legacy engine. Same renderer for interactive and offscreen capture; headless simulation need not initialize graphics. Follow [greenfield engineering authority](../greenfield/engineering.md). SDL was selected over MonoGame for explicit GPU control, independent offscreen operation and readback, not measured superiority. Recommend instanced quads with registered color/depth textures, point sampling of depth and coverage, fragment depth output and a depth attachment; use stable tie ordering without depth bias. Texture arrays or atlases are candidates, not mandated. Avoid one draw per instance in representative repeated-sprite workloads; report actual batching and texture residency. No generic backend abstraction. Pin compatible managed/native packages and report loaded versions. Verify ABI, resource ownership, event union and shader compilation. 

Producer external checkout pinned to carlrabbit/ai-sprite-asset-bench revision 90d93d43195017224de750628af363cf1e5d159d, schema 3. Track URL/revision/schema, preserve unrelated checkout, regenerate via existing CLI and authored profiles, retain compact complete packages and provenance. Runtime/tests/benchmarks need no producer. Production parameters selectable; existing MB sizes not requirements. Use actual profile and registered color/depth PNGs, signed crop offsets, four-index tuples and empty entries. Decode q=256R+G and d=min+q/65535*(max-min), no sRGB conversion/premultiplication/interpolation of packed depth. Larger d nearer camera. Orthographic camera C toward camera, R right, U=C cross R, projected x=dot(P-O,R)*ppu, y=-dot(P-O,U)*ppu; world depth is dot(P-O,C)+s*d for local depth d and uniform scale s; convert to a common camera-relative GPU depth interval. Exact top-down at azimuth zero has C=(0,1,0), R=(1,0,0), U=(0,0,-1). Avoid double placement for baked partitions/root motion. Top-down yaw rotates registered channels about origin; oblique uses produced views. Reject incompatible inputs explicitly. Equal quantized depth higher layer priority then ascending qualified ID; stable independent-instance tie; no priority bias over unequal depth. Document finite GPU precision. Fractional placement need not match voxel rerasterization. Engine owns packing; no runtime voxel reconstruction.

Producer references at the pinned revision: src/preview/production.ts, integration/groups/production.ts, integration/groups/terrain.ts, productions/motion_reference/humanoid.ts, productions/terrain_reference/grid/meadow.ts and productions/terrain_reference/rock/escarpment.ts. Use bun install --frozen-lockfile and bun run asset -- help produce; produce --source ... --asset ... --profile ... --out ... with existing parent and new destination; batch where useful. Preserve exact profile source, invocation and tool versions. Validate manifest-relative paths, tuple closure, dimensions, raw depth and binary alpha; optional spatial/identity channels need not be consumed. No producer upstream mutation.

Input native events/state isolated from typed mapping and game-specific interpretation; preserve short transitions and accumulated deltas, focus and UI consumption, separate OS/presentation/simulation clocks. AI uses semantic capabilities, not emulated hardware. Audio playback independent of simulated noise. 

## Scope and exclusions
Deliver obligations below. Exclude legacy migration, simulation integration, full animation/equipment, particles, lighting/shadows, game UI, advanced streaming/culling, browser/WASM, general provider abstraction, gamepad product qualification and installed-product qualification. Selected frame/layer consumption is not animation system.

## Acceptance and material obligations
- **AC-01:** Isolated greenfield build, pinned SDL dependencies, explicit native lifecycle, version diagnostics and offline shader build.
- **AC-02:** Actual schema-3 package import, registration, depth decoding, diagnostics and reproducible fixture provenance.
- **AC-03:** GPU opaque/cutout per-pixel depth composition of independent sprites and layers with deterministic ties.
- **AC-04:** Instanced drawing, placement, permitted rotation/scale, camera pan/zoom and inverse coordinate mapping.
- **AC-05:** Shared interactive and independently invoked offscreen rendering with image/frame sequence capture.
- **AC-06:** SDL keyboard/mouse events/state, text boundary, typed configurable actions, discrete transitions, continuous values, deltas, focus/context and synthetic input.
- **AC-07:** SDL_mixer device playback and memory mixing, reusable audio resources and explicit cleanup.
- **AC-08:** Direct TUnit tests, representative overhead and oblique scenes, CPU and native GPU workload measurements with configuration reported.
- **DOC-01:** Operative multimedia architecture, asset regeneration and engineering commands, actual limitations and scoped authority reconciliation.

## Execution obligation ledger
.execution/M054.md

## Validation
Analytic independent pixel expectations plus actual generated packages. Test overlap with changing winner, reversed order, distinct depth ranges, nonzero origin/elevation, holes, negative crop, equal ties, rotated top-down registration, camera inverse at nontrivial pan/zoom, invalid manifest references/tuples/coverage and incompatible profiles. Compare actual GPU readback, same target/scene across modes. Common lattice combined reference where valid; fractional placement independent sprite oracle. Existing asymmetric humanoid overhead profile and meadow or escarpment oblique reference; compact correctness profiles and representative performance profiles independently selected. Report package bytes, decoded texture memory, instance/draw counts, warmup, CPU preparation/submission, GPU workload timing (supported profiler or explicit completion measurement distinguished from GPU timestamps), readback separately. No invented performance threshold. Input short press/release, held state, deltas, focus/context and synthetic plus native smoke. Known PCM overlapping tracks/gain/stop and expected sample windows offline, endpoint smoke separately. Repeated lifecycle and failure diagnostics. Ordinary image/frame/audio/report artifacts.

## Execution and verification feasibility
Configured baseline GPT-5.6 Luna, disconnected executor on Windows 11 interactive implementation machine, existing .NET/Git/Bun/Blockbench expected; producer source and contract checked, actual package bytes not available to planner. Documented API capabilities are not executed feasibility evidence. Preflight SDK, NuGet restore, pinned producer checkout and frozen install, shader tool, GPU device/backend and audio endpoint. Local isolated acquisition and ordinary package restore authorized; no persistent provisioning. GPU absence blocks native rendering acceptance; audio endpoint absence reported separately, offline mixing continues, playback obligation not falsely completed. No executed ABI/compile/benchmark evidence yet. Linux and NativeAOT qualification deferred. Readiness relies on the established interactive Windows development environment and documented SDL capabilities; actual GPU/audio access and shader tool availability remain assumed. Initial preflight checks these, using ordinary dependency restore or a disposable local shader tool acquisition from upstream releases. If unavailable, continue independent work and report blocked native obligations; do not silently waive acceptance. Base revision 1eff3cc8fd7703c4043348fb2a72357eac42d33a on planning/2026-12-10-game-led-engine-pivot; preserve concurrent changes. Planning reference: ../research/multimedia-milestone-preparation-2026-12-25.md (context only).

## Important risks and protected boundaries
No changes to legacy source, root SDK/package configuration, historical review records or unrelated active obligations. Preserve common greenfield configuration if another milestone establishes it first. Distinguish same-package quantized ties from cross-package decoded depth comparisons. Reject unsupported projection combinations rather than approximating oblique yaw. Test actual resource disposal and repeated initialization, including partial failures. Native tests must report failures or explicit unavailable prerequisites, not silently pass by skipping. Release qualification deferred as stated above.

## Completion note
Complete. Delivered 2026-12-25 under `engine/`; see the [ledger](../../.execution/M054.md). The native text-entry smoke, first unavailable without keyboard focus, passed on a later run from an unlocked terminal. Operative contract: [multimedia](../greenfield/multimedia.md).

Verification on Windows 11, Intel UHD 620 (driver 31.0.101.2140), .NET SDK 10.0.404: 55/55 tests on Direct3D 12 and on Vulkan; native key, button, wheel and text messages; WASAPI device playback; regeneration byte-identical. Frame medians at 1280x720 on D3D12 (CPU prepare / submit-to-fence, ms): overhead 644 quads 0.68 / 1.36, overhead 10144 quads 4.85 / 6.17, oblique 507 quads 0.20 / 1.69, oblique 5007 quads 1.99 / 4.98. Completion time is fenced wall time, not a GPU timestamp. Linux and NativeAOT unqualified.

Implementation correction (2026-12-25): native text entry, focus transitions and on-screen window content were verified in an unlocked session; input context, capture and text-entry isolation were fixed; sounds and tracks became individually disposable; fixture regeneration moved to an invocation-owned temporary clone and stayed byte-identical. 64/64 tests pass on Direct3D 12 and Vulkan. The frame measurements above predate the correction, which did not change rendering code.

Deviations and findings:
- Shader compilation is a small build-time project, since the pinned packages ship the SDL_shadercross library without a CLI.
- The engine declares `MIX_LoadRawAudio` itself; the binding's signature does not match the C ABI.
- The producer ignores `--profile-source` with `--source` selection, so the fixture profile module is passed as a second `--source`.
- The escarpment combined reference differs from composed partitions at 2 pixels where stored depth is equal; the composition follows the layer tie rule there.
- Independent instances at equal depth and layer resolve by ascending instance id.
- An explicit `Direction` of another azimuth is accepted as facing; omitting it requires a view matching the camera.
- The overlay's two files were already identical at the accepted revision.

## Planner acceptance — 2026-12-25
Accepted after correction review at `c226239d201f1021ec6f081fa3bf9a2f801cfb80`. All nine obligations complete; 64/64 tests reported on each native backend. Native input used posted window messages and real focus transitions; audibility not measured. No independent planner native rerun. Producer CLI and depth-ordering follow-up: https://github.com/carlrabbit/ai-sprite-asset-bench/issues/35. No remaining M054 blockers. Future handoffs use Git-native authority per pinned guide.

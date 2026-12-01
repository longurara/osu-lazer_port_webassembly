# Plan: porting osu!lazer to WebAssembly

> Approach: port the original osu!lazer (C# / .NET) to `browser-wasm`.
> Estimate: 4–8 months for a single developer, with a go/no-go checkpoint after Phase 1.
> Started: 2026-12-01

## Starting point (development machine)

| Item | Location / result |
|---|---|
| Game install | `%LOCALAPPDATA%\osulazer\current` — osu!(lazer) **2026.1117.0**, running on **.NET 10** (398 files, ~291 MB) |
| Player data | `%APPDATA%\osu` (Realm, settings; almost no beatmaps) |
| osu source code | **Not present.** `ppy/osu` and `ppy/osu-framework` need to be cloned |
| Tools | git, node, cargo, python, VS Code. **.NET SDK missing** |
| Hardware | Core Ultra 7 155H, 15 GB RAM, RTX 4070 Laptop + Intel Arc |

## Components that cannot run in a browser

| Native library in the install | Role | Web replacement |
|---|---|---|
| `bass.dll`, `bass_fx`, `bassmix`, `basswasapi` | Audio (closed source) | New **Web Audio** backend |
| `realm-wrappers.dll` | Database (beatmaps, scores, skins) | Realm replacement layer, persisted to IndexedDB/OPFS |
| `SDL3.dll`, `SDL2.dll` | Window, input | `WebGameHost` using a `<canvas>` + DOM events |
| `ppy.Veldrid*`, `libveldrid-spirv`, `vk.dll` | Rendering | **WebGL2** renderer, shaders precompiled to GLSL ES 3.0 |
| `avcodec/avformat` (FFmpeg) | Beatmap background video | The browser's `<video>`, or disabled at first |
| `osu.Game.Auth.dll`, `AuthNative.dll` | Official login (closed source) | **Dropped.** The web build is offline only |
| `osu.Game.Resources.dll` (**129 MB**) | Audio, textures, fonts | Split out and loaded lazily over HTTP |

## Phases

### Phase 0 — Setup (~1 week)
- [x] Install .NET 10 SDK (10.0.404) + the `wasm-tools` workload (runtime 10.0.15, Emscripten 3.1.56).
- [x] Clone `ppy/osu` tag `2026.1117.0-lazer` → `external/osu` and `ppy/osu-framework` tag `2026.1117.0` → `external/osu-framework` (shallow submodules pointing upstream).
- [x] Run `UseLocalFramework.ps1` so osu builds against the local framework.
- [x] Build `osu.Desktop` (Release + Debug) successfully with 0 errors; the Debug build starts and its log is clean.
- [x] `git init` in the project root.
- [ ] Fork both repositories on GitHub and point the submodules at the forks (not done; the web changes are kept in `patches/` instead).

**Notes from Phase 0:**
- The source build runs from `external\osu\osu.Desktop\bin\Debug\net10.0\osu!.exe`. Debug builds use their own data folder `%APPDATA%\osu-development` and do not touch the installed game's data.
- On desktop the renderer is chosen in the order D3D11 → OpenGL → Vulkan; this machine uses Veldrid + D3D11. The web build needs the OpenGL/GLES → WebGL2 path.
- Fonts take ~6.7 s to load the first time (from `osu.Game.Resources`) — a metric to watch on the web.
- Notable framework dependencies: ManagedBass (+Fx/Mix/Wasapi), Veldrid + Veldrid.SPIRV, SDL2/SDL3, FFmpeg.AutoGen, OpenTabletDriver, ImageSharp/StbiSharp, `osu.Framework.SourceGeneration`. osu.Game adds Realm 20.1.0 and Sentry 6.11.0.

### Phase 1 — Prototype ⚠️ (2–3 weeks, go/no-go)
- [x] `WebGameHost` runs in `ExecutionMode.SingleThread`, with the loop driven by `requestAnimationFrame` instead of a blocking loop.
- [x] Draw `Box`, sprites and `SpriteText` with WebGL2 (`src/SampleGame.Web`, 1000–5000 rotating boxes).
- [x] WebGL calling strategy: **keep the existing `GLRenderer` + osuTK**, and fill osuTK's function pointer table with `emscripten_webgl2_get_proc_address` (C shim `src/native/webgl_shim.c`). Mono WASM can call GL via calli — no new renderer needed.
- [x] **Checkpoint:** a scene with a few thousand drawables must hold 60 FPS with AOT. If not → consider approach B (writing a new client in Rust).
  - **Result: GO.** CPU cost per frame (update + draw submission), Chrome, Core Ultra 7 155H, one rotation transform per box:

    | Boxes | Debug (interpreted) | Release AOT mean | AOT p99 |
    |---|---|---|---|
    | 1000 | ~61 ms | 4.3 ms | 7.6 ms |
    | 3000 | — | 13.2 ms | 18.6 ms |
    | 5000 | — | 20.2 ms | 28.9 ms |

  - AOT is ~14× faster than the interpreter → **release builds must use AOT**. An AOT publish takes ~7 minutes; `dotnet.native.wasm` is 44 MB and `_framework` 109 MB uncompressed (to be addressed in Phase 5).
  - AOT needs trimming: use `TrimMode=partial`, and run desktop-only assemblies (Vortice, SDL, alsa-sharp, OpenTabletDriver, Veldrid, BASS…) in the interpreter via `_AOT_InternalForceInterpretAssemblies`, since they cannot be AOT-compiled.

**Framework patches in Phase 1** (in `external/osu-framework`):
- `RuntimeInfo`: add `Platform.Web`/`IsWeb`; `GameHost`: prefer the OpenGL renderer on the web.
- `Platform/Web/`: `WebGameHost`, `WebWindow`, `WebGraphicsSurface` (WebGL2 via emscripten), `WebInterop`, `WebShaderSource`, `WebTaskPump`, `WebInput`.
- `GameThread`: disable `Thread.Sleep` throttling on the web.
- `ThreadedTaskScheduler`: no threads on the web; tasks run on the main thread every frame (`RunPendingWebTasks`).
- `TaskExtensions.WaitSafely/GetResultSafely`: on the web, pump the thread pool + schedulers while waiting (**tech debt**: calls the internal `ThreadPoolWorkQueue.Dispatch` via reflection).
- `ExtensionMethods.ComputeMD5Hash`: use `ManagedMD5` on the web (the browser runtime has no MD5; verified to match desktop MD5).
- `ShaderCompilationStore`: on the web, fetch precompiled shaders (`shader-cache/…`); the dev server compiles missing ones (`tools/DevServer`).
- Audio: skip BASS on the web (replaced by the Web Audio backend in Phase 2).

### Phase 2 — Porting osu-framework (6–10 weeks)
- [x] **Rendering:** framebuffers, masking and texture atlases work through `GLRenderer` on WebGL2 (sliders, blur and the osu! UI all render). Shaders: compiled by the dev server, results stored in `assets/shader-cache/` for packaging.
  - [x] Fixed `TextureMagFilter` receiving the framework enum instead of the GL constant (WebGL reported `INVALID_ENUM`).
  - [x] HUD digits rendered as squares: caused by re-entrant texture lookups on a single thread → `TextureStore` now loads inline instead of waiting. Verified.
- [x] **Audio:** Web Audio backend (`osu.Framework/Audio/Web`): `TrackWeb` (AudioBufferSourceNode, clock based on `AudioContext.currentTime`), `SampleWeb`/`SampleChannelWeb`, `WebAudioMixer` (no effects yet). Tested: decode, play, stop, seek, hitsounds.
  - [x] DT/HT keep pitch: the buffer is time-stretched with WSOLA (JS) once per tempo (~0.4 s for a 90 s song), and the clock maps back to original time. Tested in game.
  - [x] Compensate for `outputLatency`; very small or undecodable audio files (empty wavs used to mute hitsounds) are treated as silence.
  - [ ] No amplitude data (`AnalyserNode`) yet for the menu's music-reactive effects.
- [x] **Input:** mouse (position, buttons, wheel, `pointerrawupdate`), keyboard (`KeyboardEvent.code` → osuTK `Key`), text input. JS batches events and C# drains the whole batch each frame (`WebInput.cs`, `src/web/osu-web.js`).
  - [ ] Pointer Lock (relative mouse), touch, IME.
- [x] **Storage:** IDBFS mounted at `/osu-web`, synced to IndexedDB every 5 s and when the page is hidden (`src/osu.Web/wwwroot/main.js`).
- [ ] **Testing:** run osu-framework's VisualTests in the browser.

### Phase 3 — Porting osu.Game (6–10 weeks, the hardest part)
- [x] **Realm replacement:** `src/Realms.Web` — a managed in-memory `Realms` implementation (per-type tables, object-graph scan on commit, LINQ via `EnumerableQuery`, RQL for `Filter()`, subscriptions with `ChangeSet`, JSON persistence). Enabled with `-p:OsuWeb=true` (osu.Game builds into `obj-web/bin-web`, defines `OSU_WEB`, drops the Realm + Fody packages).
  - Model patches: getter-only lists initialised with `new List<T>()`, backlinks computed with `Backlinks<T>()` (under `#if OSU_WEB`).
  - The real Realm SDK cannot be used: there is no wasm build of `realm-wrappers`, realm-core requires threads, and the SDK was discontinued (09/2024).
  - [ ] No transaction rollback yet; migration is just "drop old data if the schema differs".
- [ ] Split resources out of the DLL and load them lazily over HTTP (`osu.Game.Resources.dll` is 129 MB).
- [x] Disabled: online/API (offline `DummyAPIAccess`), `online.db`, the menu banner, automatic login prompt, the "not an official build" notification.
  - Submitting scores to the official servers: **will not be done** (it requires the official client and closed authentication components; spoofing them violates the terms of service). The legitimate route is self-hosting ppy's open-source server.
  - [x] `WebRequest`: use `HttpClientHandler` (fetch) instead of `SocketsHttpHandler`, and skip the socket-based IPv6 probe.
- [x] Preload ruleset assemblies before startup (the browser has no directory to scan for DLLs).
- [x] Disable `InvariantGlobalization` for osu.Web (real cultures are needed for localisation).
- [x] **Goal: reach the main menu.** ✅

### Phase 4 — Gameplay (3–4 weeks)
- [x] Import `.osz` files (drag and drop onto the page, or `?import=<file>` in development), song select (star ratings computed), **the osu! ruleset is playable**: hit circles, sliders, approach circles, judgements, HP, fail/retry screens. ✅
- [x] Add taiko, catch and mania (references + assembly preloading). All 4 rulesets tested with Autoplay on a converted osu! map (AOT, 2560×1440): osu 4.4/3.9 ms, taiko 4.0/4.5 ms, catch 4.3/5.2 ms, mania 6.0/5.0 ms (CPU/GPU).
- [x] **Background video:** `WebVideo` (framework) + `<video>` for mp4/webm, plus a custom AVI demuxer with H.264 decoding through WebCodecs for AVI (common in older maps). Frames are copied into a GL texture via EM_JS. Tested in game (a map with `ed.avi`).
- [ ] Clock: compensate for `outputLatency`; compare timing against the desktop build; test with Autoplay.
- [ ] Import runs entirely within one frame (stalls for several seconds) → needs to be split up / yield between frames.

### Phase 5 — Optimisation (3–4 weeks)
- [x] AOT for osu.Web (`./tools/build-web.ps1 -Mode Aot`, ~15 minutes): `dotnet.native.wasm` 87 MB, `_framework` ~258 MB uncompressed.
  - [x] Mono AOT error "Cannot box IsByRefLike type Span<byte>" during import (Toolkit.HighPerformance memory stream in `ZipArchiveReader`) → on the web, entries are read into a `byte[]`.
- [x] **FPS (target ~80 on a 120 Hz 2560×1600 display, Intel Arc iGPU):**
  - [x] Removed the per-frame `glFinish` (`GameHost.Swap` with vsync on) — the browser presents after requestAnimationFrame by itself; before this the CPU waited on the GPU every frame.
  - [x] **Direct GL calls:** osuTK calls GL through function pointers (calli), which Mono's LLVM-only AOT cannot compile → every GL call fell back to the interpreter (+ logging). Added `osu.Framework/Graphics/OpenGL/GL.cs`, which shadows osuTK's `GL` class inside the renderer: on the web the hot calls are `DllImport`s straight into emscripten's WebGL, while desktop still uses osuTK. Gameplay with video: CPU p90 12.6 → 6.3 ms, max 19.5 → 8 ms.
  - [x] Generics: creating batches/uniform buffers through generic virtual methods made Mono AOT use gsharedvt code, so `DrawQuad` fell back to the interpreter (mod select CPU ~16 ms). Added non-virtual call paths (`CreateQuadBatchDirect`…) + explicit instantiations such as `GLQuadBatch<TexturedVertex2D>` → mod select: CPU 15.8 → 9.8 ms, GPU 12.7 → 8.6 ms (≈ 100 FPS); interpreted share dropped from 31% → 12% of samples.
  - [x] Video: only upload frames to the GPU when a new frame is available (24 fps video on a 120 Hz display); the C shim avoids `getParameter` (takes effect from the next AOT build).
  - [x] `AudioContext.currentTime` is read once per frame (the track clock is queried many times per frame); `-sGL_TRACK_ERRORS=0`.
  - Measurements of the AOT build (`window.__measure()`: CPU around the frame call + GPU via `EXT_disjoint_timer_query_webgl2`) at 2560×1600:

    | Screen | Mean CPU | Mean GPU |
    |---|---|---|
    | Main menu | 2.2 ms | < 3 ms (6.7 ms at 5120×3200) |
    | Song select | 6.4 ms (p90 9.8) | 1.3 ms |
    | Gameplay (Autoplay) | 5.6 ms (max ~11) | 4.2 ms |

    → CPU and GPU run in parallel and both stay under 12.5 ms → enough for 80 FPS, close to 120 FPS (the display's cap).
  - Tip: in Windows Settings → Graphics, set Chrome/Edge to "High performance" to use the RTX 4070 instead of the Intel Arc.
  - Tools: `window.__measure()`, `window.__profile(seconds)` (needs the `Document-Policy: js-profiling` header from the DevServer and the `WasmEmitSymbolMap` symbol map), `window.__setRenderScale(x)` / `?scale=`.
- [ ] **Stutter/lag** — identified causes:
  - [x] "Welcome" intro: the DB was lost on every page load → osu re-imported `triangles.osz` *synchronously* during the intro (freezing for seconds). Now persisted to IndexedDB, so this only happens on first launch.
  - [x] `WaitSafely` on the web used to pump all background work before checking → it now runs one item at a time and stops as soon as the awaited task completes.
  - [x] Realm shim: `Count`/`results[i]` re-ran the query every time → cached per store version.
  - [x] Instrumentation: the console prints `[web] long frame` (>50 ms), `[web] slow background task` (>30 ms), `[web] blocking wait pumped` (>30 ms, with the waiter).
  - [x] Large overlays (chat, settings, news, wiki…) are deferred until MainMenu and are not loaded during gameplay (`OsuGame.loadComponentSingleFile`, `#if OSU_WEB`). *Not in the current AOT build yet.*
  - [ ] **Multithreading — attempted, currently blocked** (experiment in `src/Spike.Threads`, DevServer `--coi` sends COOP/COEP; .NET 10.0.15, emscripten 3.1.56):
    - Without native relinking: works. `Main` and every JSExport run on the *deputy worker* (not the UI thread); JSImports from the thread pool are marshalled to the UI thread; blocking waits on the deputy are allowed.
    - **Native relink + threads (required for emscripten WebGL/IDBFS/the shim) crashes at startup**: `mono-threads-wasm.c:201` (pthread stack bounds = NULL) — even without the shim or custom flags; the build uses the multithreaded pack's `emcc-*.rsp` correctly → a runtime bug with no known issue or workaround yet.
    - Even once fixed: synchronous JSExports from `requestAnimationFrame` run on the deputy and **cannot call JSImports** ("Cannot call synchronous JS function from inside a synchronous call to a C# method"); WebGL lives on the UI thread → rendering would have to move to a worker with `OffscreenCanvas`, and the loop/input/audio would all have to become asynchronous. A large rewrite on an experimental runtime.
    - Next step: follow .NET 10.x / .NET 11 fixes and retry with `src/Spike.Threads` (re-enable `SpikeShim`/`SpikeGlFlags`).
  - [ ] Background loading (`LoadComponentAsync`) still runs on the main thread → hitches when large screens load. The real fix is multithreaded .NET WASM (`WasmEnableThreads`, needs COOP/COEP, JS/WebGL calls must go back to the main thread).
  - [ ] Image decoding with ImageSharp (managed) is slow; the browser only offers asynchronous decode APIs.
- [ ] Reduce GC pauses (GC on WASM is not concurrent).
- [ ] Loading screen, service worker for caching.

### Phase 6 — Deployment
- [x] Static hosting (single-threaded, so no COOP/COEP needed). `tools/package-site.ps1` packages a build and splits files over 20 MiB so they fit static-host limits.

## Main risks
1. **Keeping up with upstream:** keep changes inside abstraction layers (host, audio, storage) so they are easy to rebase.
2. **Replacing Realm:** large scope, prone to bugs in many places.
3. **Mono WASM performance** with large drawable trees, plus GC pauses.
4. **Licensing:** the code is MIT, but `osu-resources` is CC BY-NC and the "osu!" trademark belongs to ppy. Personal / non-commercial use only; no score submission to the official servers.

## Notes
- Some osu-framework architecture details above were based on general knowledge — to be cross-checked against the source after cloning in Phase 0.

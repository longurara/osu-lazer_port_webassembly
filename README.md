# osu! web (osu!lazer ported to WebAssembly)

Runs osu!lazer (C# / .NET 10) in the browser using .NET `browser-wasm`, WebGL2 and Web Audio.
Detailed plan and progress log (in Vietnamese): [PLAN.md](PLAN.md).

> For personal / non-commercial use only. The osu! source code is MIT, but `osu-resources` is CC BY-NC and the "osu!" trademark belongs to ppy.
> The web build runs **offline** and never connects to the official servers.

## Layout

| Path | Contents |
|---|---|
| `external/osu`, `external/osu-framework` | Upstream ppy submodules (tags `2026.1117.0-lazer` / `2026.1117.0`) |
| `patches/` | Web changes to both submodules, applied with `tools/apply-patches.ps1` |
| `external/osu-framework/osu.Framework/Platform/Web/` | (after patching) Web host, canvas window, WebGL2, input, shaders, task pump |
| `external/osu-framework/osu.Framework/Audio/Web/` | (after patching) Web Audio backend (tracks, samples, mixer) |
| `src/Realms.Web` | In-memory drop-in replacement for the Realm SDK (persisted as JSON) |
| `src/native/webgl_shim.c` | Emscripten shim: creates the WebGL2 context and resolves GL function pointers |
| `src/web/osu-web.js` | JS side: canvas, input, Web Audio, shader fetching, frame loop |
| `src/osu.Web` | The osu! browser app |
| `src/SampleGame.Web` | Phase 1 test app (boxes, input, audio) |
| `tools/DevServer` | Dev server: serves static files and compiles missing shaders on demand |
| `tools/package-site.ps1` | Packages a build for static hosting (splits files over 20 MiB) |
| `assets/shader-cache` | Precompiled shaders (GLSL ES 3.0), shipped with release builds |

## Getting the source

```powershell
git clone --recurse-submodules https://github.com/longurara/osu-lazer_port_webassembly.git
```

```powershell
./tools/apply-patches.ps1
```

After changing code under `external/`, run `./tools/apply-patches.ps1 -Export` to update `patches/`.

## Requirements

- .NET SDK 10 with the `wasm-tools` workload:
  ```powershell
  dotnet workload install wasm-tools
  ```

## Build and run

```powershell
./tools/build-web.ps1 -Mode Release
```

```powershell
dotnet build tools/DevServer
```

```powershell
./tools/DevServer/bin/Debug/net10.0/win-x64/DevServer.exe --port 5185 --shader-cache assets/shader-cache --root src/osu.Web/wwwroot --root src/osu.Web/bin/Release/net10.0/wwwroot --root src/web --root maps
```

Open `http://localhost:5185/`. Drag and drop an `.osz` file onto the page to import a beatmap
(or, during development, use `?import=<file name in maps/>`).

Build modes:
- `Debug`: fast to build, very slow to run (interpreter + asserts).
- `Release`: interpreted, fast enough to try gameplay.
- `Aot`: `dotnet publish` with AOT (10+ minutes), fastest at runtime; output goes to `src/osu.Web/bin/publish-aot/wwwroot`.

Dev URL parameters:
- `?import=<file>`: automatically import a beatmap from the dev server.
- `?driver=timer`: drive frames with `MessageChannel` instead of `requestAnimationFrame` (useful when the tab is hidden or covered).

## Known limitations

See the "remaining issues" section and the unchecked items in [PLAN.md](PLAN.md): no video playback, changing playback speed also changes pitch,
no online features, importing can stall for a few seconds, and the bundle is very large (not yet optimized).

## License

This project's code is MIT licensed ([LICENSE](LICENSE)), the same as osu! and osu!framework.
`osu-resources` (CC BY-NC) and ppy's "osu!" trademark are not covered by this license (see [NOTICE](NOTICE)).

# Kế hoạch port osu!lazer sang WebAssembly

> Hướng đi: port nguyên bản osu!lazer (C# / .NET) sang `browser-wasm`.
> Ước tính: 4–8 tháng nếu làm một mình. Có mốc đánh giá (go/no-go) sau Giai đoạn 1.
> Lập ngày: 2026-12-01

## Hiện trạng máy

| Thứ | Vị trí / Kết quả |
|---|---|
| Chương trình game | `%LOCALAPPDATA%\osulazer\current` — osu!(lazer) **2026.1117.0**, chạy trên **.NET 10** (398 file, ~291 MB) |
| Dữ liệu người chơi | `%APPDATA%\osu` (Realm, cài đặt; hầu như chưa có beatmap) |
| Mã nguồn osu | **Chưa có.** Phải clone `ppy/osu` và `ppy/osu-framework` |
| Công cụ | Có git, node, cargo, python, VS Code. **Thiếu .NET SDK** |
| Phần cứng | Core Ultra 7 155H, 15 GB RAM, RTX 4070 Laptop + Intel Arc |

## Thành phần không chạy được trên trình duyệt

| Thư viện native trong bản cài | Vai trò | Cách thay trên web |
|---|---|---|
| `bass.dll`, `bass_fx`, `bassmix`, `basswasapi` | Âm thanh (closed-source) | Backend **Web Audio** mới |
| `realm-wrappers.dll` | Database (beatmap, điểm, skin) | Lớp thay thế Realm, lưu vào IndexedDB/OPFS |
| `SDL3.dll`, `SDL2.dll` | Cửa sổ, input | `WebGameHost` dùng `<canvas>` + sự kiện DOM |
| `ppy.Veldrid*`, `libveldrid-spirv`, `vk.dll` | Render | Renderer **WebGL2**, shader biên dịch sẵn sang GLSL ES 3.0 |
| `avcodec/avformat` (FFmpeg) | Video nền beatmap | `<video>` của trình duyệt, hoặc tắt lúc đầu |
| `osu.Game.Auth.dll`, `AuthNative.dll` | Đăng nhập chính thức (closed-source) | **Bỏ.** Bản web chỉ chơi offline |
| `osu.Game.Resources.dll` (**129 MB**) | Âm thanh, texture, font | Tách ra, tải dần qua HTTP |

## Các giai đoạn

### Giai đoạn 0 — Chuẩn bị (~1 tuần)
- [x] Cài .NET 10 SDK (10.0.404) + workload `wasm-tools` (runtime 10.0.15, Emscripten 3.1.56).
- [x] Clone `ppy/osu` tag `2026.1117.0-lazer` → `external/osu` và `ppy/osu-framework` tag `2026.1117.0` → `external/osu-framework` (shallow submodule, trỏ upstream).
- [x] Chạy `UseLocalFramework.ps1` để osu build với framework local.
- [x] Build `osu.Desktop` (Release + Debug) thành công, 0 lỗi; chạy bản Debug khởi động được, log không có lỗi.
- [x] `git init` ở `D:\02_Projects\osu_web`.
- [ ] Fork 2 repo lên GitHub và đổi URL submodule sang fork (chưa làm — cần xác nhận tài khoản).

**Ghi chú từ Giai đoạn 0:**
- Chạy bản build từ mã nguồn: `external\osu\osu.Desktop\bin\Debug\net10.0\osu!.exe`. Bản Debug dùng thư mục dữ liệu riêng `%APPDATA%\osu-development`, không đụng dữ liệu bản cài.
- Desktop chọn renderer theo thứ tự D3D11 → OpenGL → Vulkan; máy này dùng Veldrid + D3D11. Bản web sẽ cần đường OpenGL/GLES → WebGL2.
- Font mất ~6,7 s để tải lần đầu (từ `osu.Game.Resources`) — chỉ số cần theo dõi khi lên web.
- Dependency đáng chú ý của framework: ManagedBass (+Fx/Mix/Wasapi), Veldrid + Veldrid.SPIRV, SDL2/SDL3, FFmpeg.AutoGen, OpenTabletDriver, ImageSharp/StbiSharp, `osu.Framework.SourceGeneration`. osu.Game thêm Realm 20.1.0 và Sentry 6.11.0.

### Giai đoạn 1 — Bản thử nghiệm ⚠️ (2–3 tuần, go/no-go)
- [x] `WebGameHost` chạy `ExecutionMode.SingleThread`, vòng lặp theo `requestAnimationFrame` thay vì vòng lặp chặn.
- [x] Vẽ được `Box`, sprite và `SpriteText` bằng WebGL2 (`src/SampleGame.Web`, 1000–5000 box xoay).
- [x] Chọn cách gọi WebGL: **giữ nguyên `GLRenderer` + osuTK**, nạp bảng con trỏ hàm của osuTK bằng `emscripten_webgl2_get_proc_address` (shim C `src/native/webgl_shim.c`). Mono WASM gọi được GL qua calli — không cần viết renderer mới.
- [x] **Mốc đánh giá:** cảnh vài nghìn drawable phải giữ được 60 FPS với AOT. Nếu không → cân nhắc chuyển sang hướng B (viết client mới bằng Rust).
  - **Kết quả: GO.** Chi phí CPU mỗi frame (update + draw submission), Chrome, Core Ultra 7 155H, mỗi box có 1 transform xoay:

    | Box | Debug (thông dịch) | Release AOT trung bình | AOT p99 |
    |---|---|---|---|
    | 1000 | ~61 ms | 4,3 ms | 7,6 ms |
    | 3000 | — | 13,2 ms | 18,6 ms |
    | 5000 | — | 20,2 ms | 28,9 ms |

  - AOT nhanh ~14× so với thông dịch → **bản phát hành bắt buộc AOT**. Publish AOT mất ~7 phút; `dotnet.native.wasm` 44 MB, `_framework` 109 MB chưa nén (việc của Giai đoạn 5).
  - AOT cần trimming: dùng `TrimMode=partial`, và cho các assembly chỉ dành cho desktop (Vortice, SDL, alsa-sharp, OpenTabletDriver, Veldrid, BASS…) chạy thông dịch qua `_AOT_InternalForceInterpretAssemblies` vì chúng không AOT được.

**Patch framework trong Giai đoạn 1** (fork `external/osu-framework`):
- `RuntimeInfo`: thêm `Platform.Web`/`IsWeb`; `GameHost`: ưu tiên renderer OpenGL trên web.
- `Platform/Web/`: `WebGameHost`, `WebWindow`, `WebGraphicsSurface` (WebGL2 qua emscripten), `WebInterop`, `WebShaderSource`, `WebTaskPump`, `WebInput`.
- `GameThread`: tắt throttling bằng `Thread.Sleep` trên web.
- `ThreadedTaskScheduler`: không tạo thread trên web; task chạy trên main thread mỗi frame (`RunPendingWebTasks`).
- `TaskExtensions.WaitSafely/GetResultSafely`: trên web tự "bơm" thread pool + scheduler khi phải chờ (**nợ kỹ thuật**: gọi `ThreadPoolWorkQueue.Dispatch` nội bộ qua reflection).
- `ExtensionMethods.ComputeMD5Hash`: dùng `ManagedMD5` trên web (runtime trình duyệt không có MD5; đã xác nhận khớp MD5 desktop).
- `ShaderCompilationStore`: trên web lấy shader đã biên dịch sẵn (`shader-cache/…`), dev server biên dịch khi thiếu (`tools/DevServer`).
- Audio: bỏ qua BASS trên web (thay bằng backend Web Audio ở Giai đoạn 2).

### Giai đoạn 2 — Port osu-framework (6–10 tuần)
- [x] **Render:** framebuffer, masking, texture atlas chạy qua `GLRenderer` trên WebGL2 (slider, blur, UI của osu! đều hiển thị). Shader: dev server biên dịch, kết quả lưu ở `assets/shader-cache/` để đóng gói.
  - [x] Sửa lỗi `TextureMagFilter` nhận enum framework thay vì hằng số GL (WebGL báo `INVALID_ENUM`).
  - [x] Chữ số HUD thành ô vuông: do tra texture tái nhập (re-entrant) trên một luồng → `TextureStore` tự nạp thay vì chờ. Đã kiểm chứng.
- [x] **Âm thanh:** backend Web Audio (`osu.Framework/Audio/Web`): `TrackWeb` (AudioBufferSourceNode, đồng hồ theo `AudioContext.currentTime`), `SampleWeb`/`SampleChannelWeb`, `WebAudioMixer` (chưa có effect). Đã thử: decode, phát, dừng, tua, hitsound.
  - [x] DT/HT giữ cao độ: kéo giãn buffer bằng WSOLA (JS) một lần cho mỗi tempo (~0,4 s cho bài 90 s), đồng hồ quy về thời gian gốc. Đã thử trong game.
  - [x] Bù `outputLatency`; file âm thanh rất nhỏ/không decode được (wav rỗng để tắt hitsound) coi là im lặng.
  - [ ] Chưa có amplitude (`AnalyserNode`) cho hiệu ứng nhạc ở menu.
- [x] **Input:** chuột (vị trí, nút, cuộn, `pointerrawupdate`), bàn phím (`KeyboardEvent.code` → osuTK `Key`), nhập chữ. JS gom sự kiện, C# lấy cả lô mỗi frame (`WebInput.cs`, `src/web/osu-web.js`).
  - [ ] Pointer Lock (chuột tương đối), cảm ứng, IME.
- [x] **Lưu trữ:** IDBFS mount ở `/osu-web`, đồng bộ IndexedDB mỗi 5 s và khi ẩn trang (`src/osu.Web/wwwroot/main.js`).
- [ ] **Kiểm thử:** chạy VisualTests của osu-framework trên trình duyệt.

### Giai đoạn 3 — Port osu.Game (6–10 tuần, khó nhất)
- [x] **Thay Realm:** `src/Realms.Web` — bản `Realms` managed trong bộ nhớ (bảng theo kiểu, quét đồ thị khi commit, LINQ qua `EnumerableQuery`, RQL cho `Filter()`, subscription có `ChangeSet`, lưu JSON). Bật bằng `-p:OsuWeb=true` (osu.Game build ra `obj-web/bin-web`, định nghĩa `OSU_WEB`, bỏ gói Realm + Fody).
  - Vá model: list chỉ-getter khởi tạo `new List<T>()`, backlink tính bằng `Backlinks<T>()` (dưới `#if OSU_WEB`).
  - Realm SDK thật không dùng được: không có bản wasm của `realm-wrappers`, realm-core bắt buộc thread, SDK đã ngừng phát triển (9/2024).
  - [ ] Chưa có rollback transaction; migration chỉ là "bỏ dữ liệu cũ nếu khác schema".
- [ ] Tách resources khỏi DLL, tải dần qua HTTP (`osu.Game.Resources.dll` 129 MB).
- [x] Tắt: online/API (`DummyAPIAccess` offline), `online.db`, banner menu, tự bật đăng nhập, thông báo "not an official build".
  - Gửi điểm lên server chính thức: **không làm** (cần client chính thức + thành phần xác thực đóng; giả mạo vi phạm điều khoản). Hướng hợp lệ: tự host server mã nguồn mở của ppy.
  - [x] `WebRequest`: dùng `HttpClientHandler` (fetch) thay `SocketsHttpHandler`, bỏ dò IPv6 bằng socket.
- [x] Nạp assembly ruleset trước khi chạy (trình duyệt không có thư mục để quét DLL).
- [x] Tắt `InvariantGlobalization` cho osu.Web (cần culture thật cho localisation).
- [x] **Mục tiêu: vào được menu chính.** ✅

### Giai đoạn 4 — Gameplay (3–4 tuần)
- [x] Nhập `.osz` (kéo-thả vào trang, hoặc `?import=<file>` khi dev), màn chọn bài (số sao được tính), **chơi được ruleset osu!**: hit circle, slider, approach circle, phán định, HP, màn fail/retry. ✅
- [x] Thêm taiko, catch, mania (tham chiếu + nạp assembly). Đã chơi thử Autoplay cả 4 ruleset bằng map osu! chuyển đổi (AOT, 2560×1440): osu 4,4/3,9 ms, taiko 4,0/4,5 ms, catch 4,3/5,2 ms, mania 6,0/5,0 ms (CPU/GPU).
- [x] **Video nền:** `WebVideo` (framework) + `<video>` cho mp4/webm, và tự tách AVI + giải mã H.264 bằng WebCodecs cho AVI (phổ biến trong map cũ). Frame chép vào texture GL qua EM_JS. Đã thử trong game (map có `ed.avi`).
- [ ] Đồng hồ: bù `outputLatency`; so timing với bản desktop; thử Autoplay.
- [ ] Import chạy trọn trong một frame (giật nhiều giây) → cần chia nhỏ / nhường frame.

### Giai đoạn 5 — Tối ưu (3–4 tuần)
- [x] AOT cho osu.Web (`./tools/build-web.ps1 -Mode Aot`, ~15 phút): `dotnet.native.wasm` 87 MB, `_framework` ~258 MB chưa nén.
  - [x] Lỗi Mono AOT "Cannot box IsByRefLike type Span<byte>" khi import (stream bộ nhớ của Toolkit.HighPerformance trong `ZipArchiveReader`) → web đọc entry vào `byte[]`.
- [x] **FPS (mục tiêu ~80 trên màn 120 Hz 2560×1600, Intel Arc iGPU):**
  - [x] Bỏ `glFinish` mỗi frame (`GameHost.Swap` khi bật vsync) — trình duyệt tự present sau requestAnimationFrame; trước đó CPU phải chờ GPU mỗi frame.
  - [x] **Lệnh GL gọi trực tiếp:** osuTK gọi GL qua con trỏ hàm (calli) mà Mono LLVM-only AOT không biên dịch được → mỗi lệnh GL rơi về trình thông dịch (+ ghi log). Thêm `osu.Framework/Graphics/OpenGL/GL.cs` che lớp `GL` của osuTK trong renderer: trên web các lệnh nóng là `DllImport` thẳng vào WebGL của emscripten, desktop vẫn dùng osuTK. Gameplay có video: CPU p90 12,6 → 6,3 ms, tối đa 19,5 → 8 ms.
  - [x] Generic: tạo batch/uniform buffer qua phương thức ảo generic → Mono AOT dùng mã gsharedvt và `DrawQuad` rơi về thông dịch (bảng chọn mod CPU ~16 ms). Thêm đường gọi không ảo (`CreateQuadBatchDirect`…) + khai báo tường minh `GLQuadBatch<TexturedVertex2D>`… → bảng chọn mod: CPU 15,8 → 9,8 ms, GPU 12,7 → 8,6 ms (≈ 100 FPS); phần thông dịch 31% → 12% số mẫu.
  - [x] Video: chỉ tải frame lên GPU khi có frame mới (video 24 fps, màn hình 120 Hz); shim C bớt `getParameter` (có hiệu lực từ lần build AOT kế tiếp).
  - [x] `AudioContext.currentTime` đọc 1 lần/frame (đồng hồ track được hỏi nhiều lần mỗi frame); `-sGL_TRACK_ERRORS=0`.
  - Đo bản AOT (`window.__measure()`: CPU quanh lệnh frame + GPU bằng `EXT_disjoint_timer_query_webgl2`) ở 2560×1600:

    | Màn | CPU trung bình | GPU trung bình |
    |---|---|---|
    | Menu chính | 2,2 ms | < 3 ms (6,7 ms ở 5120×3200) |
    | Chọn bài | 6,4 ms (p90 9,8) | 1,3 ms |
    | Gameplay (Autoplay) | 5,6 ms (max ~11) | 4,2 ms |

    → CPU và GPU song song, đều dưới 12,5 ms → đủ cho 80 FPS, gần 120 FPS (trần của màn hình).
  - Gợi ý: Windows Settings → Graphics → đặt Chrome/Edge "High performance" để dùng RTX 4070 thay vì Intel Arc.
  - Công cụ: `window.__measure()`, `window.__profile(giây)` (cần header `Document-Policy: js-profiling` từ DevServer, symbol map `WasmEmitSymbolMap`), `window.__setRenderScale(x)` / `?scale=`.
- [ ] **Giật/lag** — nguyên nhân đã xác định:
  - [x] Intro "Welcome": DB mất sau mỗi lần tải trang → osu import lại `triangles.osz` *đồng bộ* trong intro (đứng vài giây). Đã có lưu IndexedDB nên chỉ xảy ra lần đầu.
  - [x] `WaitSafely` trên web từng "bơm" toàn bộ việc nền rồi mới kiểm tra → giờ chạy từng việc một, dừng ngay khi task cần chờ xong.
  - [x] Realm shim: `Count`/`results[i]` tính lại truy vấn mỗi lần → cache theo phiên bản store.
  - [x] Đo đạc: console in `[web] long frame` (>50 ms), `[web] slow background task` (>30 ms), `[web] blocking wait pumped` (>30 ms, kèm ai chờ).
  - [x] Overlay lớn (chat, settings, news, wiki…) hoãn nạp tới khi vào MainMenu và không nạp lúc đang chơi (`OsuGame.loadComponentSingleFile`, `#if OSU_WEB`). *Chưa có trong bản AOT đã build.*
  - [ ] **Đa luồng — đã thử, hiện bị chặn** (thử nghiệm `src/Spike.Threads`, DevServer `--coi` gửi COOP/COEP; .NET 10.0.15, emscripten 3.1.56):
    - Không relink native: chạy được. `Main` và mọi JSExport chạy trên *deputy worker* (không phải luồng UI); JSImport từ thread pool được chuyển về luồng UI; chặn chờ trên deputy được.
    - **Relink native + đa luồng (bắt buộc cho WebGL emscripten/IDBFS/shim) sập lúc khởi động**: `mono-threads-wasm.c:201` (stack bounds của pthread = NULL) — kể cả không có shim/cờ riêng; build đã dùng đúng `emcc-*.rsp` của pack multithread → lỗi runtime, chưa có issue/cách khắc phục.
    - Kể cả khi hết lỗi: JSExport đồng bộ từ `requestAnimationFrame` chạy trên deputy và **không được gọi JSImport bên trong** ("Cannot call synchronous JS function from inside a synchronous call to a C# method"); WebGL nằm ở luồng UI → phải chuyển render sang worker bằng `OffscreenCanvas`, đổi toàn bộ vòng lặp/input/audio sang cơ chế bất đồng bộ. Viết lại lớn trên runtime còn thử nghiệm.
    - Hướng tiếp: theo dõi bản vá .NET 10.x / .NET 11 rồi thử lại với `src/Spike.Threads` (bật lại `SpikeShim`/`SpikeGlFlags`).
  - [ ] Việc nạp nền (`LoadComponentAsync`) vẫn chạy trên main thread → khựng khi nạp màn hình lớn. Hướng triệt để: .NET WASM đa luồng (`WasmEnableThreads`, cần COOP/COEP, gọi JS/WebGL phải về main thread).
  - [ ] Decode ảnh bằng ImageSharp (managed) chậm; trình duyệt chỉ có API decode bất đồng bộ.
- [ ] Giảm dừng hình do GC (GC trên WASM không chạy song song).
- [ ] Màn hình tải, service worker để cache.

### Giai đoạn 6 — Deploy
- [ ] Hosting tĩnh. Không cần COOP/COEP vì chạy đơn luồng.

## Rủi ro chính
1. **Theo kịp upstream:** gom thay đổi vào các lớp trừu tượng (host, audio, storage) để dễ rebase.
2. **Thay Realm:** phạm vi lớn, dễ phát sinh lỗi nhiều nơi.
3. **Hiệu năng Mono WASM** với cây drawable lớn, cộng dừng hình do GC.
4. **Bản quyền:** code MIT, nhưng `osu-resources` là CC BY-NC và thương hiệu "osu!" thuộc ppy. Chỉ dùng cá nhân/phi thương mại; không gửi điểm lên server chính thức.

## Ghi chú
- Một số chi tiết kiến trúc osu-framework ở trên dựa trên hiểu biết chung — cần đối chiếu lại khi clone mã nguồn ở Giai đoạn 0.

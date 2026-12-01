# osu! web (port osu!lazer sang WebAssembly)

Chạy osu!lazer (C#/.NET 10) trong trình duyệt bằng .NET `browser-wasm` + WebGL2 + Web Audio.
Kế hoạch và tiến độ chi tiết: [PLAN.md](PLAN.md).

> Chỉ dùng cá nhân/phi thương mại. Mã nguồn osu! là MIT, nhưng `osu-resources` là CC BY-NC và thương hiệu "osu!" thuộc ppy.
> Bản web chạy **offline**, không kết nối server chính thức.

## Cấu trúc

| Thư mục | Nội dung |
|---|---|
| `external/osu`, `external/osu-framework` | Submodule gốc của ppy (tag `2026.1117.0-lazer` / `2026.1117.0`) |
| `patches/` | Sửa đổi cho web trên 2 submodule, áp bằng `tools/apply-patches.ps1` |
| `external/osu-framework/osu.Framework/Platform/Web/` | Host, cửa sổ (canvas), WebGL2, input, shader, bơm task cho web |
| `external/osu-framework/osu.Framework/Audio/Web/` | Backend Web Audio (track, sample, mixer) |
| `src/Realms.Web` | Bản thay thế Realm SDK chạy trong bộ nhớ (lưu JSON) |
| `src/native/webgl_shim.c` | Shim emscripten: tạo context WebGL2, lấy con trỏ hàm GL |
| `src/web/osu-web.js` | Phía JS: canvas, input, Web Audio, lấy shader, vòng lặp frame |
| `src/osu.Web` | App osu! cho trình duyệt |
| `src/SampleGame.Web` | App thử nghiệm của Giai đoạn 1 (box, input, âm thanh) |
| `tools/DevServer` | Server phát triển: phục vụ file tĩnh + biên dịch shader khi thiếu |
| `assets/shader-cache` | Shader đã biên dịch (GLSL ES 3.0), đóng gói kèm bản phát hành |

## Lấy mã nguồn

```powershell
git clone --recurse-submodules https://github.com/longurara/osu-lazer_port_webassembly.git
```

```powershell
./tools/apply-patches.ps1
```

Sau khi sửa code trong `external/`, chạy `./tools/apply-patches.ps1 -Export` để cập nhật `patches/`.

## Yêu cầu

- .NET SDK 10 + workload `wasm-tools`:
  ```powershell
  dotnet workload install wasm-tools
  ```

## Build & chạy

```powershell
./tools/build-web.ps1 -Mode Release
```

```powershell
dotnet build tools/DevServer
```

```powershell
./tools/DevServer/bin/Debug/net10.0/win-x64/DevServer.exe --port 5185 --shader-cache assets/shader-cache --root src/osu.Web/wwwroot --root src/osu.Web/bin/Release/net10.0/wwwroot --root src/web --root maps
```

Mở `http://localhost:5185/`. Kéo-thả file `.osz` vào trang để nhập beatmap
(hoặc khi dev: `?import=<tên file trong maps/>`).

Chế độ build:
- `Debug`: build nhanh, chạy rất chậm (thông dịch + assert).
- `Release`: thông dịch, đủ nhanh để thử gameplay.
- `Aot`: `dotnet publish` có AOT (~10+ phút), nhanh nhất; xuất ra `src/osu.Web/bin/publish-aot/wwwroot`.

Tham số URL khi dev:
- `?import=<file>`: tự nhập beatmap từ dev server.
- `?driver=timer`: chạy frame bằng `MessageChannel` thay vì `requestAnimationFrame` (khi tab bị ẩn/che).

## Hạn chế hiện tại

Xem mục "Lỗi còn lại" / các ô chưa tích trong [PLAN.md](PLAN.md): chưa có video, đổi tốc độ làm đổi cao độ,
không có online, import có thể giật vài giây, bundle rất lớn (chưa tối ưu).

## Giấy phép

Mã của dự án này dùng giấy phép MIT ([LICENSE](LICENSE)), giống osu! và osu!framework.
`osu-resources` (CC BY-NC) và thương hiệu "osu!" của ppy không thuộc phạm vi giấy phép này (xem [NOTICE](NOTICE)).

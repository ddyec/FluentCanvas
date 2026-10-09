# Fluent Canvas

Fluent Canvas is a WinUI 3 desktop image-annotation editor. It supports importing from a file or clipboard, drawing and selecting annotations, region selection and crop, undo/redo, local OCR, themes, zoom, and image export.

## Source recovery note

The original working directory was missing. This project was reconstructed from the retained Codex project history (XAML and project changes) and the currently shipped FluentCanvas assembly (C# business logic recovered with ILSpy). It is a buildable reconstruction, not byte-for-byte original source; generated XAML glue was removed and UI wiring was adapted to the recovered XAML. The current shipping directory was left untouched.

## Build

Requirements: Windows 10 19041 or later, .NET 8 SDK, and the Windows App SDK 1.8 build dependencies restored by NuGet.

```powershell
dotnet build .\FluentCanvas.csproj -c Release -p:Platform=x64
```

OCR model weights are deliberately not included in this repository. The app builds without them; OCR reports a missing-resource error until the files listed in [Assets/OcrModels/README.md](Assets/OcrModels/README.md) are installed.

## Notes

- Image processing and OCR run locally. OCR runs on demand on CPU.
- The translation entry remains a placeholder.
- 多图片：打开对话框支持多选，也可连续粘贴或拖入多张图片。每张图片拥有独立标签、标注、撤销/重做、缩放和 OCR 结果。
- 多窗口：顶部“…”菜单可新建独立窗口，或将当前图及标注合并成副本在新窗口打开。副本不携带原窗口的对象级历史。
- 拼接：打开至少两张图片 → 顶部“拼接图片” → 勾选、排序 → 选择纵向/横向/网格、间距、背景 → 生成预览 → 创建新文档 → 导出。原文档不会被修改。
- “添加图片图层”可将图片放进当前画布，使用对象选择移动、缩放、删除及撤销。
- 未导出的编辑以标签圆点标记；关闭标签或窗口会确认是否丢弃。此版本不自动保存工程，导出是合并后的图片。
- 工作区最多 32 张图片；单张不超过 8000 万像素，工作区底图总像素不超过 1.2 亿。拼接输出最大长边 20000 像素、总像素 8000 万。大图仍会占用较多内存。

## Verification

2026-10-09 tool workflow: freehand mosaic brush (round/square footprint, independent diameter and pixel-block size, one-stroke undo), annotation duplication/z-order/centering, precise/aspect-ratio region selection, line opacity/dashes/double-headed arrows, font styling and custom stickers. Mosaic works from a frozen merged BGRA snapshot and produces a masked annotation patch; it never changes the source file. The blue guide lives in the non-exported overlay. Mosaic processing is limited to 40 million pixels.

Workspace smoke includes pixel-mask edge/single-click/fast-stroke checks, source immutability, style and arrangement undo/redo. Display smoke additionally exercises the actual WinUI RenderTargetBitmap -> mosaic -> undo/redo -> rendered-pixels chain and renders five tool-property panels at native DPI. Mouse feel on the visible desktop still requires manual acceptance; diagnostics are not Computer Use.

The executable explicitly embeds `app.manifest` with Per-Monitor V2 DPI awareness (matching the WinUI Gallery declaration). `FluentCanvas.exe --display-smoke <absolute-report-path>` runs an offscreen, nonactivated native window, reports real window DPI / XAML rasterization scale, validates all sidebar icons, and renders light/dark snapshots. The diagnostic temporarily supplies an opaque background only for its snapshots because RenderTargetBitmap excludes the Mica system backplate. No system display settings are changed.

On the local 150% display, the pre-fix process reported DPI Unaware / 96 DPI / XAML scale 1; the corrected build reports Per-Monitor V2 / 144 DPI / scale 1.5. All sidebar icons use Microsoft Fluent System Icons Regular 20 vector artboards (30 physical pixels at 150%), rather than mixed font glyphs and hand-built paths. See THIRD-PARTY-NOTICES.txt.

`tools/StitchSmoke` covers layout, aspect ratio, order, transparency and input/output limits. Run `dotnet run --project tools/StitchSmoke -c Release`.

The packaged app also supports a hidden native state check: `FluentCanvas.exe --workspace-smoke <absolute-report-path>`. It checks tab/window state isolation, undo/redo, crop undo, OCR overlay restoration, image-layer deletion order and invalid imports. It does not activate a visible window. These checks do not replace manual visual acceptance of drag gestures, rendering/export at different Windows DPI levels or the stitching dialog.

See `THIRD-PARTY-NOTICES.txt` for dependency/model attribution.

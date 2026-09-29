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
- The multi-image composition workflow has not been implemented in this source-recovery pass.
- This reconstruction was build-verified. GUI interaction has not been re-accepted after source recovery.

See `THIRD-PARTY-NOTICES.txt` for dependency/model attribution.

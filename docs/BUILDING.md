# Building and running Adenvo Frame

All commands run in this folder (`D:\Downloads\Adenvo\adenvo`).

Requirements: .NET SDK 10.0, and FFmpeg + ffprobe on `PATH` (or in `ADENVO_FFMPEG_DIR`).
On Windows: `winget install Gyan.FFmpeg`.

```
dotnet build Adenvo.Frame.slnx
dotnet test Adenvo.Frame.slnx
dotnet run --project src/Adenvo.Frame.App
```

Release folder for Windows (self-contained, no .NET install needed on the target PC):

```
dotnet publish src/Adenvo.Frame.App/Adenvo.Frame.App.csproj -c Release -r win-x64 --self-contained true -o dist/AdenvoFrame-win-x64
```

Start `dist/AdenvoFrame-win-x64/AdenvoFrame.exe`. The whole folder can be copied to another PC;
that PC still needs FFmpeg (see `DEPENDENCIES.md` for why it is not bundled yet).

UI tests run headless with real Skia rendering. To also save a screenshot of the workspace:
set `ADENVO_SCREENSHOT_DIR` to a folder before `dotnet test`.

Projects: `src/Adenvo.Frame.Core` (model, time, command engine, persistence – no I/O to media),
`src/Adenvo.Frame.Media` (FFmpeg probe, render graph, preview frames, export and verification),
`src/Adenvo.Frame.App` (Avalonia desktop workspace), `tests/` (engine/media tests with generated real
media, and headless UI tests).

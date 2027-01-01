<p align="center">
  <img src="src/Adenvo.Frame.App/Assets/adenvo-frame-mark.png" alt="Adenvo Frame logo" width="140">
</p>

<h1 align="center">Adenvo Frame</h1>

<p align="center">
  An open-source desktop video editor that works offline.<br>
  Multitrack timeline, effects, colour tools, masks, titles and verified export. No account, no cloud, no telemetry in the app.
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache 2.0" src="https://img.shields.io/badge/license-Apache--2.0-blue"></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Platform: Windows" src="https://img.shields.io/badge/platform-Windows-0078D4">
  <img alt="Status: early development" src="https://img.shields.io/badge/status-early%20development-orange">
</p>

<p align="center"><b>English</b> · <a href="README.uz.md">O‘zbekcha</a></p>

![Adenvo Frame workspace: media panel, program monitor, colour tools and timeline](docs/images/workspace.png)

> [!NOTE]
> Adenvo Frame is in early development. The features below work and are covered by tests unless noted in
> [docs/STATUS.md](docs/STATUS.md), but the project format and interface can still change. Keep copies of important work.

## Quick start

You need 64-bit Windows (tested on Windows 11). In PowerShell, from the repository folder:

```powershell
powershell -ExecutionPolicy Bypass -File .\setup.ps1 -Run
```

The script checks for the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and
[FFmpeg](https://ffmpeg.org/), asks before installing anything that is missing, then builds, tests and starts the editor.

| Option | What it does |
|---|---|
| `-CheckOnly` | Reports missing tools. Installs and builds nothing. |
| `-Yes` | Installs missing tools without asking and accepts their package agreements. |
| `-SkipTests` | Builds without running the tests. |
| `-Publish` | Also creates a self-contained release in `dist\AdenvoFrame-win-x64`. |
| `-Run` | Starts the editor at the end. |

To do each step yourself, or if something goes wrong, see [docs/BUILDING.md](docs/BUILDING.md).

## What it can do

| Area | Available now |
|---|---|
| **Timeline** | Multiple video and audio tracks, linked audio, split, trim, ripple delete, snapping, multi-select, grouping, freeze frame, solo, mute and lock |
| **Speed** | 0.1× to 10× with pitch-preserving audio, and keyframed speed ramps |
| **Effects** | 21 effects, including blurs, mosaic, glow, film grain, drop shadow, corner pin and sky replacement |
| **Animation** | Keyframes with five easing types, a curve editor, auto-key and one-click presets |
| **Colour** | Colour correction, curves, lift/gamma/gain wheels, HSL secondary, creative looks, waveform, RGB parade, histogram and vectorscope |
| **Masks** | Rectangle, ellipse and Bézier path masks with feather, expansion, invert and combine modes |
| **Titles** | Unicode text, seven templates, decorative frames and a pen tool for shapes |
| **Transitions** | 14 types, including dissolves, wipes, pushes, slides, zoom, blur and spin |
| **Sound** | 42 original built-in sound effects, clip gain and track volume |
| **Projects** | Autosave, crash recovery, backups, relinking, and `.adenvo` packages that carry the project with its media |
| **Export** | H.264/AAC MP4 and WAV, range and per-clip export, with every file decoded and checked afterwards |

**Not built yet:** subtitles, audio meters and EQ, LUT import, motion tracking, GPU acceleration, proxies, AI-assisted
editing, an MCP server, an installer, and macOS or Linux builds.

## First edit

1. Choose **New project** and pick a format.
2. Press <kbd>Ctrl</kbd>+<kbd>I</kbd> to import media, then drag it onto the timeline.
3. Move the playhead and press <kbd>S</kbd> to split. Press <kbd>Delete</kbd> to remove a clip.
4. Drag an effect, transition or title from the left panels onto the timeline.
5. Press <kbd>Ctrl</kbd>+<kbd>E</kbd> to export.

| Shortcut | Action | Shortcut | Action |
|---|---|---|---|
| <kbd>Space</kbd> | Play or pause | <kbd>Ctrl</kbd>+<kbd>Z</kbd> / <kbd>Ctrl</kbd>+<kbd>Y</kbd> | Undo / redo |
| <kbd>←</kbd> / <kbd>→</kbd> | Step one frame | <kbd>Shift</kbd>+<kbd>Delete</kbd> | Ripple delete |
| <kbd>V</kbd> / <kbd>C</kbd> / <kbd>R</kbd> | Select / razor / rate stretch | <kbd>Ctrl</kbd>+<kbd>T</kbd> | Add a title |
| <kbd>P</kbd> | Pen tool | <kbd>Ctrl</kbd>+<kbd>D</kbd> | Add a transition |
| <kbd>Shift</kbd>+<kbd>A</kbd> | Auto-key on or off | <kbd>F1</kbd> | Search all commands |

## Scripted editing

**Sequence › Script editor** runs Adenvo Script, a small command language for repeatable edits. A script is one undo
step. If a line fails, nothing changes. Scripts cannot run programs, open files or use the network.

```text
place "clip.mp4" at 0s                      # the media must already be in the project
effect gaussian_blur radius=8 on @last
title "Hello world" at 0s length 3s
animate fade_in on @last
```

## How it works

```mermaid
flowchart LR
    UI[Desktop UI] --> Engine[Command engine]
    Script[Adenvo Script] --> Engine
    Engine --> Project[(Project model)]
    Project --> Compositor[Skia compositor]
    Decode[FFmpeg decode] --> Compositor
    Compositor --> Preview[Preview and playback]
    Compositor --> Export[FFmpeg encode and verify]
```

- **One way to edit.** The interface and scripts use the same typed commands. Each one is validated and can be undone.
- **One renderer.** Preview, playback and export share a compositor, and tests compare exported frames with the preview.
- **Exact time.** Frame rates are rational numbers and timeline positions are whole frames, so edits do not drift.

| Folder | Contents |
|---|---|
| `src/Adenvo.Frame.Core` | Project model, time, commands, effects catalogue, saving and scripting |
| `src/Adenvo.Frame.Media` | FFmpeg integration, compositor, playback, sound library and export |
| `src/Adenvo.Frame.App` | Avalonia desktop interface |
| `tests/` | Engine and media tests, and headless interface tests |

## Privacy

The application code makes no network requests and needs no API key. Your media stays on your computer. Settings and
autosaves are stored in your Windows user profile. To report a vulnerability, see [SECURITY.md](SECURITY.md).

## Documentation

- [Building and troubleshooting](docs/BUILDING.md)
- [Feature status, evidence and known gaps](docs/STATUS.md)
- [Colour pipeline](docs/COLOR_PIPELINE.md)
- [Dependencies and licences](docs/DEPENDENCIES.md)
- [Contributing](CONTRIBUTING.md)

## Credits

Built with [Claude Code](https://claude.com/claude-code), [Avalonia](https://avaloniaui.net), [SkiaSharp](https://github.com/mono/SkiaSharp) and
[FFmpeg](https://ffmpeg.org).

## License

Adenvo Frame is released under the [Apache License 2.0](LICENSE). FFmpeg is a separate program with its own licence and
is not included in this repository. See [docs/DEPENDENCIES.md](docs/DEPENDENCIES.md).

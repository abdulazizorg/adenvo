# Dependency and license register

Every third-party component is pinned in `Directory.Packages.props` and listed here before use.
"Shipped" means it is copied into the release folder (`dist/AdenvoFrame-win-x64`).

## Shipped with the application

| Component | Version | License | Source | Obligations / notes |
|---|---|---|---|---|
| .NET runtime (self-contained) | 10.0 | MIT | github.com/dotnet/runtime | Include MIT notice and third-party notices file of the runtime |
| Avalonia, Avalonia.Desktop, Avalonia.Themes.Fluent, Avalonia.Win32, Avalonia.Skia, Avalonia.FreeDesktop, Avalonia.Native, Avalonia.X11, Avalonia.Remote.Protocol | 11.3.22 | MIT | github.com/AvaloniaUI/Avalonia | Include MIT notice |
| Avalonia.Controls.ColorPicker | 11.3.22 | MIT | github.com/AvaloniaUI/Avalonia | Colour pickers in the title inspector; include MIT notice |
| Avalonia.Angle.Windows.Natives | 2.1.25547.20250602 | BSD-3-Clause (ANGLE) | github.com/AvaloniaUI/angle | Include ANGLE BSD notice |
| SkiaSharp + native assets | 2.88.9 | MIT (SkiaSharp), BSD-3-Clause (Skia) | github.com/mono/SkiaSharp | Include both notices. Direct dependency of `Adenvo.Frame.Media` (compositor and effects), pinned in `Directory.Packages.props` |
| HarfBuzzSharp + native assets | 8.3.1.1 | MIT (wrapper), "Old MIT" (HarfBuzz) | github.com/mono/SkiaSharp | Include notices |
| MicroCom.Runtime | 0.11.0 | MIT | github.com/kekekeks/MicroCom | Include notice |
| Tmds.DBus.Protocol | 0.21.3 | MIT | github.com/tmds/Tmds.DBus | Linux only at runtime |

Before the first public release a `THIRD-PARTY-NOTICES.txt` must be generated from this table and shipped.

## Build-time only (not shipped)

| Component | Version | License | Notes |
|---|---|---|---|
| Avalonia.BuildServices | 11.3.2 | MIT | Sends anonymous build telemetry by default. Set the environment variable `AVALONIA_TELEMETRY_OPTOUT=1` on build machines. Does not run inside the shipped app. |
| xunit, xunit.runner.visualstudio | 2.9.3 / 3.1.5 | Apache-2.0 | Tests |
| Microsoft.NET.Test.Sdk | 18.11.0 | MIT | Tests |
| Avalonia.Headless.XUnit | 11.3.22 | MIT | UI integration tests |

## External tool, not shipped: FFmpeg

Adenvo Frame calls `ffmpeg` / `ffprobe` as separate processes (no linking). It looks in `ADENVO_FFMPEG_DIR`,
then an `ffmpeg` folder next to the app, then `PATH`. Development uses the user's system install
(gyan.dev 9.0.2 "full" build, which is **GPL-3.0** because it includes libx264 and other GPL parts).

Decision required before bundling FFmpeg in an installer:
- Shipping a GPL build (needed for libx264 H.264 encoding) requires shipping or offering its exact source
  and the GPL text, and carries H.264/AAC patent considerations in some countries.
- Alternative: ship an LGPL build and encode H.264 through OS / hardware encoders (Media Foundation,
  NVENC, QSV, AMF), which changes the export presets and needs its own verification.
Until this is decided, FFmpeg stays a user-installed prerequisite.

## AI models, fonts, codecs

None are used or shipped yet.

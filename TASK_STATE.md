# Task state (handoff)

Updated 2026-10-28.

Stack: .NET 10 + Avalonia 11.3.22 desktop app; SkiaSharp 2.88.9 compositor; FFmpeg/ffprobe as external
processes (decode, audio mix, encode). Solution `Adenvo.Frame.slnx`. See `docs/BUILDING.md`, feature truth in
`docs/STATUS.md`, licences in `docs/DEPENDENCIES.md`.

Done: increment 1 (engine, persistence, import, timeline, viewer, verified export) and increment 2
(real-time playback with audio clock, timeline filmstrip, Skia compositor shared by viewer/playback/export,
transforms, keyframes with easing, effect stack with 9 effects, precision inspector, project format v2 with
migration) and increment 3 (title clips with fill/outline/shadow/background, Ctrl+T, title inspector).
Increment 4: transitions (9 types, handle checks, pruning with notes) and Explorer drag-and-drop import.
Increment 5: home screen with recent projects (thumbnails), new-project dialog, project tabs (EditorView per tab, MainWindow hosts tabs + menu), palette from the earlier Adenvo design.
Increments 6–8: NLE ease of use (drag-and-drop, Effects/Sounds panels, Selection/Razor tools), professional redesign (tokens, icons, monitor transport, timeline headers, tested at 1366–2560 px), original SFX library.
61 engine/media + 14 headless UI tests pass. Code lives in D:\Downloads\Adenvo\adenvo.
The governing requirement list is the owner's master instruction; progress against it and the next tasks are in docs/FEATURE_INVENTORY.md.

Machine note: the development laptop has 7.7 GB RAM and often < 1 GB free; build with
`dotnet build -m:1 -p:UseSharedCompilation=false` when MSBuild runs out of memory.

Next increments, in order:
3. Color: curves, lift/gamma/gain wheels, LUT import, scopes (waveform, histogram, vectorscope).
4. Masks (rectangle, ellipse, bezier) with feather/invert/animation.
5. Audio: track mixer, pan, fades, meters, EQ/compressor/limiter, loudness normalization.
6. Subtitles SRT/VTT import/export, burn-in.
7. Voice generation (TTS) from a local open model after licence review (candidates: Piper voices, Kokoro-82M).
8. Settings dialog, remappable shortcuts, MCP server over the command engine.

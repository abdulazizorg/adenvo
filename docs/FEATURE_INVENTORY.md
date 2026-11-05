# Feature inventory against the master instruction

> **Stale (2026-11-05):** several rows below say "missing" for features that now exist (speed and ramps, multi-select, solo, duplicate, copy/paste, colour wheels, HSL, scopes, title presets, rate stretch). `STATUS.md` increments 13–20 are the current record; this file will be rewritten as the evidence-labelled feature matrix.

Updated 2026-10-28. Status words: **Done** (UI + engine + save + undo + preview/export + tests), **Partial**
(the named part works), **Planned** (nothing built yet). Evidence for Done/Partial rows is in `STATUS.md`.
Numbers refer to the sections of the owner's master instruction.

| § | Area | Status | What exists / what is missing |
|---|---|---|---|
| 1 | Inspection | Done | Active code is the .NET 10 + Avalonia app in `D:\Downloads\Adenvo\adenvo` (not a git repo). The Tauri/TypeScript code exists only in the read-only reference folder and is not used. |
| 2 | References & licences | Partial | `REFERENCES.md` covers Earshot, Openverse, RealSFX, HyperFrames, Remotion, OneTake, Collage, OpusClip, Kdenlive/Shotcut/OpenShot. Not yet: Resolve/FCP/Blender/OTIO/OCIO/OpenCV/Motion Canvas/OpenCut write-ups. |
| 3 | Desktop app | Partial | Self-contained Windows build (no Node.js), native file dialogs, autosave, recovery, offline editing. Missing: installer, file association, notifications, hardware acceleration, credential storage. |
| 4 | Visual design | Partial | Design tokens, compact type, original icons, tooltips, 1366–2560 px layouts tested. Missing: light/system theme, UZ/RU UI, UI scale setting. |
| 5 | Home screen | Partial | Recent projects with real thumbnail/format/age, search, open, show in folder, remove, recovery, new/open. Missing: templates, preferences, help, version label, pin, rename, sort, list view, duration column. |
| 5 | New Project dialog | Partial | Name, location, resolution/frame-rate presets incl. 16:9, 9:16, 1:1, 4K. Missing: 4:5, 21:9, custom size, PAR, colour space, sample rate, proxy/autosave options, templates. |
| 6 | Editor layout | Partial | Menu (File/Edit/Sequence/View/Help), Project/Effects/Sounds panels, Program monitor, Effect Controls, Timeline, project tabs, Editing/Effects workspaces, resizable splitters. Missing: other menus, docking/floating, saved layouts, Source monitor, other panels and workspaces. |
| 7 | Timeline | Partial | Multitrack video/audio, linked A/V, visibility/lock/mute, ruler, timecode, playhead, zoom, track height, filmstrips, waveforms, effect badges, transitions, drag-and-drop, snapping while dragging, Selection/Razor tools, split, ripple delete. Missing: markers, caption/adjustment tracks, nesting, grouping, multi-select, solo, thumbnail modes, and the other edit tools (ripple/roll/slip/slide/rate stretch/insert/overwrite/lift/extract/duplicate/copy-paste/match frame/replace). |
| 8 | Media import | Partial | ffprobe metadata, corrupt-file rejection, thumbnails, waveforms, relink, search, drag from Explorer. Missing: bins, sorting, proxies, image sequences, subtitle/audio track listing, colour metadata display. |
| 9 | YouTube/URL import | Planned | Needs a legal-metadata path (no DRM bypass); not started. |
| 10 | Monitors | Partial | Program monitor: play/pause with audio, frame step, J/K/L (J reports "not implemented"), resolution, safe margins, scrub bar. Missing: Source monitor, in/out, loop, zoom, full screen, grid, transparency grid, transform/mask handles, before/after, export frame. |
| 11 | Speed & time | Planned | |
| 12 | Effect architecture | Partial | Ordered stack, enable/bypass, parameters with drag/wheel/typing, reset, keyframes with easing, reorder, save/undo, preview = export, browser with search and drag-drop. Copy/paste effects between clips and project tabs, 11 one-click animation presets. Missing: masks per effect, saved effect presets, favourites/recent, hover preview, MCP. |
| 13 | Blur & sharpen | Partial | Gaussian, Directional, Radial (zoom), Mosaic, Sharpen. Missing: the rest of the list (lens, camera shake, tilt-shift …). |
| 14 | Colour | Partial | Colour Correction (exposure, contrast, brightness, saturation, temperature, tint), Vignette. Curves (RGB + R/G/B, editor in Effect Controls), Black & White, Tint, Invert, Shadows/Highlights. Missing: wheels, HSL, LUTs, colour management, scopes, Color workspace. |
| 15 | Lighting | Partial | Point Light (honestly labelled 2D), Glow, Vignette. Missing: the other light types, multiple-light editor. |
| 16–17 | Distortion, stylize, generate | Planned | |
| 18 | Masks & keying | Partial | Rectangle/ellipse alpha masks with feather, expansion, opacity, invert, Add/Subtract/Intersect, keyframes, monitor outline + centre drag handle; Crop effect. Missing: polygon/bezier/freehand/brush/gradient/luma/track mattes, per-effect masks, keying. |
| 19–20 | Object selection, tracking, stabilisation | Planned | Requires a segmentation/tracking model decision. |
| 21 | Transitions | Partial | Cross Dissolve, Dip to Black/White, Wipe ×4, Push ×2, with duration/alignment/easing and handle checks. Missing: the other ~20 types and audio crossfades. |
| 22 | Animation & motion graphics | Partial | Position/scale/rotation/opacity keyframes with five easings, split/trim-safe. Missing: anchor, skew, motion blur, graph editor, motion paths, parenting, shapes, expressions, particles. |
| 23 | Titles | Partial | Unicode titles: font, size, bold/italic, alignment, spacing, wrap, fill, outline, shadow, background, transforms/effects. Missing: presets (lower thirds…), gradients, text animators, SVG, complex-script shaping. |
| 24 | Audio | Partial | Multitrack mix, clip gain, mute, waveforms, real-time audio playback, sample-exact export. Missing: pan, fades, keyframed volume, effects, meters, ducking, loudness, recording. |
| 25 | SFX library | Partial | 27 original synthesised effects in 16 categories with preview, waveform, duration, tags, search, favourites, licence text, drag/double-click to timeline. Missing: Openverse search, Earshot integration (both researched). |
| 26 | Subtitles | Planned | |
| 27–28 | Long-video understanding, AI editing | Planned | No AI features yet; editing works without AI. |
| 29 | MCP + editing API | Partial | Typed, validated, transactional command engine with dry run, revision check, undo/redo and audit log is the single edit path. Missing: the MCP server process and tool schemas. |
| 30 | Script API | Partial | Adenvo Script editor: readable editing commands compiled to the typed command engine, dry run, one undo step, line-numbered errors, timeline → script. Missing: variables/loops, file import from scripts, syntax highlighting. |
| 31–33 | Coordinates API, headless/remote engine, model integration | Planned | |
| 34 | Export | Partial | H.264 MP4 ×2, WAV; range export; progress, cancel, overwrite confirmation, full-decode verification. Missing: MOV/WebM/GIF/image sequences/alpha, custom size/fps/bitrate, hardware encoders, ETA, retry, queue. |
| 35 | Projects & history | Partial | Save/as, autosave, recovery, recent, versioned schema (v3) with migrations, atomic writes, backups, relink, shareable .adenvo package (project + media + checksums) and Windows file association. Missing: history panel, snapshots, project versions, missing-font/codec warnings. |
| 36 | Settings | Planned | Only view-level preferences exist (preview resolution in the monitor). |
| 37 | Templates | Planned | |
| 38 | Performance | Partial | Bounded decode queues, background rendering, adaptive preview resolution, frame dropping with audio clock; measured 0 dropped frames at 960×540/1280×720 on the test laptop. Missing: proxies, GPU acceleration, cache budgets. |
| 39 | Security | Partial | Validation of every loaded project/command, argument-list process calls, no uploads, no telemetry. Missing: MCP permissions (no MCP yet), secret storage (no secrets yet). |
| 40–42 | Completeness | Ongoing | This file plus `STATUS.md` are the honest record. |

## Next engineering tasks (in order)

2. Colour: lift/gamma/gain, LUT import, scopes, Color workspace.
3. Audio: pan, fades, keyframed volume, meters, EQ/compressor/limiter, loudness normalisation.
4. Subtitles: SRT/VTT import/export, caption track, global styles with overrides, burn-in.
5. Timeline tools: markers, ripple/roll/slip/slide, in/out.
6. MCP server over the command engine (local only, authenticated), then headless CLI.
7. Export formats (WebM, MOV/ProRes, GIF, image sequences) and settings dialog.

# Task state (handoff checkpoint)

Updated 2026-11-05 after increment 23. Feature truth: `docs/STATUS.md` (increments 20–23 use evidence labels:
"run this session" / "historical" / "source confirmed"). Colour semantics: `docs/COLOR_PIPELINE.md`.
Licences: `docs/DEPENDENCIES.md`. Build notes: `docs/BUILDING.md`. `docs/FEATURE_INVENTORY.md` is stale (marked).

Stack: .NET 10 + Avalonia 11.3.22, SkiaSharp 2.88.9 compositor shared by preview/playback/export, FFmpeg as an
external process. Solution `Adenvo.Frame.slnx`. Git repository (baseline `eb92500`); commit each increment.

## Working rules agreed with the owner (2026-11-05)

- Evidence first: audit, then small complete increments (UI + engine + persistence + undo + preview/export + tests).
- Report in Uzbek: what works, checks actually run, limitations, next increment. Tests are the agent's own checks.
- Keep Auto Color's button removed. Keep opaque-black export; transparent output is a separate future feature.
- Low-memory laptop (7.7 GB, often < 1 GB commit headroom): build with `-m:1 -p:UseSharedCompilation=false`,
  run `dotnet build-server shutdown` before UI/export test runs.

## Done in this session

20 monitor zoom/pan/checkerboard/Fit-Fill · 21 Color tab foundation (sections, in-place looks, reset/bypass, scopes
validated) · 22 Ctrl+drag anchor with compensation, crop mode · 23 polygon/Bézier path masks with mask pen.
Last run: 115 engine + 40 UI tests pass (TRX logs were kept in the session scratchpad, not in the repo).

## Next increments, in the owner's order

C. Background job system (queued/running/completed/failed/cancelled, progress, cancellation, bounded concurrency,
   atomic commits, stale-result protection) and a derived-asset store: identity = media content hash (background
   hashing, size/mtime only as a lookup accelerator) + source-time range (timestamps / indexed frame map for VFR)
   + algorithm/model version + parameters + resolution + decode normalisation; separate regenerable caches from
   project-referenced and user-corrected assets; never evict the latter; define save/relink/package behaviour.
D. Point tracking, then planar (homography) tracking with confidence, manual correction, scene-cut stop; attach an
   image/text to a tracked wall via Corner Pin data; occlusion matte. Resolution-aware error thresholds defined
   before testing on real sequences.
E. Background removal: segmentation vs fine matting (licence review of models first; nothing downloaded yet).
F. Object removal: tracked masks + clone/patch + clean plate; model inpainting only after backend validation.
G. Face-region tracking and targeted blemish healing.
H. Remaining timeline (markers, in/out, source monitor, roll/slip/slide), audio (pan, fades, meters, loudness),
   captions (SRT/VTT), export formats (gated by an encoder probe), workspace/localisation.

Backlog notes kept from reviews: checkerboard during playback; runtime check at non-100 % Windows scaling; preview
render capped at 1920 px; crop handles unavailable after Corner Pin/Drop Shadow; path outlines not animated; no
vertex add/remove; colour pipeline is 8-bit display-referred (versioned higher-precision pipeline, LUTs, hue curves,
HSL matte view, shot matching all planned).

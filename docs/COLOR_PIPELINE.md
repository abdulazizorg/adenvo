# Colour pipeline — current semantics (recorded 2026-11-05)

This describes what the code does today (`src/Adenvo.Frame.Media/Compose/EffectProcessor.cs`, `Compositor.cs`,
`ClipDecoder.cs`). It is the baseline that old projects depend on; increment 21 did not change any processing.
Pinned by tests: `ColorTests.Color_correction_matrix_keeps_its_documented_display_referred_semantics`,
`ColorTests.A_full_grade_renders_identically_after_save_and_reopen_and_matches_export`,
`MonitorTests.Hd_video_decodes_with_bt709_coefficients_tagged_or_not`.

## Signal path

| Stage | What happens | Precision / range |
|---|---|---|
| Decode | FFmpeg converts Y′CbCr to RGBA with `scale … out_range=pc`. Matrix: taken from the stream tags; untagged HD H.264 was measured to decode with BT.709 (fixture test). SD and other untagged cases are not tested. | 8-bit, full range 0–255, gamma-encoded (display-referred) R′G′B′ |
| Fit | Scaled (bicubic) to the fitted size inside the sequence frame | 8-bit |
| Clip effects | Applied **in stack order** (top of Effect Controls first) to the fitted picture, before the clip's transform. Disabled effects are skipped. | Each effect reads and writes an 8-bit Skia raster image (premultiplied alpha). Matrix and table effects quantise to 8 bits after **every** effect. |
| Masks | Clip masks cut alpha after the effects | 8-bit alpha |
| Transform + compositing | Source-over onto opaque black (export, playback) or transparent (viewer checkerboard only) | 8-bit premultiplied |
| Export | `scale=out_color_matrix=bt709:out_range=tv` → yuv420p, tagged BT.709 primaries/transfer/matrix, limited range | 8-bit 4:2:0 |

There is **no** scene-linear working space, no colour management between input and output colour spaces, no HDR,
and no higher-precision intermediate. BT.709 tags on exported files describe the encoding; they do not mean the
preview is colour-managed.

## Alpha and clipping

- Effects run on premultiplied 8-bit images. Matrix effects (Color Correction, Black & White, Tint, Invert) use Skia
  colour filters, which unpremultiply internally; table effects (Curves, Color Wheels, Shadows / Highlights) apply
  per-channel tables. HSL Secondary reads unpremultiplied pixels explicitly.
- Values are clamped to 0–255 after each effect, so a later effect cannot recover highlights an earlier one clipped.

## Effects edited by the Color tab

| Effect (type) | Parameters | Exact operation |
|---|---|---|
| Color Correction (`color`) | exposure −4…4 stops, contrast −100…100, brightness −100…100, saturation 0…300 %, temperature −100…100, tint −100…100 | One 4×5 colour matrix on encoded values: per-channel gain `2^exposure × (1 + contrast/100) × wb`, with wb = (1 + T·0.25, 1 − tint·0.25, 1 − T·0.25) for T = temperature/100; saturation mixes with BT.709 luma (0.2126, 0.7152, 0.0722); offset `0.5 − 0.5·c + brightness/200`. "Exposure" is a **display-referred gain**, not scene-linear exposure. |
| Shadows / Highlights (`shadows_highlights`) | shadows, highlights −100…100 | Global per-channel tone table (not local/adaptive) |
| Curves (`curves`) | 5 fixed input points (0, 25, 50, 75, 100 %) for RGB, R, G, B | Per-channel curve first, then the RGB curve, as 8-bit tables |
| Color Wheels (`color_wheels`) | hue/amount/level for lift, gamma, gain | Per channel: `y = x·gain + lift·(1 − x)`, then `y^(1/γ)`; hue pushes are balanced so neutral grey keeps its brightness |
| HSL Secondary (`hsl_secondary`) | target hue, range, softness, minimum saturation, hue shift, saturation, lightness | Per pixel in HSL on unpremultiplied colour; selection by hue only, soft edge, greys below the saturation floor ignored |
| Vignette (`vignette`) | amount, size, softness | Radial darkening of the clip picture |

Creative Looks are presets of Color Correction and Curves values (`AutoColor.Looks`). Sky Replace is a separate
effect (Effects › Light) and is not part of the Color tab.

## Scopes

Input: the Program monitor frame after compositing over black, at preview resolution (≤ 1280 px wide in Fit view),
8-bit full-range R′G′B′. Waveform = BT.709 luma Y′ of encoded values; parade = R′, G′, B′ code values;
histogram = per-channel code values; vectorscope = BT.709 Cb/Cr with 75 % colour-bar targets. Sampling: about
60 000 pixels per frame. Clipping warning: share of pixels ≤ 1 or ≥ 254 in all channels (letterbox counts as black).
Maths in `ScopeMath`, tested on synthetic frames (`ColorTests.Scope_maths_match_bt709_definitions_on_synthetic_frames`).

## Planned (not implemented)

Versioned processing so new grades can use a higher-precision working space without changing old projects;
properly defined exposure in a linear working space; LUT import with intensity; free-position curves and hue curves;
HSL qualification by saturation/luminance with matte view and eyedroppers; shot matching; colour management and HDR
only with a complete, measured pipeline.

# Adenvo Frame – feature status

Last updated: 2026-10-28. Build: early development (increments 1–10). Full map against the master instruction: `FEATURE_INVENTORY.md`. Project format v3.

A feature is **Done** only when UI, engine, persistence, undo, render/export and tests work together.
**Partial** means some of those layers exist; the gap is named. **Planned** means no implementation yet.
Nothing in this file is claimed without the test or check listed next to it.

Test hardware for all measurements: Intel Core i5-1334U, 7.7 GB RAM, Intel UHD Graphics, Windows 11,
.NET SDK 10.0.400, FFmpeg 9.0.2 (gyan.dev full build, system install).

## Render architecture

One compositor (`Media/Compose/Compositor.cs`, SkiaSharp CPU raster) produces every picture: viewer frames,
real-time playback and export. FFmpeg decodes clip pictures (fitted to the canvas) and encodes the output;
one FFmpeg audio graph (`Render/RenderGraph.cs`) mixes sound for playback and export. Pixel-sized parameters
are in sequence pixels and scale with the canvas, so a half-size preview matches the full-size export.

## Increment 1 – import, edit, save, reopen, export

| Area | Status | Evidence / gap |
|---|---|---|
| Rational time, integer frames, timecode, sample-exact positions | Done | `CoreTests`, `Sample_to_frame_inverts_frame_to_sample` |
| Typed command engine (UI uses it exclusively), transactions, undo/redo, revision check, dry run, gesture merge | Done | `CoreTests`; `Merge_key_collapses_a_drag_into_one_undo_step`; UI test `Place_split_undo_redo_through_keyboard` |
| Project save / open, atomic write, `.bak` backup, versioned schema (v2), migration v1→v2 | Done | `PersistenceTests`, `Version_1_clip_opacity_migrates_to_transform_opacity`; UI test `Save_and_reopen_keeps_the_edit` |
| Autosave and crash recovery (titled and untitled projects) | Partial | Engine + store tested; the recovery prompt in the window has no automated UI test yet |
| Media import with ffprobe, rejection of corrupt / non-media files | Done | `Probe_identifies_kinds_and_exact_values`, `Probe_rejects_corrupt_and_non_media` |
| Missing media: offline state, relocation next to moved project, relink | Partial | Relocation and offline reporting tested; Relink button has no automated UI test |
| Media bin with thumbnails and metadata | Done (basic) | `Waveform_and_thumbnail_are_real`; bins/folders and search are planned |
| Timeline: video/audio tracks, linked A/V, place, move, trim, split, delete, ripple delete, lock, mute | Done (basic) | `Split_trim_and_ripple_delete_keep_sync`, `Overlap_lock_and_source_range_are_rejected`, UI tests |
| Timeline filmstrip on video clips, waveforms on audio clips | Done | `Filmstrip_tiles_follow_source_time` (tiles come from keyframes: navigation aid, not frame-exact) |
| Timeline snapping (edges/playhead while dragging) | Partial | Drag snapping exists; markers, multi-select, slip/slide/roll, insert/overwrite, nesting, speed are planned |
| Viewer: exact frame at playhead, frame stepping, safe guides, Full/Half/Quarter quality | Done | `Preview_frame_matches_exported_frame`, UI test `Viewer_renders_the_frame_at_the_playhead` |
| Real-time playback with audio (Space, L, K) | Done | `Plays_exact_frames_in_order_with_the_full_audio_range` (every played frame equals the viewer frame), UI test `Space_plays_to_the_end_and_edits_stop_playback`; WinMM output on Windows, silent clock elsewhere. Reverse (J) and shuttle speeds are planned |
| Export H.264/AAC MP4 (two presets), WAV, range export, progress, cancel, overwrite confirmation, full decode verification | Done | `Import_edit_save_reopen_export_keeps_exact_frames`, `Range_export_still_image_and_muted_track`, `Export_refuses_overwrite_and_cleans_up_on_cancel` |
| A/V sync through edits, mixed sample rates | Done | `Audio_and_video_stay_in_sync_after_offset_edits`, `Mixed_sample_rate_audio_export_is_sample_exact` |

## Increment 2 – transforms, effects, keyframes

| Area | Status | Evidence / gap |
|---|---|---|
| Transform: position X/Y, scale, rotation, opacity (sequence pixels, scale with preview size) | Done | `Transform_scales_with_preview_size` |
| Keyframes with Linear / Hold / Ease In / Ease Out / Ease In-Out, kept at the same sequence time through split and trim | Done | `Keyframes_interpolate_with_easing_and_hold_outside_the_range`, `Split_and_trim_keep_animation_at_the_same_sequence_time` |
| Effect stack: add, remove, reorder, enable/bypass, per-parameter keyframes, validation of untrusted files | Done | `Effect_commands_validate_undo_and_survive_save_reopen`, `Audio_clips_reject_video_effects` |
| Gaussian blur, directional blur, mosaic, sharpen | Done | `Blur_sharpen_mosaic_and_color_change_pixels_as_intended` (directional blur has no pixel test yet) |
| Color correction: exposure, contrast, brightness, saturation, temperature, tint | Done (display-referred) | Same test + `Exposure_glow_vignette_and_light_behave_physically_plausibly`; works on Rec.709 gamma values, not scene-linear |
| Glow, vignette, point light (simulated 2D light, honestly labelled), crop | Done | `Exposure_glow_vignette_and_light_behave_physically_plausibly` (glow and crop have no pixel test yet) |
| Animated effects in export identical to preview | Done | `Keyframed_opacity_and_effects_export_exactly_like_preview` |
| Inspector: precision values (drag, Shift/Ctrl, wheel, arrows, typing), reset, keyframe toggle/navigation, easing | Done (basic) | UI test `Inspector_shows_the_effect_stack_and_viewer_renders_effects`; screenshot `docs/screenshots/effects.png`. Drag-to-reorder effects, presets and copy/paste are planned |
| Masks, tracking, blend modes, LUTs, curves, wheels, scopes | Planned | |

## Increment 3 – titles

| Area | Status | Evidence / gap |
|---|---|---|
| Title clips (Ctrl+T / Title button): Unicode text, font, size, bold/italic, alignment, line spacing, tracking, wrap width | Done | `Title_commands_validate_and_round_trip`, `Unicode_wraps_and_respects_alignment`, UI test `Ctrl_T_adds_an_editable_title_above_the_video`, screenshot `docs/screenshots/title.png` |
| Fill, outline, drop shadow, background box (colour pickers with alpha) | Done | `Text_fill_outline_and_background_render_where_expected` |
| Titles take transforms, keyframes and effects like video clips; preview equals export | Done | Same test (transform at full and half size), `Title_over_video_exports_like_preview` |
| Complex-script shaping (Arabic joining, Indic), per-word styling, text animation presets, SVG | Planned | Text is drawn per line without HarfBuzz shaping |

## Increment 4 – transitions and system file drop

| Area | Status | Evidence / gap |
|---|---|---|
| Transitions: Cross Dissolve, Dip to Black/White, Wipe left/right/up/down, Push left/right; duration, alignment (center / start at cut / end at cut), easing | Done | `TransitionTests` (export frame by frame, preview = export within 4 levels), UI test `Ctrl_D_adds_a_transition_shown_on_timeline_and_inspector`, screenshot `docs/screenshots/transition.png` |
| Media handle check: a transition is refused when a clip lacks source frames beyond its edit point, with the exact numbers | Done | `Handles_are_checked_and_edits_keep_or_remove_transitions_honestly` |
| One-sided fades (no neighbouring clip) | Done | Same tests |
| Edits that separate clips remove their transition and report it in the status bar; undo restores it; split keeps it on the right part | Done | Same test |
| Drag transitions from a browser panel onto edit points, audio crossfades, more transition types | Planned | Transitions are added from the Inspector or Ctrl+D |
| Drag files from Explorer into the window (media imports, a .afproj opens) | Done (manual) | Wired through the same import path as the picker; no automated drag test (headless has no OS drag source) |

## Increment 5 – home screen, project tabs, design refresh

| Area | Status | Evidence / gap |
|---|---|---|
| Home screen: recent projects as cards with a rendered thumbnail, format and age; search; open, show in Explorer, remove from list; recover an unsaved project | Done | UI test `Home_lists_saved_projects_and_tabs_hold_several_projects`, screenshot `docs/screenshots/home.png`; list in %APPDATA%\AdenvoFrame\recent.json (tests use a temp folder) |
| New project dialog: name, location, format preset with live aspect preview; creates `<location>\<name>\<name>.afproj` | Done (manual) | Uses the same session/save path as other tests; the dialog itself has no automated test |
| Project tabs: several projects open at once, each with its own undo history, autosave and playback; Ctrl+Tab, Ctrl+W, middle-click close, dirty marker, save prompts per tab on exit | Done | Same UI test; reopening an already open project switches to its tab |
| Palette aligned with the earlier Adenvo design (accent #1A9CFF, rose playhead, neutral surfaces, saturated clip colours) | Done | Screenshots |
| Workspace tabs (Edit / Color / Audio / Effects) | Planned | Added only when the colour and audio tools they show exist, so no tab is empty |
| Light theme, UI scaling, Uzbek/Russian UI language | Planned | |

## Increment 6 – NLE-style ease of use

Workflow modelled on common NLE conventions (Project/Effects panels, Selection/Razor tools, collapsible effect controls). Kdenlive, Shotcut and OpenShot were reviewed as references only: they are GPL-3.0, so no code was copied.

| Area | Status | Evidence / gap |
|---|---|---|
| Drag media from the Project panel onto the timeline (drop frame + track, drop indicator) | Done (manual) | Uses the tested placement path (`PlaceAt`); headless tests cannot synthesise an OS drag |
| Effects panel: search, Video Effects by category, Video Transitions, Titles; drag onto a clip or double-click to apply to the selected clip | Done (manual) | Commands are the tested `AddEffect` / `AddTransition` |
| Tools: Selection (V), Razor (C, cuts linked clips at the clicked frame), Title (T button / Ctrl+T) | Done | UI test `Razor_tool_cuts_where_clicked_and_V_returns_to_selection` |
| Inspector sections collapse/expand and remember their state | Done | Screenshot `docs/screenshots/effects.png` |

## Increment 7 – professional workspace redesign

| Area | Status | Evidence / gap |
|---|---|---|
| Design tokens from the brief (#15171B / #1D2025 / #292D34 / #373C44 / #E6E9EE / #9CA5B2, accent #1A9CFF) applied to every standard control through theme resources; 12.5 px UI type | Done | Screenshots `docs/screenshots/layout-*.png` |
| Original vector icon set (transport, tools, track toggles, panel toolbars) with tooltips | Done | `Icons.cs`; drawn for Adenvo, no third-party icon set |
| Program monitor: timecode box, icon transport with accent play, scrub bar (click/drag seeks), resolution, safe margins, duration | Done | UI tests use the same viewer; scrub bar is manual-checked |
| Panel title strips (Program, Effect Controls, Timeline · sequence) with toolbars; timeline ≈43 % of height; all dividers draggable | Done | `Workspace_lays_out_at_common_desktop_sizes` at 1366×768, 1920×1080, 2560×1600 |
| Timeline: track headers with kind colour, eye/speaker and lock icons (hidden/muted struck through), adjustable track height (Alt+wheel or toolbar), zoom toolbar, filmstrip and waveforms | Done | Filmstrip bug fixed (keyframe-only decode returned nothing for long-GOP files; now falls back to a full low-res pass) |
| Project panel as thumbnail grid with duration and kind badges, search, item count, icon toolbar | Done | Screenshots |
| Header: Editing / Effects workspace presets and an Export button | Done | Color, Audio, Motion, Captions presets wait for their tools |
| Docking/undocking panels into floating windows, saved custom layouts, Source monitor, light theme, UZ/RU UI, UI scale | Planned | Not built; no placeholder controls were added for them |

## Increment 8 – sound-effect library

| Area | Status | Evidence / gap |
|---|---|---|
| 27 original sound effects (whoosh, impact, cinematic hit, riser, drop, UI, notification, glitch, sci-fi, cartoon, foley, ambience, horror, vehicle) synthesised in code, cached as 48 kHz stereo WAV | Done | `SfxTests` (audible, bounded, deterministic, distinct, probes as 48 kHz stereo) |
| Sounds panel: search, categories, favourites (saved per user), preview playback, waveform, duration, tags, licence; drag to timeline or double-click | Done | UI test `Sound_library_places_original_effects_on_audio_tracks`, screenshot `docs/screenshots/sounds.png`; preview audio is manual-checked |
| Openverse search, Earshot integration | Planned | Researched in `REFERENCES.md` |

## Increment 9 – masks

| Area | Status | Evidence / gap |
|---|---|---|
| Rectangle and ellipse alpha masks per clip: centre, size, rotation, feather, expansion, opacity (all keyframable), invert, Add/Subtract/Intersect, up to 16 per clip; project format v4 | Done | `MaskTests` (shapes, feather, invert, combination order, animation, save/reload, undo, export = preview) |
| Masks section in Effect Controls; mask outlines and draggable centre handle in the Program monitor (one undo step per drag, writes keyframes on animated centres) | Done | UI test `Dragging_a_mask_handle_in_the_monitor_moves_the_mask_as_one_undo_step`, screenshot `docs/screenshots/masks.png` |
| Bezier/polygon/freehand masks, size/rotation handles, masks on individual effects, mask tracking, keying | Planned | |

## Increment 10 – UX and functionality fixes (owner's 8-point list)

| Area | Status | Evidence / gap |
|---|---|---|
| Timeline scrolling: wheel = tracks vertically, Shift+wheel / horizontal wheel = time, Ctrl+wheel = zoom at pointer, Alt+wheel = track height, horizontal scrollbar synced to zoom/scroll | Done | UI test `Wheel_scrolls_tracks_shift_wheel_scrolls_time_and_ctrl_wheel_zooms` (bug fixed: the plain wheel used to be swallowed for horizontal scrolling) |
| Multi-selection: Ctrl+Click toggle, Shift+Click add, box select, Ctrl+A; move several clips as one atomic step; delete several in one undo; group (Ctrl+G) / ungroup (Ctrl+Shift+G) | Done | `MultiEditTests`, UI test `Ctrl_click_and_box_select_choose_several_clips_that_delete_together` |
| Program monitor transform box for clips and titles: drag to move (Shift = one axis), corner handles scale about the anchor, rotation handle (Shift = 15° steps), anchor marker, mask centres; Anchor X/Y in Effect Controls (pivot semantics) | Done | UI test `Monitor_handles_move_and_scale_the_selected_clip`, `Anchor_point_is_the_pivot_for_rotation_and_scale`. Crop handles not built (Crop effect exists) |
| Sound preview player: play/pause (keeps position), stop, seek, current/total time from the device clock, volume; row icon shows the playing sound | Done | UI test `Sound_preview_pause_holds_the_position_and_stop_rewinds` (skips measuring when no audio device) |
| Export dialog: format, output size (100/75/50/25 %), file, range, progress %, frames, elapsed + ETA, cancel, Show in folder; engine renders and verifies the chosen size | Done | `Export_at_half_size_verifies_the_requested_dimensions`, UI test `Export_window_renders_the_chosen_size_and_reports_progress`; bug fixed: cancelled exports could leave a `.partial` file while the encoder still held it |
| Home holds only New/Open/format templates/Recent/Recovery/Settings/Shortcuts/version; editing menus, workspace and Export buttons appear only in project tabs | Done | UI test `Home_has_no_editing_tools_and_offers_templates_and_settings`, screenshot `docs/screenshots/home.png` |
| Settings dialog (default project folder, autosave interval, preview resolution, track height, reset layout, restore defaults); panel sizes, left tab and track height are saved and restored | Done | UI test `Saved_layout_and_settings_are_restored_in_the_next_editor` |
| Docking/floating panels and named workspace layouts | Planned | Layout is saved as sizes and tab, not as a free dock arrangement |

## Increment 11 – parts adapted from the owner's earlier project (reference folder, Apache-2.0, read only)

Ideas taken from the old web editor's CommandPalette, ContextMenu and CurvesEditor components were rewritten in C#
for Avalonia; no web, launcher, cloud or npm code was carried over.

| Area | Status | Evidence / gap |
|---|---|---|
| Curves effect: RGB master + red/green/blue curves, five points each at 0/25/50/75/100 %, monotone cubic (no overshoot), channel curve then RGB curve; same code in preview and export; keyframable, saved, undoable | Done | `Curve_lut_is_identity_by_default_monotone_and_passes_through_points`, `Curves_change_tones_per_channel_and_survive_save` |
| Curve editor in Effect Controls: channel tabs, drag a point (one undo step per drag), double-click resets a point, Reset per channel | Done | UI test `Command_palette_finds_and_runs_commands_and_curves_edit_in_the_inspector`, screenshot `docs/screenshots/curves.png`. Points sit at fixed inputs (free-position points are not supported) |
| Command palette (Ctrl+Shift+P, F1 or the "Commands" button): every menu command plus every effect, transition, panel, tool and workspace; type words in any order | Done | same UI test |
| Copy / paste clips (Ctrl+C / Ctrl+V at the playhead), duplicate after the selection (Ctrl+Shift+D): engine command `clip.duplicate` keeps link partners, effects, masks and keyframes with new ids; refuses to overlap | Done | `Duplicate_copies_clips_with_partners_effects_and_new_ids`, UI test `Copy_paste_duplicate_and_the_right_click_menu_edit_clips`. Copies stay inside one project; transitions are not copied |
| Right-click menu on timeline clips (split, copy, paste, duplicate, delete, ripple delete, group, ungroup, dissolve, add effect) and on empty space (paste here, title here, select all, fit) | Done | same UI test |

## Increment 12 – shareable .adenvo package

| Area | Status | Evidence / gap |
|---|---|---|
| `.adenvo` package: one ZIP file with the project (every clip, effect, keyframe, mask, title, transition) plus every media file stored without recompression, and a manifest with each file's size and SHA-256 (File › Share as .adenvo package…, with progress and Cancel; written to a temp file and moved into place when complete) | Done | `Package_carries_the_whole_edit_and_media_to_another_machine` (originals deleted, unpacked project renders byte-identical frames) |
| Opening a package (Open, drag-and-drop, command-line / double-click): shows name, file count and size, unpacks into a new folder next to the package, verifies every checksum, writes a normal `.afproj` there and opens it for editing | Done | UI test `Shared_adenvo_package_opens_with_every_edit_after_the_originals_are_gone` |
| Hostile or damaged packages rejected (unlisted entries, `..` paths, size/checksum mismatch, not an archive, newer format); a failed unpack removes what it wrote; offline media cannot be packaged | Done | `Damaged_or_hostile_packages_are_rejected_and_leave_nothing_behind` |
| Windows file association for `.adenvo` and `.afproj` (Settings › File types; current user only) | Done, not covered by an automated test | Writes HKCU\Software\Classes; each double-click starts a new window (no single-instance hand-off yet) |
| Fonts used by titles are not packed; the receiver needs the same font installed (otherwise the default font is used) | Gap | |

The working project file stays `.afproj` (small JSON next to the media); `.adenvo` is the self-contained file for sending or archiving.

## Increment 13 – scrolling fix, cross-project clipboard, effects, animation presets, script editing

| Area | Status | Evidence / gap |
|---|---|---|
| Bug: Effect Controls could not scroll. Cause: the panel subclassed ScrollViewer without its theme template, so it never scrolled; also the wheel over a value changed the value. Fixed: template applied; plain wheel scrolls, Alt + wheel nudges a value | Done | UI test `Wheel_scrolls_effect_controls_without_changing_values` |
| Copy/paste clips between project tabs: snapshots with effects, masks, keyframes and links; media the target lacks is added in the same undo step; new engine command `clip.insert` (adds missing tracks) | Done | `Clips_and_effects_paste_into_another_project`, UI test `Clips_copied_in_one_tab_paste_into_another_with_their_media_and_scripts_run` |
| Copy / paste effects (Ctrl+Alt+C / Ctrl+Alt+V) onto several clips, any tab; engine command `effect.paste` | Done | same tests |
| 11 one-click animation presets (fade in/out, slow zoom in/out, pop in, slide in from left/right/bottom, slide out, spin in) in Effect Controls, the right-click menu and the command palette; they write ordinary keyframes with easing, replace earlier animation of the same property, one undo step | Done | `Animation_presets_are_editable_keyframes_and_render` |
| New effects: Black & White, Tint, Invert, Shadows/Highlights (global tone curve), Radial (zoom) Blur, Film Grain (deterministic per frame), Drop Shadow (picture grows to fit the shadow; not with masks) | Done | `New_color_and_stylize_effects_change_pixels_as_described`, `Drop_shadow_darkens_the_picture_behind_a_title` |
| Adenvo Script (Sequence › Script editor, Ctrl+Shift+R): place, title, effect, set, key, animate, transition, gain, move, split, cut, delete, track add; Dry run; Run = one undo step and all-or-nothing; errors name the line; "From timeline" writes the current edit as a script. It is a command language, not a programming language: no files, network or code execution | Done | `Script_builds_an_edit_as_one_undo_step`, `A_failing_line_reports_its_number_and_changes_nothing`, `Timeline_to_script_and_back_rebuilds_the_same_edit`. Not yet: loops/variables, importing files from a script, syntax highlighting |

## Increment 14 – owner's fix list: moving, splitting, drops, cuts, order, previews, colour

| Area | Status | Evidence / gap |
|---|---|---|
| Bug: in the Program monitor a clip could only be dragged by its centre cross (the transform box was not hit-testable inside). Fixed: drag anywhere inside the picture | Done | existing `Monitor_handles_move_and_scale_the_selected_clip` |
| Timeline: short clips are movable from inside (trim zones never exceed a quarter of the clip); while moving, the old place is faint so the clip follows the pointer | Done | manual check; `Copy_paste…` and move tests |
| Split: menu "Split at playhead (red line)" and "Split here"; the razor shows its cut line and snaps to the red playhead within 8 px | Done | `Razor_tool_cuts_where_clicked…` |
| Video files dragged from Explorer onto the timeline are imported and placed at the drop point (several files one after another); onto the Project panel they are imported (drop highlight, big Import button when empty) | Done | UI test `Cuts_order_drops_previews_and_auto_color_work_in_the_editor` (drop path called directly; real OS drag-and-drop not automatable headless) |
| Edit points: hovering where two clips touch shows a marker; double-click adds a cross dissolve, right-click lists every transition, transitions dropped there go to that cut | Done | same UI test (double-click not synthesisable headless; the detected edit point is used) |
| Transitions without spare footage: allowed, the missing frames hold the first/last frame (like other editors) and Effect Controls says how many frames repeat | Done | `Clips_without_spare_footage_still_take_a_dissolve_by_holding_frames` (full export verified), updated `Handles_are_checked…` |
| Layer order: Bring forward / Send backward (Ctrl+] / Ctrl+[) moves the clip to the video track above/below (a track is added when needed) | Done | same UI test |
| Effects browser shows picture cards rendered by the real effect code; hovering a card previews the effect on the selected clip in the monitor without changing the project | Done | same UI test |
| Color tab: Auto light & color (measures the clip's real frame: exposure, contrast, grey-world white balance, saturation; explains what it measured), sliders for exposure, contrast, shadows, highlights, brightness, temperature, tint, saturation, seven looks with hover preview, Reset | Done | `Auto_color_brightens_dark_frames_and_neutralises_a_colour_cast`, same UI test, screenshot `docs/screenshots/color-tab.png`. Auto is a measured starting point, not scene understanding |
| Project files are now `.adenvo` (older `.afproj` still open); shared packages also use `.adenvo` and are recognised by content | Done | `Shared_adenvo_package…`, `Save_and_reopen_keeps_the_edit` |
| Bug: Directional Blur (and the new Radial Blur) came out far too dark: the accumulation weighted premultiplied colour twice. Fixed | Done | brightness assertions in `New_color_and_stylize_effects_change_pixels_as_described` |

## Increment 15 – batch export and professional colour

| Area | Status | Evidence / gap |
|---|---|---|
| Export each selected clip as its own verified file (numbered "name - 01 media.mp4", one overwrite question, overall progress, cancel keeps finished files) | Done | UI test `Export_each_selected_clip_and_as_package_and_grade_with_wheels_and_scopes` |
| Export format "Adenvo package (.adenvo)": the editable project with all media from the Export dialog | Done | same UI test |
| Color Wheels effect (lift / gamma / gain: hue + amount + level per range, balanced so greys keep brightness) with three draggable wheels in the Color tab | Done | `Color_wheels_and_hsl_secondary_grade_the_intended_tones_and_colours`, same UI test, screenshot `docs/screenshots/color-wheels.png` |
| HSL Secondary: change one hue range (hue shift, saturation, lightness; soft edge; greys ignored) | Done | same engine test. Selection is by hue only; no eyedropper yet |
| Scopes in the Color tab: luma waveform, RGB parade, RGB histogram, vectorscope with 75 % bar targets; pure white / black share warning | Done | same UI test (scopes read the monitor's still frame; they do not update during playback) |
| LUT (.cube) import, colour-managed (scene-linear / HDR) pipeline, eyedropper, qualifier mask view | Planned | LUT needs a file reference in effects (project schema change) |

## Increment 16 – easier controls, sky and light, visual keyframes

| Area | Status | Evidence / gap |
|---|---|---|
| Timeline toolbar with icons: Split at playhead, zoom out / slider / in / fit (zoom keeps the red playhead in place), snapping magnet on/off, track height; tool palette with real icons | Done | UI test `Keyframe_graph_retimes_keys_visually_and_zoom_slider_keeps_the_playhead` |
| Sky Replace (Light): six skies (clear blue, sunset, golden hour, dusk, overcast, night), keeps cloud detail, optional relight of the ground; Color tab › Sky & light with gradient swatches and hover preview | Done | `Sky_replace_recolours_the_sky_and_keeps_the_ground`. Sky found by colour and position only; foliage/water that looks like sky needs a mask |
| Keyframe graphs in Effect Controls for every animated value: curve or speed view, drag ◆ to retime / change value (one undo per drag), right-click ◆ for easing with curve pictures, double-click to add, click to seek; easing dropdown shows the curves | Done | same UI test, screenshot `docs/screenshots/keyframes.png`. Custom Bézier handles are not built yet (five easing types) |

## Increment 17 – monitor handling, real drags, freeze frame, templates, smooth transitions

| Area | Status | Evidence / gap |
|---|---|---|
| Bug (reported twice): in the monitor only the centre cross could be grabbed. Root cause: Avalonia hit-tests drawn geometry and the transparent fill did not count. Fixed with an explicit hit test over the whole picture, the handles and the rotate zones | Done | `Monitor_handles_move_and_scale_the_selected_clip` now grabs far from the centre |
| Rotate by dragging just outside a corner (and the top handle); side handles stretch width or height only (new transform values Stretch width / Stretch height, keyframable, older projects read as 100 %) | Done | same test |
| Real-time feedback: decoded source pictures are cached, so dragging scale/position/effect values re-composites from memory instead of decoding again | Done | covered by every UI test; no timing measurement recorded yet |
| Bug: dragging media/effects/sounds from panels onto the timeline did not work. Replaced the OS drag-and-drop with an in-app drag that follows the pointer to the timeline (Explorer files still use OS drag-and-drop) | Done | UI test `Bin_drag_freeze_frame_clip_keyframes_title_templates_and_remove_media` (real pointer drag) |
| Freeze frame (Shift+F, clip menu, Sequence menu): the frame under the playhead becomes a 3 s still (PNG in "Freeze frames" next to the project) inserted with ripple, keeping the clip's effects and transform; one undo | Done | same UI test |
| Keyframes drawn on timeline clips as ◆; drag one to retime every property keyed there; easing "None (hold)" named clearly | Done | same UI test |
| Seven title templates (lower third, big title, caption bar, quote, chapter, call to action, corner tag) with previews; double-click or drag onto the timeline | Done | same UI test, screenshot `docs/screenshots/templates.png` |
| Five new transitions: Slide In from right/left, Zoom Dissolve, Blur Dissolve, Spin (planner + compositor zoom/rotate/blur, same in export) | Done | `Motion_transitions_render_between_the_two_shots_and_export_like_preview` |
| 15 more original synthesized sound effects (42 in total) | Done | `SfxTests` (all sounds distinct, normalised) |
| Removing used media from the Project panel asks and removes its clips too, in one undo step; Effects panel says which clip a double-click applies to | Done | same UI test |
| Clip speed / time remapping, corner pin (perspective "3D" by dragging corners) | Planned | next |

## Increment 18 – clip speed, corner pin, monitor snapping, tracks, previews and icons

| Area | Status | Evidence / gap |
|---|---|---|
| Clip speed 10–1000 % (`clip.set_speed`): same source range, keyframes rescaled, ripple; picture via setpts, audio via atempo (pitch kept); split, trim, transitions (handles at speed), export | Done | `SpeedTests` (frame mapping, export frame count, ripple, split continuity, save/reopen) |
| Speed UI: value + 25–400 % presets in Effect Controls, Speed submenu on clips, "200%" badge on clips, Rate Stretch tool (R) drags a clip's end to set speed | Done | UI test `Rate_stretch_corner_pin_snapping_and_track_solo_work_in_the_editor` |
| Corner Pin effect (perspective warp of the four corners) and Ctrl + drag of corners in the monitor; pinned outline drawn in orange | Done | same UI test |
| Monitor snapping: a moved clip snaps its centre to the frame centre and (unrotated) its edges to the frame edges, with magenta guides; Alt disables | Done | same UI test |
| Tools moved into the timeline toolbar above the ruler; track header menu (rename, add, delete empty, solo, hide/mute, lock, select all); audio Solo button; `track.remove`, track names and solo in the engine and audio mix | Done | same UI test |
| Effect cards render on the selected clip's own frame (built-in scene otherwise, redrawn as a sunset lake scene); toolbar icons redrawn as line icons on one 24×24 grid | Done | screenshot `docs/screenshots/speed-pin.png` when captured |
| Low-memory note | Fixed in tests | With ~0.3 GB free RAM full-HD exports in UI tests failed to allocate frames; the per-clip UI export test now exports at 25 % and the per-clip range export is also covered by an engine test. All 91 engine + 32 UI tests pass. |

## Increment 19 – speed ramps, monitor 3D mode, auto-key, titles/frames/pen, track mixer, project delete

| Area | Status | Evidence / gap |
|---|---|---|
| Speed shown as "1.5×" (presets 0.25–4×); speed ramp (`time.speed` keyframes multiply the clip speed, linear between points), drawn as a dot curve; preview, export and audio (ramp split into pieces, each time-stretched) follow it | Done | `SpeedTests.Speed_ramp_slows_gradually_matches_preview_export_and_survives_reopen` |
| Monitor side handles stretch one side (the opposite edge stays put); Ctrl + side stretches both sides; scale and stretch snap to 100 % (Alt disables); double-click the picture toggles 3D mode where corners pin in perspective without Ctrl. A quick second press after a drag is not taken as a double-click | Done | UI tests `Monitor_handles_move_and_scale_the_selected_clip`, `Ctrl_side_drag_stretches_both_sides_snaps_to_100_and_double_click_enters_3d_pin_mode` |
| Auto-key (Shift+A or the timeline's Auto-key button): any change in the monitor, Effect Controls or Color becomes a keyframe at the playhead | Done | UI test `Auto_key_turns_monitor_moves_into_keyframes_at_the_playhead` |
| Separate Transitions and Titles tabs; Titles holds templates, 8 decorative frames and the pen tool | Done | UI test `Pen_draws_a_shape_where_clicked_and_titles_tab_adds_frames`; screenshot `docs/screens19/titles-frames-pen.png` |
| Vector shapes (`TitleContent.ShapePath`, SVG path data in sequence pixels, validated): fill (even-odd), line, shadow; transform, effects and keyframes like any clip; pen tool (P) with straight segments, closed by clicking the first point or open with Enter | Done | `TitleTests.Vector_shape_renders_where_drawn_validates_and_survives_reopen`, `Every_decorative_frame_is_valid_and_draws_inside_the_frame` |
| Pen curves (Bézier handles), editing an existing shape's points | Planned | shapes are redrawn, not point-edited, for now |
| Track headers: Solo on video tracks too (only solo tracks of a kind are seen/heard), audio track volume −60..+12 dB (drag the level bar, double-click resets, presets in the track menu), applied on top of clip gain in the shared mix | Done | `TitleTests.Video_solo_shows_only_solo_tracks_and_track_volume_reaches_the_mix` |
| Home: delete a project (trash button on hover or right-click): the project file, .bak, autosave and preview go to the Recycle Bin after confirmation; media files are never touched; an open project must be closed first | Done | UI test `Deleting_a_project_removes_its_own_files_but_never_media` (tests delete directly instead of filling the Recycle Bin) |
| "Auto light & color" button removed; effect cards back on the built-in scene (hover still previews on the clip); new logo; timeline tools on the left; slimmer zoom slider | Done | screenshots in `docs/screens19/` |
| Desktop and Start-menu shortcuts to `dist/AdenvoFrame-win-x64/AdenvoFrame.exe` | Done (this PC) | created with WScript.Shell; an installer that does this is still Planned |
| Test run | 95 engine + 36 UI tests pass (full runs) | On this 8 GB laptop with ~0.7 GB commit headroom one earlier UI run hit `NativeMemory.Alloc` / Skia allocation failures in the export test; it passed after stopping the .NET build server. The compositor now rejects a layer buffer smaller than its size instead of letting Skia read past it. |

## Increment 20 – baseline protection and Program Monitor zoom, pan, transparency, Fit/Fill (2026-11-05)

Evidence levels used from here on: **Run this session** (tests executed on 2026-11-05 with TRX logs kept outside the
repo), **Historical** (claimed in an earlier session, no retained result file), **Source confirmed** (code read, not executed).

| Area | Status | Evidence / gap |
|---|---|---|
| Baseline | Done | Git repository initialised (media, builds, caches, screenshots, project files ignored); baseline commit before any change. Baseline run this session: 95 engine + 36 UI tests passed. The 2026-11-04 figures (95 + 36) were Historical until this run reproduced them. |
| Decode colour matrix (suspected BT.601 on untagged HD) | Not a defect | Investigated with fixtures before changing anything: tagged and untagged BT.709 720p H.264 decode to the same, correct values; forcing BT.601 gives a clearly different result. Regression test `MonitorTests.Hd_video_decodes_with_bt709_coefficients_tagged_or_not`. SD/untagged-SD behaviour not tested. |
| Monitor zoom: Fit, 25–400 % (100 % = one sequence pixel per *physical* pixel, uses the display scaling), Ctrl+0 / Ctrl+1, Ctrl+wheel zooms at the pointer, wheel / Shift+wheel / middle-drag / drag on empty space pans; part of the frame always stays visible | Done | UI test `Monitor_zoom_pan_fit_fill_and_transparency_keep_handles_correct` (drag at 100 % moves exactly the drag distance; zoom keeps the pixel under the pointer within 1 px; middle-drag pans without moving the clip). Display scaling ≠ 1 is Source confirmed only (headless tests run at scale 1). Zoomed previews render up to the sequence width, capped at 1920 px to bound memory. |
| Transparency grid (checkerboard) | Done | Viewer only: the frame is composited on transparent and shown over a checkerboard; export and playback still render on black. `MonitorTests.Transparency_view_marks_empty_areas_and_flattens_to_the_exported_picture`: empty areas alpha 0, picture alpha 255, transparent render over black equals the export render within 1 level. Scopes read the picture over black. During playback the monitor shows the opaque (black) render. |
| Fit clip / Fill clip (monitor header buttons, clip right-click menu) | Done | `TransformFit`: rotation and anchor kept, stretch reset to 100 %, uniform scale so the rotated bounding box fits inside / covers the frame, picture centre on the frame centre for any anchor. One undo step; animated properties get a key at the playhead. Tests: `MonitorTests.Fit_and_fill_*` (6 cases incl. 90° and off-centre anchor), `Fill_removes_the_letterbox…` (rendered, no dark pixels left), UI test (56.25 % / 177.78 % for a 90°-rotated 16:9 clip, undo). |
| Existing handles and snapping under zoom | Preserved | Regression found and fixed during this increment: clipping the monitor area hid handles just outside the frame in Fit view (`Monitor_handles_move_and_scale_the_selected_clip` failed). The stage now clips only when zoomed. All 37 UI tests pass afterwards. Snapping threshold stays 8 screen pixels (divided by the view scale); Alt still disables it. |
| Next slices (not done) | Planned | Crop handles, draggable anchor, grid overlay, multi-selection align/distribute, zoom-aware rendering of only the visible region. |

## Increment 21 – Color workflow foundation (2026-11-05)

| Area | Status | Evidence / gap |
|---|---|---|
| Current colour semantics recorded | Done | `docs/COLOR_PIPELINE.md` (8-bit, display-referred, effects in stack order before the transform, clamping after each effect, alpha handling, scope signal). No processing code changed, so old grades render as before; the documented formulas are pinned by `ColorTests.Color_correction_matrix_keeps_its_documented_display_referred_semantics`. |
| Color tab reorganised into collapsible sections: Scopes, Basic Correction (Tone / White balance / Colour), Curves (new in this tab), Color Wheels, HSL Secondary (Select / Correct), Creative Looks, Vignette (new in this tab) | Done | Sky Replace removed from the Color tab (still in Effects › Light and Effect Controls). Auto Color stays removed. Locked tracks disable the controls and say so. |
| Section Bypass and Reset; per-control reset; keyframe buttons | Done | Reset = non-animated values to defaults, animated values keep their keyframes (count reported), effects stay in the stack. Bypass = effect enable switch. The ◇ keyframe buttons in the Color tab previously did nothing; they now add/remove keys and step between keys. |
| Edits in place | Done | Fixed: Looks used to delete and re-add Color Correction / Curves at the end of the stack (losing their keyframes and order) and "Reset color" deleted the effects including Sky Replace. Looks now set values in place (animated values kept); a missing effect is appended only when needed, in the same undo step as the edit. With several instances of one type a selector names the edited one (stack position). |
| Scopes validated | Done | `ScopeMath` (shared by the scopes) tested on synthetic frames: luma/chroma coefficients, row mapping, histogram and clipping counts. Signal labelled: monitor frame, 8-bit full-range R′G′B′, BT.709; not export Y′CbCr, not linear, not HDR. |
| Save/reopen, undo, preview vs export | Done | `ColorTests.A_full_grade_renders_identically_after_save_and_reopen_and_matches_export`: six colour effects; reopened render byte-identical; undo restores the ungraded pixel; exported and decoded centre pixel within ±6 code values of the preview (8-bit 4:2:0 limited-range round trip). UI test `Color_panel_sections_edit_in_place_reset_bypass_and_looks_keep_keyframes_and_order`. Screenshots at 1366×768 and 1920×1080 checked. |
| Monitor tooltip | Done | The zoom control states that 100 % is display geometry, while the preview is rendered at most 1920 px wide. |
| Not in this increment | Planned | Higher-precision / linear working space with versioned processing, LUTs, free-position and hue curves, HSL qualification by saturation/luminance with matte view, shot matching, colour management/HDR. Monitor backlog: checkerboard during playback, runtime check at non-100 % Windows scaling, full-resolution inspection above 1920 px. |
| Test run (this session) | Done | 107 engine + 38 UI tests pass. One UI run failed in `Home_lists_saved_projects…` because the screenshot-only path captured before the headless renderer had a frame (null); fixed by waiting for a frame, then the full suite passed. |

## Increment 22 – crop and anchor in the Program Monitor (2026-11-05)

| Area | Status | Evidence / gap |
|---|---|---|
| Anchor point: Ctrl + drag the circled cross in the monitor; snaps to the picture centre, corners and edge midpoints (8 screen px, Alt disables); the position compensates so the picture does not move; one undo step | Done | `TransformFit.AnchorCompensation` (pos′ = pos + (I − R·S)(a − a′)). `MonitorTests.Moving_the_anchor_with_compensation_keeps_every_picture_corner_in_place` (4 cases incl. stretch and rotation) and `Compensated_anchor_move_renders_the_same_picture` (max pixel difference ≤ 2). UI test `Anchor_drag_keeps_the_picture_and_crop_mode_edits_the_crop_effect`. A plain drag at the centre still moves the clip: the first version grabbed the anchor without Ctrl and broke `Monitor_zoom_pan…` (centre drag stopped moving the clip); fixed by requiring Ctrl. |
| Crop mode (monitor header "Crop"): green side and corner handles edit the clip's first Crop effect (added on the first drag, same undo step); edges stop 1 % before the opposite edge; animated crop values get a key at the playhead | Done | Same UI test (left 25 %, corner right 10 % / bottom 20 %, undo removes the effect). Not offered when Corner Pin or Drop Shadow runs before Crop (the handle mapping would be wrong); the button explains why. Screenshot `docs/screens19/monitor-crop.png`. |
| Not in this increment | Planned | Crop handles that account for geometry effects before Crop; anchor editing during 3D (pin) mode; multi-selection align/distribute; grid overlay. |
| Test run (this session) | Done | 112 engine + 39 UI tests pass. |

## Increment 23 – path (polygon / Bézier) masks (2026-11-05)

| Area | Status | Evidence / gap |
|---|---|---|
| Path mask model and commands: `MaskShape.Path` with 3–256 vertices (% of the clip picture) and Bézier tangent handles; `mask.add` with points, `mask.set_points`; validated (count, finite, ranges); old projects load unchanged (the field is optional) | Done | `PathMaskTests.Path_masks_validate_and_survive_save_reopen_and_undo` |
| Rendering: closed straight/cubic outline, feather, expansion (outline stroke grows or cuts), opacity, invert, Add/Subtract/Intersect like other masks; same code in preview and export | Done | `PathMaskTests.Triangle_path_cuts_the_picture_to_its_inside` (inside/outside alpha, area 21 % ± 1 %), `Bezier_handles_bulge_the_edge_and_expansion_feather_invert_behave` |
| Mask pen in the monitor (Effect Controls › Masks › "+ Path (pen)"): click = corner, click-drag = smooth point, click the first point or Enter closes, Esc cancels; editing: drag a vertex, a handle (symmetric; Alt = one side) or the centre dot (moves the whole outline); each gesture one undo step | Done | UI test `Mask_pen_draws_a_curved_path_mask_and_its_vertices_and_centre_drag_in_the_monitor`; screenshot `docs/screens19/path-mask.png`. Effect Controls shows only feather, expansion and opacity for path masks. |
| Not in this increment | Planned | Animated outlines (per-vertex keyframes / tracked paths — comes with tracking), adding/removing vertices on an existing path, freehand brush masks, per-effect masks, track mattes, chroma/luma keying. |
| Test run (this session) | Done | 115 engine + 40 UI tests pass. Found and fixed during the increment: the validator rejected every valid path point (null-coalescing mistake), caught by the new tests before commit. |

## Verification on a second PC (2027-01-01)

Run on Windows 11 with .NET SDK 10.0.405 and FFmpeg 9.1 (gyan.dev full build), both installed by `setup.ps1`.

| Check | Result |
|---|---|
| Engine and media tests | 115 of 115 passed, after the change below |
| Headless UI tests | 40 of 40 passed |
| `setup.ps1 -Publish` | Release folder created; the editor opened its window and closed normally |
| FFmpeg 9.1 | Its AAC encoder hung while creating the mono 192 kbit/s test fixture, so the fixture now uses 128 kbit/s. The export settings (stereo, 192 and 320 kbit/s) did not hang in 162 synthetic checks. See `BUILDING.md`. |
| Not checked | Manual editing and audible playback in the release build, and `setup.ps1` prompts answered by hand |

## Later increments (all Planned)

Subtitles (SRT/VTT), audio mixer/meters/EQ/loudness, voice generation (TTS,
local open model – licence review pending), proxies and GPU acceleration, AI understanding and the MCP server,
settings dialog, installer and bundled FFmpeg (blocked on the licensing decision in `DEPENDENCIES.md`),
macOS / Linux builds (Avalonia and SkiaSharp support them; nothing has been built or tested there yet).

## Measured

| Measurement | Result | Notes |
|---|---|---|
| Real-time playback, 10 s 1080p30 H.264 clip, no effects | 640×360: 1 of 300 frames dropped; 960×540 and 1280×720: 0 dropped | WinMM audio clock; Skia compositor; laptop above |
| Start, empty project | Window open when checked after 6 s; 179 MB working set | Release self-contained build; exact start time not measured |
| Test suites | 2026-11-05 (run this session, TRX kept): 104 engine/media + 37 UI tests pass after increment 20; 95 + 36 at the baseline | Earlier figures in this file are historical. Build with `-m:1 -p:UseSharedCompilation=false` and stop the build server before UI runs on this 7.7 GB laptop. |

Playback with heavy effects (large blur radii at 1080p) has not been benchmarked yet.

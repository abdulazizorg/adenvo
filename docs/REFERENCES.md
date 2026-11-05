# External projects reviewed for Adenvo Frame

Checked 2026-10-28 with web searches. Licences must be re-confirmed against each project's LICENSE file
before any code or asset is copied. "Use" says what Frame takes from each one.

| Name the owner gave | What it actually is | Licence | Use in Frame |
|---|---|---|---|
| **Earshot** | `github.com/Leonxlnx/earshot` — CPU-only toolkit that lets coding agents analyse and make sound: CLAP + AudioSet tagger, LUFS/true-peak/spectrum measurements, a bank of ~201 code-rendered SFX, `sfx`/`kit`/`forge` commands, CLI + Python API + MCP server | MIT (per README and listings) | Strong fit. Planned: optional external tool (user installs it; Frame calls its CLI/MCP for analysis and SFX rendering), with attribution. Its code is not copied yet. Frame's own SFX generator is written independently. |
| **Openverse** | Search engine/API for openly licensed images and audio (`api.openverse.org`); results carry licence, licence URL and attribution fields; most endpoints work without a key | Each result has its own CC licence (CC0, BY, BY-SA…) | Planned: optional "Openverse audio" search in the SFX library, network only after the user enables it, licence + attribution saved with every imported file, non-commercial/no-derivative licences filtered out by default. |
| **RealSFX** | No authoritative source found. The name could not be matched to a project or licence. | Unknown | Not used. Unknown licence = no adoption (project rule). |
| **HyperFrames** | `github.com/heygen-com/hyperframes` — HeyGen's "video as code" framework: HTML/CSS compositions rendered to MP4, built for AI agents | Apache-2.0 (per repo listing; re-check LICENSE) | Idea source for Frame's planned script API (typed, deterministic compositions). It is a Node/browser stack, so it is not embedded in the desktop app. |
| **Remotion** | React-based programmatic video framework | Source-available "Remotion License": free for individuals and companies of ≤3 people; larger companies need a company licence; "Remotion for Automators" tier explicitly covers video editors / prompt-to-video | Not incorporated. A competing editor built by a larger team would need a paid licence, and the project rules forbid restrictive licences. Studied only as a concept. |
| **OneTake AI** | Commercial SaaS for course creators: auto-cuts pauses, adds subtitles | Proprietary | Workflow idea only → Frame's planned "remove silences" (real audio-level analysis) and transcription features. |
| **Collage B-roll** | No matching product or repository found. OpusClip sells a "video collage maker" | — / proprietary | Workflow idea only (B-roll matched to speech). |
| **Lemo / OpusClip ("opuscar")** | OpusClip: commercial AI clipping — long video → short clips with detected key moments. "Lemo" not found. | Proprietary | Workflow idea only → planned highlight detection from Frame's own analysis pipeline (shot detection, audio energy, transcript). |
| Owner's earlier web project (reference folder "BUNI ISHLATMA…\adenvo") | The owner's previous browser-based editor | Apache-2.0 (its LICENSE file) | Read only. Command palette, timeline context menu and curves editor were re-designed from its components in C#; nothing was copied verbatim. Launcher, web, cloud and npm parts ignored. |
| Kdenlive, Shotcut, OpenShot | Open-source NLEs | GPL-3.0 | Workflow reference only. GPL code is not copied unless Frame itself is released under the GPL (undecided). |

Sources: [Earshot README](https://raw.githubusercontent.com/Leonxlnx/earshot/main/README.md),
[Earshot overview](https://www.everydev.ai/tools/earshot),
[HyperFrames repo](https://github.com/heygen-com/hyperframes),
[HyperFrames licence article](https://autoae.online/blog/is-hyperframes-free),
[Remotion licence](https://github.com/remotion-dev/remotion/blob/main/LICENSE.md),
[Remotion licence FAQ](https://www.remotion.dev/docs/license/faq),
[Openverse API summary](https://jentic.com/apis/openverse.org/openverse),
[OpusClip](https://www.opus.pro/tools/ai-video-editing-tool),
[OneTake comparison page](https://www.submagic.co/de/vs/opus-pro-vs-onetake-ai),
[open-source editors](https://www.opensourcealternatives.to/blog/best-open-source-video-editors).

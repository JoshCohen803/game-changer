# Changelog

What's different in each version of GameChanger, newest first.
Downloads are on the [Releases](../../releases) page.

## 0.1.1 (2026-11-28)

**New**
- FFmpeg 9.0.2 now comes with GameChanger (in the `tools` folder). There's nothing extra to install: unzip and double-click `GameChanger.exe`.

**Changed**
- If an audio device in `config.json` can't be found, that one track is skipped with a warning instead of the whole recording failing to start.
- When `GameChanger.exe` is double-clicked and hits an error, the window stays open so you can read it.
- Updates now also update the files in the `tools` folder, so later versions can ship a newer FFmpeg.

## 0.1.0 (2026-11-28)

First test build (Phase 1 function check).

**New**
- Records automatically while a configured game runs (FiveM by default) and stops when it closes.
- Screen capture with Desktop Duplication and NVENC on the GPU, saved as 30-second segments.
- One audio track per device, including Wave Link's virtual outputs and your mic.
- Hotkeys save the last 30 s, 2 min or 5 min as an MP4, or drop a marker. Clips have a mixed track first and the separate tracks after it.
- Session footage is deleted after 7 days (setting); clips are kept.
- `GameChanger check` tests FFmpeg, the encoder, screen capture, audio devices and hotkeys.
- Updates from GitHub: check, install the latest or a specific version, and revert.

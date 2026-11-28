# GameChanger

A Windows game recorder in the style of Medal. It records your whole game session to disk while the game runs, saves clips from a hotkey or Stream Deck, gives each audio source (game, Discord, mic) its own track, and updates itself from GitHub Releases.

**v0.1.0 is the Phase 1 function check:** a console app that proves capture, multi-track audio, clipping and updates work on real hardware. The library UI, editor and Google Drive upload come in later phases.

## What works in v0.1.0

- Auto-records when a configured game starts (FiveM by default) and stops when it closes
- Captures the monitor with Desktop Duplication (FFmpeg `ddagrab`) and encodes on the GPU (NVENC). Nothing is injected into the game.
- Writes the session as 30-second MKV segments (crash-safe)
- One audio track per device. Works with Wave Link's virtual outputs (Game, Voice Chat, Music, etc.) and your mic.
- Global hotkeys: save the last 30 s / 2 min / 5 min, or drop a marker. Clips are made by joining segments with no video re-encode.
- Clips are MP4s with a mixed stereo track first (so Drive and Discord play sound) and each separate track after it
- Retention: deletes session footage after N days. Clips are kept, and a `keep` file protects a session.
- Updates: check, install the latest or a specific version, and revert

## Setup

1. **Get the app.** Download `GameChanger-win-x64.zip` from [Releases](../../releases) (or a test build from [Actions](../../actions)). Unzip it anywhere, e.g. `C:\Tools\GameChanger`. It's self-contained, so no .NET install is needed.
2. **Get FFmpeg** (6.1 or newer, a "full" build). Either run `winget install Gyan.FFmpeg` (puts it on PATH), or put `ffmpeg.exe` in the `tools` folder next to `GameChanger.exe`.
3. Open a terminal in that folder and run:

   ```
   GameChanger devices
   ```

   This lists your audio devices. Run `GameChanger check` once to create `config.json`, then edit `audioTracks` so each `device` matches a name from the list (part of the name is enough).
4. Run the checks:

   ```
   GameChanger check
   ```

   This tests FFmpeg, NVENC, a 3-second screen capture, every audio device and every hotkey.

## Function check (Phase 1 test list)

| # | Test | How | Pass when |
|---|------|-----|-----------|
| 1 | Checks | `GameChanger check` | All lines are green |
| 2 | Manual recording | `GameChanger record`, play a YouTube video plus talk for 1 min, press Enter | Session folder has `seg_*.mkv` files; they play in VLC with every audio track |
| 3 | Clip | During `record`, press Ctrl+Alt+F9 | `clips\..._30s.mp4` appears in ~2 s; plays with sound in the Windows player |
| 4 | Separate tracks | Open the clip in VLC → Audio → Audio Track | Mix, Game, Discord, Mic are each selectable |
| 5 | Auto start/stop | `GameChanger`, then launch FiveM, play, quit | Recording starts on launch and stops ~5 s after closing |
| 6 | 5-minute clip | In FiveM after 6+ min, press Ctrl+Alt+F11 | ~5-minute clip saves without stutter in game |
| 7 | Performance | Play 30+ min while recording | No noticeable FPS drop |
| 8 | A/V sync | Clap on mic near the end of a 1-hour session | Clap sound lines up with the video |
| 9 | Update | `GameChanger update check` | Reports the latest version |

If something fails, check `ffmpeg.log` in the session folder and `gamechanger.log` in the recordings folder.

## Commands

```
GameChanger                      watch for games, record automatically
GameChanger record [name]        record now; Enter or Ctrl+C stops
GameChanger check                test FFmpeg, encoder, capture, audio, hotkeys
GameChanger devices              list audio devices
GameChanger update check         is there a newer version?
GameChanger update install [v]   install the latest or a specific version (e.g. 0.1.2)
GameChanger update list          GitHub releases + saved local versions
GameChanger update revert [v]    go back to the previous (or a specific) saved version
GameChanger version
```

Add `--config <path>` to use another config file, and `--force` to update while another GameChanger window is open.

## Updates and reverting

- Releases come from this repo's GitHub Releases. Each has a `GameChanger-win-x64.zip` asset (and a `.sha256`), which GitHub Actions builds and publishes.
- `update install` saves the running exe as `versions\GameChanger-<old version>.exe`, then puts the new one in place. `config.json` and recordings are never touched.
- `update revert` swaps the most recently saved version back in. The version you're leaving is saved too, so a revert can be undone. The last 3 versions are kept (`updates.keepVersions`).
- The repo is public, so no token is needed. If it's ever made private, set `updates.gitHubToken` (a fine-grained token with read access to Contents) or the `GAMECHANGER_GITHUB_TOKEN` environment variable.

### Publishing a release

Releases are published by GitHub Actions (`.github/workflows/build.yml`): when `main` holds a `<Version>` (in `src/GameChanger/GameChanger.csproj`) that has no release yet, it builds and publishes release `vX.Y.Z` with the notes from `build/notes/X.Y.Z.md`. Every release also gets an entry at the top of `CHANGELOG.md`.

To release: bump `<Version>`, add `build/notes/X.Y.Z.md` and a CHANGELOG entry, push to `main`. A version with a dash (`0.2.0-beta1`) becomes a pre-release, which users only get with `includePrereleases: true`. Pushes that don't change the version just build (download from Actions).

## Files

```
%USERPROFILE%\Videos\GameChanger\
  sessions\2026-11-28_19-30-00_FiveM\
    seg_00000.mkv ...      30 s segments, video + one AAC track per device
    segments.csv           segment start/end times
    markers.csv            hotkey presses (seconds into the session)
    session.json           game, start/end, tracks
    ffmpeg.log
  clips\2026-11-28_19-41-12_FiveM_300s.mp4
  gamechanger.log
```

## Known limits in v0.1.0

- Captures a whole monitor, not a single window. Run games in borderless windowed for the most reliable capture.
- Records at the monitor's native resolution. Use `video.extraFilter` to downscale (FFmpeg 8+ for `scale_d3d11`).
- Audio tracks start when FFmpeg opens them, a fraction of a second apart. Test 8 measures whether a per-track offset setting is needed.
- No webcam, UI, editor or Google Drive yet (Phases 2–5).

## Building from source

```
dotnet build src/GameChanger
dotnet publish src/GameChanger -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

Requires the .NET 8 SDK.

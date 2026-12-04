# GameChanger

A Windows game recorder in the style of Medal. It records your whole game session to disk while the game runs, saves clips from a hotkey or Stream Deck, gives each audio source (game, Discord, mic) its own track, and updates itself from GitHub Releases.

**Status (v0.8):** recording, clipping, an editor with a timeline, a tray icon and window, and scenes with HTML/image overlays added on export. Google Drive upload comes in a later phase.

## What it does

- Records automatically while a game or app you pick is running, and stops when it closes
- Captures the monitor with Desktop Duplication (FFmpeg `ddagrab`) and encodes on the GPU (NVENC); nothing is injected into the game
- Saves the session as 30-second MKV segments (crash-safe)
- One audio track per device: works with Wave Link's virtual outputs (Game, Voice Chat, Music, ...) and your mic
- Hotkeys (and Stream Deck hotkey buttons) save the last 30 s / 2 min / 5 min or drop a marker; clips are made without re-encoding video
- Clips are MP4s with a mixed stereo track first (so Drive/Discord play sound) and each separate track after it
- Editor: play and scrub whole sessions or clips on a timeline with thumbnails, markers, scene bands and an audio lane per source (mute/solo); drag to select and save it as a clip
- Scenes of HTML pages and images: drag/resize on a live preview (pop-out too), switch with hotkeys while playing
- Export with overlays: HTML pages are rendered with their clock replayed at the recording's real time (body-cam timers stay accurate)
- Live page and mini mode: live preview of what's recording, audio meters per source, quick record/clip/marker/scene controls; mini mode stays on top and snaps to screen edges
- Storage overview in Settings, and automatic cleanup of the oldest sessions when the drive gets low
- Stream Deck plugin (`GameChanger.streamDeckPlugin` on each release): pit timer with a Wave Link soundboard alarm, Save Clip, Marker, Record / Stop, Scene
- Tray icon with Record now / Save clip, and a "clip saved" notification
- Window with Clips, Sessions, Games & apps, Audio, Hotkeys and Settings tabs
- Deletes session footage after N days (clips are kept; mark a session Keep to protect it)
- Updates itself from GitHub Releases, with "go back to previous version"
- FFmpeg bundled; nothing else to install

## Install

1. Download `GameChanger-win-x64.zip` from [Releases](../../releases).
2. Unzip it to a folder you'll keep, e.g. `C:\Tools\GameChanger`.
3. Double-click `GameChanger.exe`.
4. On the **Games & apps** tab, start your game and click **Add a running app...** (or **Browse for .exe...**). Click **Save**.
5. On the **Audio** tab, check each track's device (defaults are Wave Link Game, Voice Chat and the Wave XLR mic). Click **Save**.

FFmpeg is included in `tools\`. Windows SmartScreen may warn the first time because the exe isn't code-signed: click **More info -> Run anyway**. Turn on **Start GameChanger with Windows** in Settings to have it always ready in the tray.

## Function check (Phase 1 test list)

| # | Test | How | Pass when |
|---|------|-----|-----------|
| 1 | Checks | `GameChanger check` | All lines are green |
| 2 | Manual recording | Click **Record now**, play a YouTube video and talk for 1 min, click **Stop** | Session folder has `seg_*.mkv` files; they play in VLC with every audio track |
| 3 | Clip | While recording, press Ctrl+Alt+F9 | `clips\..._30s.mp4` appears in ~2 s; plays with sound in the Windows player |
| 4 | Separate tracks | Open the clip in VLC → Audio → Audio Track | Mix, Game, Discord, Mic are each selectable |
| 5 | Auto start/stop | Add your game on Games & apps, launch it, play, quit | Recording starts on launch and stops ~5 s after closing |
| 6 | 5-minute clip | In FiveM after 6+ min, press Ctrl+Alt+F11 | ~5-minute clip saves without stutter in game |
| 7 | Performance | Play 30+ min while recording | No noticeable FPS drop |
| 8 | A/V sync | Clap on mic near the end of a 1-hour session | Clap sound lines up with the video |
| 9 | Update | `GameChanger update check` | Reports the latest version |

If something fails, check `ffmpeg.log` in the session folder and `gamechanger.log` in the recordings folder.

## Commands

```
GameChanger                      open the app (tray + window)
GameChanger run                  console mode: watch for games, record automatically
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

## Known limits

- Captures a whole monitor, not a single window. Run games in borderless windowed for the most reliable capture.
- Records at the monitor's native resolution. Use `video.extraFilter` to downscale (FFmpeg 8+ for `scale_d3d11`).
- Audio tracks start when FFmpeg opens them, a fraction of a second apart. Test 8 measures whether a per-track offset setting is needed.
- No webcam or Google Drive yet.

## Building from source

```
dotnet build src/GameChanger
dotnet publish src/GameChanger -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

Requires the .NET 10 SDK. Pull requests also render every page to PNGs (`GameChanger --screenshot <folder>`) and push them to the `screenshots` branch for design review.

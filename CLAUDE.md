# GameChanger: notes for Claude

Windows game recorder/clipper (C# .NET 10, WPF with the Fluent dark theme, FFmpeg + NVENC, NAudio).
Single project in `src/GameChanger`: `Core/Engine.cs` runs recording; `Ui/` is the tray app and window.

## Releasing (every release needs a changelog)

Releases are published by GitHub Actions, not by hand: a push to `main` publishes `vX.Y.Z` when
`<Version>` in `src/GameChanger/GameChanger.csproj` has no release yet. This session can't push
tags or create releases directly; that's expected.

Every release must include, in the same push:
1. `<Version>` bumped in `src/GameChanger/GameChanger.csproj`.
2. A new entry at the top of `CHANGELOG.md`: `## X.Y.Z (YYYY-MM-DD)` with **New** / **Changed** / **Fixed**
   sections as needed, written for the user (what changed and how it affects them, not commit messages).
3. `build/notes/X.Y.Z.md`: the release-page notes (same content, no version heading).

The workflow fails the release if 2 or 3 is missing. Use semver; a version with a dash (`0.2.0-beta1`)
becomes a pre-release. Pushes that don't change the version only build (artifact on the Actions run).

## Stream Deck plugin

`streamdeck/` (Node, `@elgato/streamdeck`, bundled with esbuild). It talks to the app over the named pipe
`\\.\pipe\GameChanger.Control` (`Core/ControlServer.cs`: `status`, `clip [s]`, `marker [label]`, `record start|stop|toggle`,
`scene <name>|next`, `ptt on|off|toggle`, `devices`, `play {json}`, `browse`). CI sets the manifest version from `<Version>`, runs `npm run pack` (validates too) and attaches
`GameChanger.streamDeckPlugin` to the release. npm works in the sandbox, so `cd streamdeck && npm ci && npm run pack` here too.
`@elgato/streamdeck` v3 needs `Software.MinimumVersion` 7.1+ in the manifest or the plugin crashes at startup (validate doesn't catch it). `Nodejs.Version` must be 24 or 26 (the CLI's schema rejects 20).

## Bundled FFmpeg

The release zip ships `tools\ffmpeg.exe`. The workflow downloads a pinned Gyan essentials build
(`FFMPEG_TAG` in `.github/workflows/build.yml`), verifies GitHub's SHA-256 digest, and fails if it lacks
`ddagrab` or `hevc_nvenc`. To move to a newer FFmpeg, change `FFMPEG_TAG` and note it in the changelog.

## Checking UI changes

Make UI changes on a branch and open a PR. The PR build runs `GameChanger.exe --screenshot shots` (sample data,
every page) and force-pushes the PNGs to the `screenshots` branch. Fetch with
`git clone --depth 1 -b screenshots https://github.com/JoshCohen803/game-changer` and look at them before merging.
CI artifacts can't be downloaded from the sandbox; the branch is the way to see them.
The same step runs `--selftest-export` (test clip + body-cam style HTML clock + image + scene switch) and puts
frames from the exported video in `export/` on that branch, with `selftest.txt`. Check the clock in the frames
matches the clip time when touching `Overlay/`. It also runs `--selftest-editor` (a generated multi-segment
session: open, still frames, playback timing, thumbnails, save range, trim) into `editor/`; check it when
touching `Editor/` or `ClipSaver`.

## Building here

NuGet is blocked in the Claude sandbox, so `dotnet build` can't restore NAudio locally. Push and let the
Windows CI build check it, or compile-check against an NAudio stub with plain `net8.0`.

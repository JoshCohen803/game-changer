# Changelog

What's different in each version of GameChanger, newest first.
Downloads are on the [Releases](../../releases) page.

## 0.11.3 (2026-12-17)

**Fixed**
- **Record now did nothing after a failed start.** If a recording failed to start, GameChanger kept treating it as running, so Record now and the next game launch were both ignored until you restarted the app. A failed recording is now cleared right away.
- **No recording when game window capture fails.** If Windows won't let GameChanger capture a window, it now always records the whole monitor instead. Before, the recording could just stop.
- **Game window capture picked FiveM's loading splash.** It now only uses windows that are at least 1280×720, so the splash is skipped and the real game window is used.

## 0.11.2 (2026-12-17)

**Fixed**
- **Game window capture now finds FiveM's window.** FiveM.exe starts the game in a separate process (FiveM_…_GTAProcess). GameChanger only looked at FiveM.exe, so it never found the game window. It recorded the whole monitor, and only after waiting 90 seconds. It now checks the processes a game starts too, so it finds the window right away.
- **Record now works while GameChanger is waiting for a game window.** Before, it was stuck behind that wait, so pressing it did nothing. If a game's window still hasn't shown up after 45 seconds (down from 90), the whole monitor is recorded.
- The Stream Deck plugin now runs on Node.js 24, as Elgato now requires. Nothing changes for you.
- The sidebar, Live page and mini mode show "Waiting for the … window" while it waits, so it no longer looks like nothing is happening. The Live page also says whether it's recording the game window or the display.

## 0.11.1 (2026-12-06)

**Changed**
- **Several push-to-talk keys per track.** Click a track's push-to-talk box and press a key to add it. Add as many as you like, for example **N** for talking in city and **NumpadMinus** for the radio. The track stays muted in the recording until you hold any one of them. Backspace removes the last key, and the X button removes them all.
- Numpad keys now show proper names (NumpadMinus, NumpadPlus...). Before, the numpad minus key showed as "Key109".

## 0.11.0 (2026-12-06)

**New**
- **Push-to-talk recording.** On the Audio page, give a track a **push-to-talk key**. That track is then only recorded while you hold the key, for example your mic only when you talk in city.
  - The key can be a single key, a combo, or a mouse side button.
  - It still works normally in the game and Discord; GameChanger only watches it.
  - A short tail keeps the ends of words.
- **Push-to-talk switches** at the top of the Audio page. They apply right away, even mid-recording:
  - **On/Off** turns push-to-talk off so every track records all the time.
  - **Only in game recordings** (on by default) records those tracks normally when you record something that isn't a game.
- **Stream Deck: Push-to-talk On/Off** key. While recording it shows whether your mic is *talking* or *muted*. Install the new `GameChanger.streamDeckPlugin` to get it.

## 0.10.0 (2026-12-06)

**New**
- **Game window capture, like OBS game capture.** GameChanger now records just the game's window instead of the whole screen. Anything on top of the game isn't recorded, such as Discord, overlays, notifications or another window.
  - Settings > Recording > **What to record**:
    - **The running game's window** (new default): records the game that started the recording.
    - **A window I pick**: choose any open app from a list, or refresh the list.
    - **Whole monitor**: records the whole screen, like before.
  - The live preview shows the window being recorded.
  - If the window isn't open, GameChanger records the whole monitor instead. If a game is still starting, it waits up to 90 seconds for the window first.
  - Run the game in **borderless** or **windowed** mode. Exclusive fullscreen may not be capturable, in which case GameChanger switches to the whole monitor on its own.

**Changed**
- The recording finishes on its own as soon as the captured window closes.

## 0.9.0 (2026-12-04)

**New**
- **Pit timer alarm plays a sound file.** In the Pit Timer button settings, choose **Play a sound**, then:
  - **Browse** to your sound. GameChanger opens the file picker.
  - Pick where it plays under **Play on**. Any output works, including a Wave Link channel.
  - Set the volume and trim it (for example 0.03 to 0.61 seconds).

  GameChanger plays the sound, so it doesn't rely on Wave Link keyboard shortcuts. GameChanger needs to be running. **Press a keyboard shortcut** is still there if you'd rather use that.
- **Test alarm** plays the sound once so you can check the device and volume.

To record the alarm into your clips, add the output it plays on as an audio source on the Audio page.

## 0.8.1 (2026-12-04)

**Fixed**
- The Stream Deck plugin crashed as soon as it started, so every button showed an error and **Test alarm** did nothing. Download the new `GameChanger.streamDeckPlugin` and double-click it to replace the old one. It needs Stream Deck 7.1 or newer.

## 0.8.0 (2026-12-04)

**New**
- **Stream Deck plugin** (`GameChanger.streamDeckPlugin` on the release page). Double-click it to install. It adds a **GameChanger** category with:
  - **Pit Timer:** set the time on the button. Press to start, pause and resume; hold to reset. The key turns red and flashes when time's up, and then counts up. The alarm presses a keyboard shortcut (default Ctrl+Alt+Shift+F12) a few times, so it plays a Wave Link soundboard sound that uses the same shortcut. **Test alarm** and **Send in 3 s** buttons help you set it up in Wave Link.
  - **Save Clip** (pick a length, or use your first clip hotkey's), **Add Marker** (with a label), **Record / Stop** (the key turns red and shows the time), and **Scene** (a specific scene, or cycle to the next). These work while GameChanger is running.
- **Storage overview** at the top of Settings: which drive your recordings are on, how much space sessions, clips and other files use, how much is free, and about how many hours of recording that leaves. **Open folder** opens your recordings folder.
- **Keep at least this much free space** (Settings, default 20 GB): when the drive gets low, GameChanger deletes the oldest full sessions first. Clips and sessions marked Keep are never deleted. Set it to 0 to turn this off.

**Fixed**
- Closing the game now always stops the recording, including one you started yourself with Record now, the tray, mini mode or Stream Deck while the game was open. It still waits the "Stop recording after the game closes" time first (5 seconds by default).

## 0.7.0 (2026-12-03)

**New**
- **Live page:** a live preview of what's being recorded (video only, like OBS's preview), with a REC timer, how big the session is so far, and quick controls: Record/Stop, Clip buttons for each of your clip lengths, Marker, and the scene.
- **Audio meters** for every source being recorded (Game, Discord, Mic, ...), on the Live page and in mini mode. Green, yellow from -12 dB, red from -3 dB, with a peak marker.
- **Preview in the sidebar** while recording, on every page. Click it to open the Live page.
- **Mini mode:** a compact window with the preview, meters, Record/Stop, Clip, Marker and scene. Open it with **Mini mode** at the bottom of the sidebar or from the tray menu.
  - It stays on top of other windows; use the pin button to turn that off.
  - Drag it near a screen edge or corner and it snaps there.
  - It remembers where you put it, and GameChanger reopens in mini mode if that's how you left it.
  - The expand button goes back to the full app.

**Changed**
- The app now opens on the Live page.
- The preview runs as its own small capture (15 fps), so it can't slow down or interrupt the recording. Untick **Preview** on the Live page to turn it off, or tick **Also when not recording** to keep it on all the time.

## 0.6.0 (2026-12-01)

**New**
- **Audio lanes in the editor:** every source (Game, Discord, Mic, ...) has its own lane under the timeline with its waveform and **M** (mute) and **S** (solo) buttons. Mute your mic and keep everything else, then save: the clip's mix leaves out whatever you muted, and every track is still kept separately.
- This works for clips too, not just full sessions: open a clip in the editor and you get its separate tracks to mute.
- **Easier clips:**
  - **Drag across the thumbnails** to select a clip. A plain click still jumps there.
  - **Quick** buttons (30s, 1m, 2m, 5m) select that much ending at the playhead.
  - **Double-click a marker** to select the moment around it (30 seconds before to 5 seconds after). A single click jumps to it.
  - Give the clip an optional **name** (used in the file name).
  - Press **Enter** to save, and **Esc** to clear the selection.

**Changed**
- The editor now plays at full quality, up to 1080p with sharper scaling (it was 960 pixels wide).
- The window opens a bit larger to make room for the audio lanes.

## 0.5.0 (2026-11-28)

**New**
- **Editor with a timeline.** Click **Edit** on any session, or right-click a clip and choose **Open in editor**.
  - Play and scrub through the whole recording, even hour-long sessions.
  - The timeline shows thumbnails, your marker and clip hotkey presses (yellow and blue), and which scene was on (colored bands).
  - Zoom with the mouse wheel; Shift+wheel scrolls.
  - Pick a start and end (buttons, or **I** and **O**), then **Save as clip**, or **Save + overlays** to go straight to an overlay export.
  - Turn Game, Discord, Mic etc. on or off to hear them separately; tracks you turn off are also left out of the saved clip's mix (they're still saved as their own tracks).
  - Keys: **Space** play/pause, **Left/Right** 5 seconds, **Shift+Left/Right** one frame, **Home/End**.
  - Clips can be trimmed too: the trimmed copy is saved next to the original.

**Fixed**
- Audio track names (Mix, Game, Discord, Mic) now show up in clips in other players and editors.

## 0.4.0 (2026-11-28)

**New**
- **Scenes:** a new page for overlay layouts. Add a local **HTML file** or an **image** (pick it from your PC, like OBS), then drag it on the live preview to move it and pull the corner to resize. Set opacity, layer order and visibility per source.
- **Live preview** of your screen with the scene on top. **Pop out preview** opens it in its own window, for a second monitor.
- **Switch scenes while you play:** add a hotkey with the action "Switch scene" (works from a Stream Deck too), or click "Use this scene". Each switch is remembered on the recording's timeline.
- **Export with overlays:** right-click a clip. A copy is saved with the scene's overlays on top. Your original clip stays clean. You can use the scenes exactly as you switched them while playing, or pick one scene for the whole clip.
- **HTML clocks show the real recording time:** in an export, your page's clock (date, time and timers) is replayed from the moment the clip was recorded, frame by frame. A body-cam style timer shows when it actually happened, not when you exported it.
- The sidebar shows which scene is in use.

**Changed**
- Each new clip saves a small `.json` file next to it with its real start time and scene switches. Export uses it.

## 0.3.0 (2026-11-28)

**Changed**
- New look: a dark Windows 11-style design with a sidebar instead of tabs.
- **Clips** are now thumbnail cards with the clip length on each one. Double-click to play; right-click to show in folder, copy the path or delete.
- **Sessions, Games & apps, Audio and Hotkeys** are now tidy cards you edit directly instead of spreadsheet-style tables.
- **Settings** are grouped into Recording, Startup and Updates, with a short explanation under each.
- The sidebar shows whether you're recording and for how long, with Record and Save clip buttons always in reach.
- The save bar only appears when you've changed something.
- The log moved to its own **Activity** page.
- Hotkeys: click the keys box and press the combination; marker hotkeys no longer show a clip length.

## 0.2.0 (2026-11-28)

**New**
- GameChanger now has a window and a tray icon. Double-click `GameChanger.exe` to open it; closing the window keeps it running in the tray (right-click the icon to exit).
- **Pick what to record:** on the Games & apps tab, click "Add a running app..." and choose any open game or program, or browse to its .exe. Nothing is hard-coded to FiveM any more.
- **Clips tab:** every clip with Play, Show in folder, Copy path and Delete.
- **Sessions tab:** full recordings with their length and size; mark one Keep so it's never auto-deleted.
- **Audio tab:** choose devices from a list instead of typing names.
- **Hotkeys tab:** add hotkeys and press the keys you want instead of typing them.
- **Settings tab:** recordings folder, monitor, frame rate, encoder, bitrate, auto-delete days, and "Start with Windows".
- **Record now / Stop** and **Save clip** buttons in the window and the tray menu.
- A Windows notification when a clip is saved; click it to open the clip's folder.
- Updates in the app: you're told when a new version is out, and can install it or go back to the previous version from Settings.

**Changed**
- New installs start with no games, and the app opens on the Games & apps tab so you can add yours.
- Command-line use (`GameChanger check`, `update`, `devices`, `run`) still works from a terminal.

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

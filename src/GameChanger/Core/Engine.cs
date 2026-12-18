using GameChanger.Config;
using GameChanger.Input;
using GameChanger.Recording;
using GameChanger.Storage;
using GameChanger.Util;
using GameChanger.Watch;

namespace GameChanger.Core;

/// <summary>
/// Runs everything behind the UI: watches for the chosen games, records sessions,
/// handles hotkeys and saves clips. The UI and the console both drive this.
/// </summary>
public sealed class Engine : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SessionRecorder? _session;
    private bool _sessionIsManual;
    private GameConfig? _runningGame;
    private ControlServer? _control;
    private GlobalHotkeys? _hotkeys;
    private CancellationTokenSource? _watchCts;
    private Task? _watchTask;
    private Timer? _retentionTimer;

    public AppConfig Config { get; private set; }
    public string ConfigPath { get; }
    public string? FfmpegPath { get; private set; }

    public bool IsRecording => _session is { HasExited: false };
    public string? RecordingName => _session?.GameName;
    public TimeSpan RecordingTime => TimeSpan.FromSeconds(_session?.CurrentTimeSeconds ?? 0);
    public string? ActiveFolder => _session?.Folder;

    /// <summary>Live loudness of each source being recorded (empty when not recording).</summary>
    public IReadOnlyList<(string Name, float Level)> AudioLevels =>
        _session is { HasExited: false } s ? s.Levels : Array.Empty<(string, float)>();

    /// <summary>Recording started or stopped.</summary>
    /// <summary>Whether push-to-talk keys mute their tracks right now (read live, so the switch works mid-recording).</summary>
    private bool PushToTalkActive() => Config.PushToTalkEnabled && (!Config.PushToTalkOnlyInGames || !_sessionIsManual);

    /// <summary>Turns push-to-talk on or off and saves it (Stream Deck / tray).</summary>
    public void SetPushToTalk(bool on, bool? onlyInGames = null)
    {
        Config.PushToTalkEnabled = on;
        if (onlyInGames is { } g) Config.PushToTalkOnlyInGames = g;
        SaveUiSettings();
        Log.Info(on ? "Push-to-talk on." : "Push-to-talk off: every track records all the time.");
        StateChanged?.Invoke();
    }

    public IReadOnlyList<string> PttMutedTracks => _session is { HasExited: false } s ? s.PttMuted : Array.Empty<string>();

    /// <summary>The game window being recorded, or zero when recording the whole monitor (or not recording).</summary>
    public IntPtr CaptureWindow => _session is { HasExited: false } s ? s.CaptureWindow : IntPtr.Zero;

    /// <summary>Shows a file picker (set by the window app). Returns the chosen path, or null.</summary>
    public Func<string, string?>? PickFile { get; set; }

    public event Action? StateChanged;
    public event Action<string>? ClipSaved;
    /// <summary>The active scene changed.</summary>
    public event Action<string>? SceneChanged;

    public string ActiveScene => Config.ActiveScene;

    public Engine(AppConfig config, string configPath)
    {
        Config = config;
        ConfigPath = configPath;
    }

    private void EnsureActiveScene()
    {
        if (Config.Scenes.Count == 0) Config.ActiveScene = "";
        else if (!Config.Scenes.Any(s => s.Name == Config.ActiveScene)) Config.ActiveScene = Config.Scenes[0].Name;
    }

    /// <summary>Starts hotkeys, the game watcher and the cleanup job (every 10 minutes).</summary>
    public void Start()
    {
        EnsureActiveScene();
        FfmpegPath = Ffmpeg.Locate(Config);
        if (FfmpegPath is null)
            Log.Error("ffmpeg.exe not found. It ships in the \"tools\" folder next to GameChanger.exe; re-download the release zip if it's missing.");

        StartHotkeys();
        StartWatcher();
        Retention.Run(Config);
        _control = new ControlServer(this);
        _retentionTimer = new Timer(_ => Retention.Run(Config, ActiveFolder), null, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10));
    }

    /// <summary>Saves new settings and applies them. A recording in progress keeps going; new video/audio settings apply to the next one.</summary>
    public async Task ApplyConfigAsync(AppConfig config)
    {
        // The active scene is switched live (hotkeys, buttons), so keep the current one unless it was removed.
        config.ActiveScene = Config.ActiveScene;
        config.Ui = Config.Ui;
        // Push-to-talk switches apply instantly from the Audio page / Stream Deck, outside the Settings save.
        config.PushToTalkEnabled = Config.PushToTalkEnabled;
        config.PushToTalkOnlyInGames = Config.PushToTalkOnlyInGames; // window preferences are saved as they change
        Config = config;
        EnsureActiveScene();
        ConfigStore.Save(config, ConfigPath);
        FfmpegPath = Ffmpeg.Locate(Config);

        _hotkeys?.Dispose();
        StartHotkeys();
        await StopWatcherAsync();
        StartWatcher();
        Log.Ok("Settings saved.");
    }

    private void StartHotkeys() => _hotkeys = new GlobalHotkeys(Config.Hotkeys, OnHotkey);

    private void StartWatcher()
    {
        _watchCts = new CancellationTokenSource();
        var watcher = new GameWatcher(Config.Games, Config.GameExitGraceSeconds);
        watcher.GameStarted += g => { _runningGame = g; return StartSessionAsync(g.Name, manual: false); };
        watcher.GameStopped += _ => { _runningGame = null; return StopSessionAsync(manualOnly: false); };
        _watchTask = Task.Run(() => watcher.RunAsync(_watchCts.Token));
    }

    private async Task StopWatcherAsync()
    {
        _runningGame = null;
        if (_watchCts is null) return;
        _watchCts.Cancel();
        try { if (_watchTask != null) await _watchTask; } catch { /* cancelled */ }
        _watchCts.Dispose();
        _watchCts = null;
    }

    public Task StartManualAsync(string name = "Desktop") => StartSessionAsync(name, manual: true);
    public Task StopManualAsync() => StopSessionAsync(manualOnly: true);

    /// <summary>What the app is waiting for before recording starts (shown in the window), or null.</summary>
    public string? WaitingFor { get; private set; }

    private async Task StartSessionAsync(string name, bool manual)
    {
        // A game that just launched may not have its window yet. Wait for it here, outside the lock,
        // so Record now / Stop / settings keep working meanwhile. Record now never waits.
        if (!manual && _session == null && Config.Video.Capture == "game" && _runningGame is { } starting
            && GameWindow.Find(starting) == IntPtr.Zero)
        {
            WaitingFor = $"Waiting for the {starting.Name} window...";
            Log.Info(WaitingFor);
            StateChanged?.Invoke();
            try
            {
                for (int i = 0; i < 45 && _session == null && GameWindow.Find(starting) == IntPtr.Zero; i++)
                {
                    await Task.Delay(1000);
                    if (_runningGame != starting) return; // the game closed before its window showed up
                }
            }
            finally
            {
                WaitingFor = null;
                StateChanged?.Invoke();
            }
        }

        await _gate.WaitAsync();
        try
        {
            if (_session is { HasExited: true } dead)
            {
                // A recording that already ended on its own (FFmpeg failed, the window closed) mustn't block a new one.
                _session = null;
                try { await dead.DisposeAsync(); } catch (Exception ex) { Log.Warn($"Cleaning up the last recording: {ex.Message}"); }
            }
            if (_session != null)
            {
                // A recording you started by hand belongs to the game once the game is running,
                // so closing the game stops it.
                if (!manual && _sessionIsManual)
                {
                    _sessionIsManual = false;
                    Log.Info($"{name} is running: this recording will stop when it closes.");
                }
                return;
            }
            if (manual && _runningGame is { } game)
            {
                name = game.Name;
                manual = false;
            }
            if (FfmpegPath is null)
            {
                Log.Error("Can't record: ffmpeg.exe not found.");
                return;
            }
            _sessionIsManual = manual;
            var window = IntPtr.Zero;
            var watched = _runningGame;
            // Which window to capture: a window you picked in Settings, or the running game's.
            var target = Config.Video.Capture switch
            {
                "window" when !string.IsNullOrWhiteSpace(Config.Video.CaptureProcess) =>
                    new GameConfig { Name = Config.Video.CaptureProcess, Process = Config.Video.CaptureProcess },
                "game" => watched,
                _ => null,
            };
            if (target != null)
            {
                window = GameWindow.Find(target);
                if (window == IntPtr.Zero) Log.Warn($"Couldn't find the {target.Name} window; recording the whole monitor instead.");
            }

            _session = SessionRecorder.Start(Config, FfmpegPath, name, window, PushToTalkActive);
            if (window != IntPtr.Zero)
            {
                // If window capture fails to start (old FFmpeg, exclusive fullscreen...), fall back to the monitor.
                await Task.Delay(3000);
                if (_session.HasExited)
                {
                    Log.Warn("Game window capture didn't start; recording the whole monitor instead.");
                    await _session.DisposeAsync();
                    _session = SessionRecorder.Start(Config, FfmpegPath, name, default, PushToTalkActive);
                }
                else if (!_session.HasExited)
                    Log.Info($"Capturing only the {name} window; things on top of it aren't recorded.");
            }
            _sessionIsManual = manual;
            _session.LogScene(Config.ActiveScene);
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't start recording: {ex.Message}");
        }
        finally { _gate.Release(); }
        StateChanged?.Invoke();
    }

    /// <summary>manualOnly=false is the watcher: it doesn't stop a recording you started by hand.</summary>
    private async Task StopSessionAsync(bool manualOnly)
    {
        await _gate.WaitAsync();
        try
        {
            if (_session is null) return;
            if (!manualOnly && _sessionIsManual) return;
            await _session.StopAsync(Config);
            await _session.DisposeAsync();
            _session = null;
        }
        finally { _gate.Release(); }
        StateChanged?.Invoke();
    }

    public void SaveClip(int seconds, string label = "")
    {
        var session = _session;
        var ffmpeg = FfmpegPath;
        if (session is null || session.HasExited || ffmpeg is null)
        {
            Log.Warn("Not recording right now; nothing to clip.");
            return;
        }
        session.AddMarker($"clip {seconds}s");
        Beep();
        _ = Task.Run(async () =>
        {
            var path = await ClipSaver.SaveAsync(Config, ffmpeg, session, seconds, label);
            if (path != null) ClipSaved?.Invoke(path);
        });
    }

    public void AddMarker(string label = "marker")
    {
        var session = _session;
        if (session is null || session.HasExited)
        {
            Log.Warn("Not recording right now; marker skipped.");
            return;
        }
        session.AddMarker(label);
        Log.Ok($"Marker added at {TimeSpan.FromSeconds(session.CurrentTimeSeconds):hh\\:mm\\:ss}");
        Beep();
    }

    /// <summary>Saves window/preview preferences right away.</summary>
    public void SaveUiSettings()
    {
        try { ConfigStore.Save(Config, ConfigPath); }
        catch (Exception ex) { Log.Warn($"Couldn't save window settings: {ex.Message}"); }
    }

    /// <summary>Makes a scene active, logs it on the running session's timeline, and remembers it.</summary>
    public void SwitchScene(string name)
    {
        var scene = Config.Scenes.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (scene is null)
        {
            Log.Warn($"Scene \"{name}\" doesn't exist.");
            return;
        }
        if (Config.ActiveScene == scene.Name) return;
        Config.ActiveScene = scene.Name;
        try { ConfigStore.Save(Config, ConfigPath); } catch (Exception ex) { Log.Warn($"Couldn't save active scene: {ex.Message}"); }
        _session?.LogScene(scene.Name);
        Log.Ok($"Scene: {scene.Name}");
        SceneChanged?.Invoke(scene.Name);
    }

    private void OnHotkey(HotkeyConfig h)
    {
        if (h.Action.Equals("scene", StringComparison.OrdinalIgnoreCase))
        {
            SwitchScene(h.Scene);
            return;
        }
        if (h.Action.Equals("marker", StringComparison.OrdinalIgnoreCase))
            AddMarker(string.IsNullOrWhiteSpace(h.Label) ? "marker" : h.Label);
        else if (h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))
            SaveClip(h.Seconds, h.Label);
        else
            Log.Warn($"{h.Keys}: unknown action \"{h.Action}\".");
    }

    private void Beep()
    {
        if (!Config.BeepOnClip) return;
        try { Console.Beep(1200, 90); } catch { /* no speaker */ }
    }

    public async ValueTask DisposeAsync()
    {
        _retentionTimer?.Dispose();
        _control?.Dispose();
        _hotkeys?.Dispose();
        await StopWatcherAsync();
        await StopSessionAsync(manualOnly: true);
    }
}

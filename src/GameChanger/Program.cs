using GameChanger.Audio;
using GameChanger.Config;
using GameChanger.Input;
using GameChanger.Recording;
using GameChanger.Storage;
using GameChanger.Update;
using GameChanger.Util;
using GameChanger.Watch;

namespace GameChanger;

public static class Program
{
    private const string Usage = """
        GameChanger v{0} - game session recorder and clipper

        Usage:
          GameChanger                  Watch for your games and record automatically (same as "run")
          GameChanger record [name]    Start recording right now; Enter or Ctrl+C stops
          GameChanger check            Test FFmpeg, GPU encoder, screen capture and audio devices
          GameChanger devices          List audio devices for config.json
          GameChanger update check     See if a newer version is on GitHub
          GameChanger update install [version] [--force]
                                       Install the latest (or a specific) version
          GameChanger update list      Show GitHub releases and saved local versions
          GameChanger update revert [version] [--force]
                                       Go back to the previous (or a specific) saved version
          GameChanger version

        Options:
          --config <path>              Use a different config file (default: config.json next to the exe)
        """;

    public static async Task<int> Main(string[] args)
    {
        var code = await MainCore(args);
        // Double-clicked (no arguments): keep the window open so errors can be read.
        if (args.Length == 0 && code != 0 && !Console.IsInputRedirected)
        {
            Console.WriteLine();
            Console.WriteLine("Press Enter to close.");
            Console.ReadLine();
        }
        return code;
    }

    private static async Task<int> MainCore(string[] args)
    {
        var list = args.ToList();
        var configPath = TakeOption(list, "--config") ?? Path.Combine(AppContext.BaseDirectory, "config.json");
        var force = list.Remove("--force");
        var command = list.Count > 0 ? list[0].ToLowerInvariant() : "run";

        if (command is "help" or "-h" or "--help" or "/?")
        {
            Console.WriteLine(string.Format(Usage, Updater.CurrentVersion));
            return 0;
        }
        if (command is "version" or "--version")
        {
            Console.WriteLine($"GameChanger v{Updater.CurrentVersion}");
            return 0;
        }
        if (command == "devices")
        {
            AudioDevices.PrintAll();
            return 0;
        }

        AppConfig config;
        try { config = LoadOrCreateConfig(configPath); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Config error in {configPath}: {ex.Message}");
            return 1;
        }

        Log.Init(config.ResolvedRecordingsFolder);
        Log.Info($"GameChanger v{Updater.CurrentVersion}  config: {configPath}");

        try
        {
            return command switch
            {
                "run" => await RunAsync(config, manualName: null),
                "record" => await RunAsync(config, manualName: list.Count > 1 ? list[1] : "Manual"),
                "check" => await CheckAsync(config),
                "update" => await UpdateAsync(config, list.Skip(1).ToList(), force),
                _ => Unknown(command),
            };
        }
        catch (Exception ex)
        {
            Log.Error(ex.Message);
            return 1;
        }
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"Unknown command \"{command}\". Run \"GameChanger help\".");
        return 1;
    }

    // ---------- run / record ----------

    private static async Task<int> RunAsync(AppConfig config, string? manualName)
    {
        var ffmpeg = Ffmpeg.Locate(config);
        if (ffmpeg is null)
        {
            Log.Error("ffmpeg.exe not found. It ships in the \"tools\" folder next to GameChanger.exe; re-download the release zip if it's missing.");
            return 1;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        await using var app = new App(config, ffmpeg);
        using var hotkeys = new GlobalHotkeys(config.Hotkeys, app.OnHotkey);

        Retention.Run(config);
        if (config.Updates.CheckOnStartup)
            _ = Task.Run(async () => { using var u = new Updater(config.Updates); await u.CheckInBackgroundAsync(); });

        if (manualName != null)
        {
            await app.StartSessionAsync(manualName);
            Log.Info("Press Enter or Ctrl+C to stop recording.");
            var enter = Task.Run(() => Console.ReadLine());
            await Task.WhenAny(enter, Task.Delay(Timeout.Infinite, cts.Token).ContinueWith(_ => { }));
        }
        else
        {
            var watcher = new GameWatcher(config.Games, config.GameExitGraceSeconds);
            watcher.GameStarted += g => app.StartSessionAsync(g.Name);
            watcher.GameStopped += _ => app.StopSessionAsync();

            using var retentionTimer = new Timer(_ => Retention.Run(config, app.ActiveFolder), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
            Log.Info("Running. Press Ctrl+C to quit.");
            await watcher.RunAsync(cts.Token);
        }

        await app.StopSessionAsync();
        return 0;
    }

    private sealed class App : IAsyncDisposable
    {
        private readonly AppConfig _config;
        private readonly string _ffmpeg;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private SessionRecorder? _session;

        public App(AppConfig config, string ffmpeg)
        {
            _config = config;
            _ffmpeg = ffmpeg;
        }

        public string? ActiveFolder => _session?.Folder;

        public async Task StartSessionAsync(string name)
        {
            await _gate.WaitAsync();
            try
            {
                if (_session != null) return;
                _session = SessionRecorder.Start(_config, _ffmpeg, name);
            }
            catch (Exception ex)
            {
                Log.Error($"Couldn't start recording: {ex.Message}");
            }
            finally { _gate.Release(); }
        }

        public async Task StopSessionAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_session is null) return;
                await _session.StopAsync(_config);
                await _session.DisposeAsync();
                _session = null;
            }
            finally { _gate.Release(); }
        }

        public void OnHotkey(HotkeyConfig h)
        {
            var session = _session;
            if (session is null || session.HasExited)
            {
                Log.Warn($"{h.Keys}: not recording right now.");
                return;
            }

            if (h.Action.Equals("marker", StringComparison.OrdinalIgnoreCase))
            {
                session.AddMarker(string.IsNullOrWhiteSpace(h.Label) ? "marker" : h.Label);
                Log.Ok($"Marker added at {TimeSpan.FromSeconds(session.CurrentTimeSeconds):hh\\:mm\\:ss}");
                Beep();
                return;
            }

            if (h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))
            {
                session.AddMarker($"clip {h.Seconds}s");
                Beep();
                _ = ClipSaver.SaveAsync(_config, _ffmpeg, session, h.Seconds, h.Label);
                return;
            }

            Log.Warn($"{h.Keys}: unknown action \"{h.Action}\".");
        }

        private void Beep()
        {
            if (!_config.BeepOnClip) return;
            try { Console.Beep(1200, 90); } catch { /* no speaker */ }
        }

        public async ValueTask DisposeAsync() => await StopSessionAsync();
    }

    // ---------- check ----------

    private static async Task<int> CheckAsync(AppConfig config)
    {
        int failures = 0;
        void Pass(string m) => Log.Ok(m);
        void Fail(string m) { Log.Error(m); failures++; }

        var ffmpeg = Ffmpeg.Locate(config);
        if (ffmpeg is null)
        {
            Fail("ffmpeg.exe not found (tools\\ffmpeg.exe, PATH, or ffmpegPath in config.json).");
            return 1;
        }

        var ver = await Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-version" }, TimeSpan.FromSeconds(20));
        Pass($"FFmpeg: {ver.StdOut.Split('\n').FirstOrDefault()?.Trim()}  ({ffmpeg})");

        var filters = await Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-filters" }, TimeSpan.FromSeconds(20));
        if (filters.StdOut.Contains("ddagrab")) Pass("ddagrab screen capture is available.");
        else Fail("This FFmpeg build has no ddagrab filter. Use a recent full build (6.1 or newer).");

        var encoders = await Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-encoders" }, TimeSpan.FromSeconds(20));
        if (encoders.StdOut.Contains(config.Video.Encoder)) Pass($"Encoder {config.Video.Encoder} is in this build.");
        else Fail($"Encoder {config.Video.Encoder} isn't in this FFmpeg build.");

        Log.Info("Test: capturing the screen and encoding for 3 seconds...");
        var v = config.Video;
        var testArgs = new List<string>
        {
            "-hide_banner", "-loglevel", "error",
            "-f", "lavfi", "-i", $"ddagrab=output_idx={v.MonitorIndex}:framerate={v.Framerate}",
            "-t", "3", "-c:v", v.Encoder, "-b:v", $"{v.BitrateKbps}k",
        };
        if (!string.IsNullOrWhiteSpace(v.ExtraFilter)) testArgs.InsertRange(testArgs.IndexOf("-t"), new[] { "-vf", v.ExtraFilter });
        testArgs.AddRange(new[] { "-f", "null", "-" });
        var test = await Ffmpeg.RunAsync(ffmpeg, testArgs, TimeSpan.FromSeconds(30));
        if (test.ExitCode == 0) Pass($"Captured monitor {v.MonitorIndex} and encoded with {v.Encoder}.");
        else Fail($"Capture/encode test failed: {test.StdErr.Trim()}");

        foreach (var t in config.EnabledTracks)
        {
            try
            {
                var d = AudioDevices.Resolve(t);
                Pass($"Audio \"{t.Name}\" ({t.Mode}) -> {d.FriendlyName}");
            }
            catch (Exception ex) { Fail(ex.Message); }
        }
        if (!config.EnabledTracks.Any()) Log.Warn("No audio tracks configured; recordings will be silent.");

        foreach (var h in config.Hotkeys)
        {
            if (GlobalHotkeys.TryParse(h.Keys, out _, out _)) Pass($"Hotkey {h.Keys} parses.");
            else Fail($"Hotkey \"{h.Keys}\" isn't recognised.");
        }

        Log.Info($"Recordings folder: {config.ResolvedRecordingsFolder}");
        Console.WriteLine();
        if (failures == 0) Log.Ok("All checks passed. Try \"GameChanger record\" next.");
        else Log.Error($"{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    // ---------- update ----------

    private static async Task<int> UpdateAsync(AppConfig config, List<string> args, bool force)
    {
        using var updater = new Updater(config.Updates);
        var sub = args.Count > 0 ? args[0].ToLowerInvariant() : "check";
        var arg = args.Count > 1 ? args[1] : null;
        var current = Updater.CurrentVersion;

        switch (sub)
        {
            case "check":
            {
                var latest = await updater.GetLatestAsync();
                if (latest is null) { Log.Info($"No releases found for {config.Updates.Repository}. You have v{current}."); return 0; }
                if (latest.Version > current)
                {
                    Log.Ok($"Update available: v{latest.Version} ({latest.Name}). You have v{current}.");
                    if (!string.IsNullOrWhiteSpace(latest.Notes)) Console.WriteLine($"\n{latest.Notes.Trim()}\n");
                    Log.Info("Install it with \"GameChanger update install\".");
                }
                else Log.Ok($"You're on the latest version (v{current}).");
                return 0;
            }
            case "install":
            {
                var releases = await updater.GetReleasesAsync();
                ReleaseInfo? target;
                if (arg is null)
                {
                    target = releases.FirstOrDefault(r => r.AssetApiUrl != null);
                    if (target is null) { Log.Error("No installable releases found."); return 1; }
                    if (target.Version <= current && !force)
                    {
                        Log.Ok($"Already on the latest version (v{current}).");
                        return 0;
                    }
                }
                else
                {
                    var wanted = Updater.ParseVersion(arg);
                    target = releases.FirstOrDefault(r => r.Version == wanted);
                    if (target is null) { Log.Error($"No release v{arg.TrimStart('v')} found. Try \"GameChanger update list\"."); return 1; }
                }
                return await updater.InstallAsync(target, force) ? 0 : 1;
            }
            case "list":
            {
                Console.WriteLine($"\nCurrent: v{current}\n\nGitHub releases ({config.Updates.Repository}):");
                try
                {
                    foreach (var r in await updater.GetReleasesAsync())
                    {
                        var marks = (r.Version == current ? "  <- current" : "") + (r.Prerelease ? "  (pre-release)" : "") + (r.AssetApiUrl is null ? "  (no download)" : "");
                        Console.WriteLine($"  v{r.Version,-10} {r.Published:yyyy-MM-dd}  {r.Name}{marks}");
                    }
                }
                catch (Exception ex) { Log.Warn(ex.Message); }

                Console.WriteLine("\nSaved versions (for revert):");
                var backups = Updater.LocalBackups();
                if (backups.Count == 0) Console.WriteLine("  none yet");
                foreach (var b in backups) Console.WriteLine($"  v{b.Version,-10} saved {b.SavedAt.ToLocalTime():yyyy-MM-dd HH:mm}");
                Console.WriteLine();
                return 0;
            }
            case "revert":
                return updater.Revert(arg, force) ? 0 : 1;
            default:
                Console.Error.WriteLine("Use: update check | install [version] | list | revert [version]");
                return 1;
        }
    }

    // ---------- helpers ----------

    private static AppConfig LoadOrCreateConfig(string path)
    {
        if (!File.Exists(path))
        {
            var example = Path.Combine(AppContext.BaseDirectory, "config.example.json");
            if (File.Exists(example)) File.Copy(example, path);
            else File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new AppConfig(), AppConfig.JsonOptions));
            Console.WriteLine($"Created {path} with default settings (edit it to change audio devices, games or hotkeys).");
        }
        return AppConfig.Load(path);
    }

    private static string? TakeOption(List<string> args, string name)
    {
        var i = args.FindIndex(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Count) return null;
        var value = args[i + 1];
        args.RemoveRange(i, 2);
        return value;
    }
}

using GameChanger.Audio;
using GameChanger.Config;
using GameChanger.Core;
using GameChanger.Input;
using GameChanger.Recording;
using GameChanger.Update;
using GameChanger.Util;

namespace GameChanger;

public static partial class Program
{
    private const string Usage = """
        GameChanger v{0} - game session recorder and clipper

        Usage:
          GameChanger                  Open the app (tray icon + window)
          GameChanger run              Console mode: watch for your games and record automatically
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

    [STAThread]
    public static int Main(string[] args)
    {
        var editorTest = Array.FindIndex(args, a => a.Equals("--selftest-editor", StringComparison.OrdinalIgnoreCase));
        if (editorTest >= 0 && editorTest + 1 < args.Length)
            return Ui.GuiHost.SelfTestEditor(args[editorTest + 1]);

        var selftest = Array.FindIndex(args, a => a.Equals("--selftest-export", StringComparison.OrdinalIgnoreCase));
        if (selftest >= 0 && selftest + 1 < args.Length)
            return Ui.GuiHost.SelfTestExport(args[selftest + 1]);

        var shot = Array.FindIndex(args, a => a.Equals("--screenshot", StringComparison.OrdinalIgnoreCase));
        if (shot >= 0 && shot + 1 < args.Length)
            return Ui.GuiHost.Screenshot(args[shot + 1]);

        // No command (just --tray / --config) opens the app; anything else is the command line.
        var rest = new List<string>(args);
        TakeOption(rest, "--config");
        rest.RemoveAll(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        if (rest.Count == 0)
            return Ui.GuiHost.Run(args);

        ConsoleHost.Attach();
        try
        {
            return MainCore(args).GetAwaiter().GetResult();
        }
        finally
        {
            ConsoleHost.Detach();
        }
    }

    private static async Task<int> MainCore(string[] args)
    {
        var list = args.ToList();
        var configPath = TakeOption(list, "--config") ?? ConfigStore.DefaultPath;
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
        try
        {
            config = ConfigStore.LoadOrCreate(configPath, out var created);
            if (created) Console.WriteLine($"Created {configPath} with default settings.");
        }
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
                "run" => await RunAsync(config, configPath, manualName: null),
                "record" => await RunAsync(config, configPath, manualName: list.Count > 1 ? list[1] : "Desktop"),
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

    // ---------- run / record (console) ----------

    private static async Task<int> RunAsync(AppConfig config, string configPath, string? manualName)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

        await using var engine = new Engine(config, configPath);
        engine.Start();
        if (engine.FfmpegPath is null) return 1;

        if (config.Updates.CheckOnStartup)
            _ = Task.Run(async () => { using var u = new Updater(config.Updates); await u.CheckInBackgroundAsync(); });

        if (manualName != null)
        {
            await engine.StartManualAsync(manualName);
            Log.Info("Press Enter or Ctrl+C to stop recording.");
            var enter = Task.Run(() => Console.ReadLine());
            await Task.WhenAny(enter, Task.Delay(Timeout.Infinite, cts.Token).ContinueWith(_ => { }));
        }
        else
        {
            Log.Info("Running. Press Ctrl+C to quit.");
            try { await Task.Delay(Timeout.Infinite, cts.Token); } catch (OperationCanceledException) { }
        }
        return 0;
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
        if (filters.StdOut.Contains("gfxcapture")) Pass("gfxcapture game window capture is available.");
        else Log.Warn("This FFmpeg build has no gfxcapture filter (8.1 or newer), so game window capture falls back to the whole monitor.");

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

    private static string? TakeOption(List<string> args, string name)
    {
        var i = args.FindIndex(a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Count) return null;
        var value = args[i + 1];
        args.RemoveRange(i, 2);
        return value;
    }
}

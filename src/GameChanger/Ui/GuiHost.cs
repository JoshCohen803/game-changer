using System.Diagnostics;
using System.Windows;
using GameChanger.Config;
using GameChanger.Core;
using GameChanger.Update;
using GameChanger.Util;

namespace GameChanger.Ui;

/// <summary>Starts the windowed app: one instance, a tray icon, the main window and the recording engine.</summary>
internal static class GuiHost
{
    private const string MutexName = "GameChanger.SingleInstance";
    private const string ShowEventName = "GameChanger.ShowWindow";

    public static int Run(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, MutexName, out var firstInstance);
        if (!firstInstance)
        {
            // Already running: bring that window forward instead of starting twice.
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { /* old instance closing */ }
            return 0;
        }

        var startInTray = args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        var configPath = ConfigPathFrom(args);

        var app = CreateApp();

        AppConfig config;
        bool created;
        try
        {
            config = ConfigStore.LoadOrCreate(configPath, out created);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't read {configPath}:\n\n{ex.Message}\n\nFix or delete the file and start GameChanger again.",
                "GameChanger", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }

        Log.Init(config.ResolvedRecordingsFolder);
        Log.Info($"GameChanger v{Updater.CurrentVersion} started.");
        StartupRegistration.RefreshPathIfEnabled();

        var engine = new Engine(config, configPath);
        var window = new MainWindow(engine);
        var tray = new TrayIcon(engine, app.Dispatcher);
        var restart = false;

        void Exit()
        {
            window.CloseForReal();
            app.Shutdown();
        }

        tray.OpenRequested += () => window.ShowAndActivate();
        tray.ExitRequested += Exit;
        var toldAboutTray = false;
        window.HiddenToTray += () =>
        {
            if (toldAboutTray) return;
            toldAboutTray = true;
            tray.Notify("GameChanger is still running", "It keeps recording from the tray. Right-click the icon to exit.", forClip: false);
        };
        window.RestartRequested += () =>
        {
            restart = true;
            Exit();
        };

        app.DispatcherUnhandledException += (_, e) =>
        {
            Log.Error($"Unexpected error: {e.Exception}");
            MessageBox.Show(e.Exception.Message, "GameChanger error", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var showWait = ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_, _) => app.Dispatcher.BeginInvoke(window.ShowAndActivate), null, Timeout.Infinite, executeOnlyOnce: false);

        engine.Start();

        var noGames = !config.Games.Any(g => g.Enabled);
        if (!startInTray || created || noGames)
        {
            window.Show();
            if (noGames) window.ShowTab("games");
        }

        if (config.Updates.CheckOnStartup)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var updater = new Updater(config.Updates);
                    var latest = await updater.GetLatestAsync();
                    if (latest != null && latest.Version > Updater.CurrentVersion)
                    {
                        Log.Info($"Update available: v{latest.Version}.");
                        await app.Dispatcher.BeginInvoke(() =>
                        {
                            window.ShowUpdateAvailable(latest);
                            tray.Notify("Update available", $"GameChanger v{latest.Version} is ready. Open GameChanger to install it.", forClip: false);
                        });
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Update check failed: {ex.Message}");
                }
            });
        }

        app.Run();

        showWait.Unregister(null);
        tray.Dispose();
        try { engine.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(20)); }
        catch (Exception ex) { Log.Warn($"Shutdown: {ex.Message}"); }
        Log.Info("GameChanger closed.");

        if (restart)
        {
            mutex.ReleaseMutex();
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true }); }
            catch (Exception ex) { Log.Error($"Couldn't restart: {ex.Message}"); }
        }
        return 0;
    }

    private static App CreateApp()
    {
        var app = new App();
        app.InitializeComponent();
        app.ThemeMode = ThemeMode.Dark; // WPF Fluent theme (Windows 11 look)
        return app;
    }

    /// <summary>
    /// CI design check: renders every page with sample content to PNGs and exits.
    /// Uses a throwaway config, so nothing on the machine is touched.
    /// </summary>
    public static int Screenshot(string folder)
    {
        var app = CreateApp();
        var temp = Path.Combine(Path.GetTempPath(), $"gamechanger_shots_{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        var config = new AppConfig
        {
            RecordingsFolder = temp,
            Games =
            {
                new GameConfig { Name = "FiveM", Process = "FiveM_*GTAProcess" },
                new GameConfig { Name = "Rocket League", Process = "RocketLeague" },
            },
            AudioTracks =
            {
                new AudioTrackConfig { Name = "Game", Device = "Game (Elgato Virtual Audio)", Mode = "loopback" },
                new AudioTrackConfig { Name = "Discord", Device = "Voice Chat (Elgato Virtual Audio)", Mode = "loopback" },
                new AudioTrackConfig { Name = "Mic", Device = "Microphone (Elgato Wave XLR)", Mode = "input" },
            },
            Hotkeys =
            {
                new HotkeyConfig { Keys = "Ctrl+Alt+F9", Action = "clip", Seconds = 30 },
                new HotkeyConfig { Keys = "Ctrl+Alt+F10", Action = "clip", Seconds = 120 },
                new HotkeyConfig { Keys = "Ctrl+Alt+F11", Action = "clip", Seconds = 300 },
                new HotkeyConfig { Keys = "Ctrl+Alt+F8", Action = "marker", Label = "moment" },
                new HotkeyConfig { Keys = "Ctrl+Alt+F7", Action = "scene", Scene = "Bodycam" },
            },
            Scenes =
            {
                new SceneConfig
                {
                    Name = "Bodycam",
                    Sources =
                    {
                        new SourceConfig { Type = "html", Name = "Axon overlay", Path = @"C:\Overlays\axon.html", X = 0, Y = 0, Width = 1, Height = 1 },
                        new SourceConfig { Type = "image", Name = "Badge", Path = @"C:\Overlays\badge.png", X = 0.03, Y = 0.72, Width = 0.12, Height = 0.213 },
                    },
                },
                new SceneConfig { Name = "Clean" },
            },
            ActiveScene = "Bodycam",
        };
        var configPath = Path.Combine(temp, "config.json");
        ConfigStore.Save(config, configPath);

        var engine = new Engine(config, configPath);
        var window = new MainWindow(engine);
        var exitCode = 0;
        window.ContentRendered += (_, _) =>
        {
            try
            {
                window.LoadSampleData();
                window.RenderPages(folder);
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(folder, "error.txt"), ex.ToString());
                exitCode = 1;
            }
            window.CloseForReal();
            app.Shutdown();
        };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "error.txt"), e.Exception + Environment.NewLine);
            exitCode = 1;
            e.Handled = true;
        };
        window.Show();
        app.Run();
        return exitCode;
    }

    /// <summary>
    /// CI end-to-end check of overlay export: makes a test clip, a body-cam style HTML page with a
    /// ticking clock, and an image; exports with a scene switch at 3 s; saves frames to look at.
    /// </summary>
    public static int SelfTestExport(string folder)
    {
        var app = CreateApp();
        var exitCode = 1;
        Directory.CreateDirectory(folder);
        var report = new System.Text.StringBuilder();

        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                var ffmpeg = Recording.Ffmpeg.Locate(new AppConfig()) ?? throw new InvalidOperationException("ffmpeg.exe not found");
                var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"gc_selftest_{Guid.NewGuid():N}")).FullName;
                var clip = Path.Combine(temp, "2026-01-01_12-00-00_Test_6s.mp4");
                var make = await Recording.Ffmpeg.RunAsync(ffmpeg, new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
                    "-t", "6", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", clip,
                });
                if (make.ExitCode != 0) throw new InvalidOperationException("Couldn't make test clip: " + make.StdErr);

                var html = Path.Combine(temp, "bodycam.html");
                File.WriteAllText(html, TestPage);
                var logo = Path.Combine(temp, "logo.png");
                SavePng(logo, 200, 200, dc => dc.DrawEllipse(System.Windows.Media.Brushes.OrangeRed,
                    new System.Windows.Media.Pen(System.Windows.Media.Brushes.White, 10), new Point(100, 100), 90, 90));

                new Recording.ClipInfo
                {
                    Game = "Test",
                    StartedAtUtc = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc),
                    LengthSeconds = 6,
                    Scenes = { new Recording.SceneMark { At = 0, Scene = "Bodycam" }, new Recording.SceneMark { At = 3, Scene = "Logo" } },
                }.Save(clip);

                var config = new AppConfig
                {
                    Video = { BitrateKbps = 4000 },
                    Scenes =
                    {
                        new SceneConfig { Name = "Bodycam", Sources = { new SourceConfig { Type = "html", Name = "bodycam", Path = html, Width = 1, Height = 1, Fps = 5 } } },
                        new SceneConfig { Name = "Logo", Sources = { new SourceConfig { Type = "image", Name = "logo", Path = logo, X = 0.03, Y = 0.7, Width = 0.15, Height = 0.2667 } } },
                    },
                    ActiveScene = "Bodycam",
                };

                // Raw HTML capture: is the background transparent?
                using (var r = await Overlay.HtmlRenderer.CreateAsync(1280, 720, new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)))
                {
                    await r.LoadAsync(html);
                    await r.AdvanceAsync(2000);
                    var png = await r.CaptureAsync();
                    File.WriteAllBytes(Path.Combine(folder, "html-capture.png"), png);
                    var frame = System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(png));
                    var conv = new System.Windows.Media.Imaging.FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    var px = new byte[4];
                    conv.CopyPixels(new Int32Rect(10, conv.PixelHeight - 10, 1, 1), px, 4, 0);
                    report.AppendLine($"HTML capture {conv.PixelWidth}x{conv.PixelHeight}, corner pixel BGRA = {px[0]},{px[1]},{px[2]},{px[3]} (alpha 0 = transparent)");
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var output = await Overlay.OverlayExporter.ExportAsync(config, ffmpeg, clip, null, null, encoderOverride: "libx264")
                             ?? throw new InvalidOperationException("Export returned nothing");
                report.AppendLine($"Export took {sw.Elapsed.TotalSeconds:F1}s -> {Path.GetFileName(output)} ({new FileInfo(output).Length / 1024} KB)");

                foreach (var t in new[] { "0.5", "1.5", "2.5", "4.5" })
                {
                    await Recording.Ffmpeg.RunAsync(ffmpeg, new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-y", "-ss", t, "-i", output, "-frames:v", "1",
                        Path.Combine(folder, $"export-at-{t}s.png"),
                    });
                }
                var streams = await Recording.Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-i", output });
                report.AppendLine(string.Join(Environment.NewLine, streams.StdErr.Split('\n').Where(l => l.Contains("Stream") || l.Contains("Duration")).Select(l => l.Trim())));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                report.AppendLine("FAILED: " + ex);
            }
            finally
            {
                File.WriteAllText(Path.Combine(folder, "selftest.txt"), report.ToString());
                app.Shutdown();
            }
        });
        app.Run();
        return exitCode;
    }

    private static void SavePng(string path, int w, int h, Action<System.Windows.Media.DrawingContext> draw)
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    /// <summary>A body-cam style overlay like Josh's: a clock driven by setInterval and new Date().</summary>
    private const string TestPage = """
        <!doctype html><html><head><meta charset="utf-8"><style>
        html,body{margin:0;background:transparent;overflow:hidden}
        #box{position:absolute;top:4vh;right:3vw;font:700 4.5vh Consolas,monospace;color:#fff;text-align:right;text-shadow:0 0 6px #000}
        </style></head><body><div id="box"><div id="t"></div><div>AXON BODY 3 X6031234A</div><div id="c"></div></div>
        <script>
        const pad = n => String(n).padStart(2, '0');
        let ticks = 0;
        function draw() {
          const d = new Date();
          document.getElementById('t').textContent =
            d.getUTCFullYear() + '-' + pad(d.getUTCMonth() + 1) + '-' + pad(d.getUTCDate()) + ' ' +
            pad(d.getUTCHours()) + ':' + pad(d.getUTCMinutes()) + ':' + pad(d.getUTCSeconds()) + ' UTC';
          document.getElementById('c').textContent = 'interval ticks: ' + ticks;
        }
        setInterval(() => { ticks++; draw(); }, 1000);
        draw();
        </script></body></html>
        """;

    private static string ConfigPathFrom(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--config", StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return ConfigStore.DefaultPath;
    }
}

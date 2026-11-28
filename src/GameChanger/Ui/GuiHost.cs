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

        var app = new App();
        app.InitializeComponent();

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

    private static string ConfigPathFrom(string[] args)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals("--config", StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return ConfigStore.DefaultPath;
    }
}

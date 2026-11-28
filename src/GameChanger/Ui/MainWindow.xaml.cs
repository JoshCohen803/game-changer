using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GameChanger.Config;
using GameChanger.Core;
using GameChanger.Input;
using GameChanger.Recording;
using GameChanger.Update;
using GameChanger.Util;
using NAudio.CoreAudioApi;

namespace GameChanger.Ui;

public sealed class ClipRow
{
    public string Name { get; init; } = "";
    public string Path { get; init; } = "";
    public DateTime Saved { get; init; }
    public string SizeText { get; init; } = "";
}

public sealed class SessionRow
{
    public string Game { get; init; } = "";
    public string Folder { get; init; } = "";
    public DateTime Started { get; init; }
    public string LengthText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public bool Keep { get; init; }
}

public partial class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly DispatcherTimer _statusTimer;
    private AppConfig _draft;
    private ReleaseInfo? _availableUpdate;
    private bool _capturing;
    private bool _allowClose;

    public ObservableCollection<string> DeviceNames { get; } = new();
    private readonly ObservableCollection<ClipRow> _clips = new();
    private readonly ObservableCollection<SessionRow> _sessions = new();
    private ObservableCollection<GameConfig> _games = new();
    private ObservableCollection<AudioTrackConfig> _tracks = new();
    private ObservableCollection<HotkeyConfig> _hotkeys = new();

    /// <summary>Raised the first time the window is closed to the tray.</summary>
    public event Action? HiddenToTray;
    /// <summary>Raised when the user asks to restart into an updated/reverted version.</summary>
    public event Action? RestartRequested;

    public MainWindow(Engine engine)
    {
        InitializeComponent();
        _engine = engine;
        DataContext = this;

        ClipsGrid.ItemsSource = _clips;
        SessionsGrid.ItemsSource = _sessions;

        _draft = ConfigStore.Clone(engine.Config);
        LoadDraftIntoUi();
        LoadDevices();
        VersionText.Text = $"You have GameChanger v{Updater.CurrentVersion}.";
        StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled;

        foreach (var (_, _, line) in RecentLog.Lines) LogList.Items.Add(line);
        Log.Written += OnLogWritten;
        _engine.StateChanged += () => Dispatcher.BeginInvoke(() => { UpdateStatus(); RefreshSessions(); });
        _engine.ClipSaved += _ => Dispatcher.BeginInvoke(RefreshClips);

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += (_, _) => UpdateStatus();
        _statusTimer.Start();

        PreviewKeyDown += OnPreviewKeyDown;
        UpdateStatus();
        RefreshClips();
        RefreshSessions();
    }

    // ---------- window behaviour ----------

    public void ShowAndActivate()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void ShowTab(string name)
    {
        Tabs.SelectedItem = name switch
        {
            "games" => GamesTab,
            "settings" => SettingsTab,
            "clips" => ClipsTab,
            _ => Tabs.SelectedItem,
        };
    }

    public void CloseForReal()
    {
        _allowClose = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            HiddenToTray?.Invoke();
            return;
        }
        Log.Written -= OnLogWritten;
        _statusTimer.Stop();
        base.OnClosing(e);
    }

    private void OnLogWritten(string level, string message, string line) =>
        Dispatcher.BeginInvoke(() =>
        {
            LogList.Items.Add(line);
            while (LogList.Items.Count > 300) LogList.Items.RemoveAt(0);
            LogList.ScrollIntoView(LogList.Items[^1]);
        });

    // ---------- status ----------

    private void UpdateStatus()
    {
        if (_engine.IsRecording)
        {
            StatusDot.Fill = (Brush)FindResource("AccentBrush");
            StatusText.Text = $"Recording {_engine.RecordingName}";
            StatusDetail.Text = $"{_engine.RecordingTime:hh\\:mm\\:ss}";
            RecordButton.Content = "Stop";
            ClipButton.IsEnabled = true;
        }
        else
        {
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x9A, 0x9D, 0xA3));
            var games = _engine.Config.Games.Where(g => g.Enabled).Select(g => g.Name).ToList();
            StatusText.Text = games.Count > 0 ? "Waiting for a game" : "Idle";
            StatusDetail.Text = games.Count > 0
                ? $"Records automatically when {string.Join(", ", games)} starts"
                : "Add a game on the Games & apps tab, or click Record now";
            RecordButton.Content = "Record now";
            ClipButton.IsEnabled = false;
        }
        var clipSeconds = FirstClipSeconds();
        ClipButton.Content = $"Save clip ({FormatSeconds(clipSeconds)})";
    }

    private int FirstClipSeconds() =>
        _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Seconds ?? 30;

    private static string FormatSeconds(int s) => s >= 60 && s % 60 == 0 ? $"{s / 60} min" : $"{s}s";

    private async void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        RecordButton.IsEnabled = false;
        try
        {
            if (_engine.IsRecording) await _engine.StopManualAsync();
            else await _engine.StartManualAsync("Desktop");
        }
        finally
        {
            RecordButton.IsEnabled = true;
            UpdateStatus();
        }
    }

    private void ClipButton_Click(object sender, RoutedEventArgs e) => _engine.SaveClip(FirstClipSeconds());

    // ---------- clips ----------

    private void RefreshClips()
    {
        _clips.Clear();
        var folder = _engine.Config.ClipsFolder;
        if (Directory.Exists(folder))
        {
            foreach (var f in new DirectoryInfo(folder).GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTime))
            {
                _clips.Add(new ClipRow
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(f.Name),
                    Path = f.FullName,
                    Saved = f.LastWriteTime,
                    SizeText = $"{f.Length / 1024.0 / 1024:F0} MB",
                });
            }
        }
        ClipsEmpty.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private ClipRow? SelectedClip => ClipsGrid.SelectedItem as ClipRow;

    private void ClipOpen_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedClip is { } c) Shell.Open(c.Path);
    }

    private void ClipShow_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedClip is { } c) Shell.ShowInFolder(c.Path);
    }

    private void ClipCopy_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedClip is not { } c) return;
        Clipboard.SetText(c.Path);
        Log.Ok("Clip path copied.");
    }

    private void ClipDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedClip is not { } c) return;
        if (MessageBox.Show(this, $"Delete \"{c.Name}\"?", "Delete clip", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { File.Delete(c.Path); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't delete"); }
        RefreshClips();
    }

    private void OpenClipsFolder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_engine.Config.ClipsFolder);
        Shell.Open(_engine.Config.ClipsFolder);
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshClips();
        RefreshSessions();
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        if (Tabs.SelectedItem == ClipsTab) RefreshClips();
        else if (Tabs.SelectedItem == SessionsTab) RefreshSessions();
    }

    // ---------- sessions ----------

    private void RefreshSessions()
    {
        _sessions.Clear();
        var folder = _engine.Config.SessionsFolder;
        if (Directory.Exists(folder))
        {
            foreach (var dir in new DirectoryInfo(folder).GetDirectories().OrderByDescending(d => d.CreationTime))
            {
                try { _sessions.Add(ReadSession(dir)); }
                catch { /* unreadable folder */ }
            }
        }
        var days = _engine.Config.RetentionDays;
        SessionsHint.Text = days > 0
            ? $"Full recordings. Each is deleted {days} days after it was recorded unless you mark it Keep. Clips are never deleted."
            : "Full recordings. Automatic deletion is off (Settings).";
    }

    private SessionRow ReadSession(DirectoryInfo dir)
    {
        var files = dir.GetFiles();
        long bytes = files.Sum(f => f.Length);
        string game = dir.Name;
        DateTime started = dir.CreationTime;

        var info = System.IO.Path.Combine(dir.FullName, "session.json");
        if (File.Exists(info))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(info));
            if (doc.RootElement.TryGetProperty("game", out var g)) game = g.GetString() ?? game;
            if (doc.RootElement.TryGetProperty("startedAt", out var s) && s.TryGetDateTime(out var dt)) started = dt;
        }

        double seconds = 0;
        if (_engine.ActiveFolder != null && string.Equals(_engine.ActiveFolder, dir.FullName, StringComparison.OrdinalIgnoreCase))
            seconds = _engine.RecordingTime.TotalSeconds;
        else
        {
            var segs = SegmentList.Load(dir.FullName);
            seconds = segs.Select(x => x.End ?? x.Start).DefaultIfEmpty(0).Max();
        }

        return new SessionRow
        {
            Game = game,
            Folder = dir.FullName,
            Started = started,
            LengthText = TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss"),
            SizeText = bytes > 1024L * 1024 * 1024 ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB" : $"{bytes / 1024.0 / 1024:F0} MB",
            Keep = File.Exists(System.IO.Path.Combine(dir.FullName, "keep")),
        };
    }

    private SessionRow? SelectedSession => SessionsGrid.SelectedItem as SessionRow;

    private void SessionOpen_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSession is { } s) Shell.Open(s.Folder);
    }

    private void SessionKeep_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSession is not { } s) return;
        var keep = System.IO.Path.Combine(s.Folder, "keep");
        try
        {
            if (File.Exists(keep)) File.Delete(keep);
            else File.WriteAllText(keep, "This session is kept: automatic deletion skips it.");
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't change"); }
        RefreshSessions();
    }

    private void SessionDelete_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedSession is not { } s) return;
        if (string.Equals(_engine.ActiveFolder, s.Folder, StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "This session is still recording.", "Delete session");
            return;
        }
        if (MessageBox.Show(this, $"Delete the {s.Game} session from {s.Started:g} ({s.SizeText})? Clips made from it are kept.",
                "Delete session", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try { Directory.Delete(s.Folder, recursive: true); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't delete"); }
        RefreshSessions();
    }

    // ---------- games ----------

    private void AddRunningApp_Click(object sender, RoutedEventArgs e)
    {
        var picker = new AppPickerWindow { Owner = this };
        if (picker.ShowDialog() == true && picker.Result is { } game) AddGame(game);
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the game or app to record",
            Filter = "Programs (*.exe)|*.exe",
        };
        if (dlg.ShowDialog(this) != true) return;

        var process = System.IO.Path.GetFileNameWithoutExtension(dlg.FileName);
        string name = process;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(dlg.FileName);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) name = info.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(info.ProductName)) name = info.ProductName.Trim();
        }
        catch { /* no version info */ }
        AddGame(new GameConfig { Name = name, Process = process, Enabled = true });
    }

    private void AddGame(GameConfig game)
    {
        if (_games.Any(g => g.Process.Equals(game.Process, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"{game.Name} is already in the list.", "Add game");
            return;
        }
        _games.Add(game);
        GamesGrid.SelectedItem = game;
        UpdateGamesEmpty();
        MarkDirty();
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if (GamesGrid.SelectedItem is GameConfig g)
        {
            _games.Remove(g);
            UpdateGamesEmpty();
            MarkDirty();
        }
    }

    private void UpdateGamesEmpty() =>
        GamesEmpty.Visibility = _games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    // ---------- audio ----------

    private void LoadDevices()
    {
        DeviceNames.Clear();
        try
        {
            using var en = new MMDeviceEnumerator();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) DeviceNames.Add(d.FriendlyName);
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)) DeviceNames.Add(d.FriendlyName);
        }
        catch (Exception ex)
        {
            Log.Warn($"Couldn't list audio devices: {ex.Message}");
        }
    }

    private void AddTrack_Click(object sender, RoutedEventArgs e)
    {
        var t = new AudioTrackConfig { Name = $"Track {_tracks.Count + 1}", Mode = "loopback", Enabled = true };
        _tracks.Add(t);
        AudioGrid.SelectedItem = t;
        MarkDirty();
    }

    private void RemoveTrack_Click(object sender, RoutedEventArgs e)
    {
        if (AudioGrid.SelectedItem is AudioTrackConfig t)
        {
            _tracks.Remove(t);
            MarkDirty();
        }
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e) => LoadDevices();

    // ---------- hotkeys ----------

    private void AddHotkey_Click(object sender, RoutedEventArgs e)
    {
        var h = new HotkeyConfig { Keys = "", Action = "clip", Seconds = 60 };
        _hotkeys.Add(h);
        HotkeysGrid.SelectedItem = h;
        StartCapture();
        MarkDirty();
    }

    private void RemoveHotkey_Click(object sender, RoutedEventArgs e)
    {
        if (HotkeysGrid.SelectedItem is HotkeyConfig h)
        {
            _hotkeys.Remove(h);
            MarkDirty();
        }
    }

    private void CaptureKeys_Click(object sender, RoutedEventArgs e)
    {
        if (HotkeysGrid.SelectedItem is not HotkeyConfig)
        {
            CaptureHint.Text = "Select a hotkey row first.";
            return;
        }
        StartCapture();
    }

    private void StartCapture()
    {
        _capturing = true;
        CaptureHint.Text = "Press the key combination now (Esc to cancel)...";
        Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_capturing) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _capturing = false;
            CaptureHint.Text = "";
            return;
        }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
            return; // wait for the main key

        var parts = new List<string>();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        var combo = string.Join("+", parts);

        if (!GlobalHotkeys.TryParse(combo, out _, out _))
        {
            CaptureHint.Text = $"{combo} can't be used. Try F1-F24, letters, numbers or numpad keys with Ctrl/Alt/Shift.";
            return;
        }
        if (HotkeysGrid.SelectedItem is HotkeyConfig h)
        {
            h.Keys = combo;
            HotkeysGrid.Items.Refresh();
            MarkDirty();
        }
        _capturing = false;
        CaptureHint.Text = $"Set to {combo}. Click Save to apply.";
    }

    private static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => $"NumPad{key - Key.NumPad0}",
        Key.Snapshot => "PrintScreen",
        Key.Scroll => "ScrollLock",
        Key.Prior => "PageUp",
        Key.Next => "PageDown",
        _ => key.ToString(),
    };

    // ---------- settings ----------

    private void LoadDraftIntoUi()
    {
        _games = new ObservableCollection<GameConfig>(_draft.Games);
        _tracks = new ObservableCollection<AudioTrackConfig>(_draft.AudioTracks);
        _hotkeys = new ObservableCollection<HotkeyConfig>(_draft.Hotkeys);
        GamesGrid.ItemsSource = _games;
        AudioGrid.ItemsSource = _tracks;
        HotkeysGrid.ItemsSource = _hotkeys;
        UpdateGamesEmpty();

        FolderBox.Text = _draft.RecordingsFolder;

        MonitorBox.Items.Clear();
        var screens = System.Windows.Forms.Screen.AllScreens;
        for (int i = 0; i < Math.Max(screens.Length, _draft.Video.MonitorIndex + 1); i++)
        {
            var label = i < screens.Length
                ? $"Monitor {i + 1}{(screens[i].Primary ? " (main)" : "")}  {screens[i].Bounds.Width}x{screens[i].Bounds.Height}"
                : $"Monitor {i + 1}";
            MonitorBox.Items.Add(label);
        }
        MonitorBox.SelectedIndex = _draft.Video.MonitorIndex;

        FpsBox.ItemsSource = new[] { "30", "60", "120", "144" };
        FpsBox.Text = _draft.Video.Framerate.ToString(CultureInfo.InvariantCulture);
        EncoderBox.ItemsSource = new[] { "hevc_nvenc", "h264_nvenc", "av1_nvenc" };
        EncoderBox.Text = _draft.Video.Encoder;
        BitrateBox.Text = _draft.Video.BitrateKbps.ToString(CultureInfo.InvariantCulture);
        RetentionBox.Text = _draft.RetentionDays.ToString(CultureInfo.InvariantCulture);
        GraceBox.Text = _draft.GameExitGraceSeconds.ToString(CultureInfo.InvariantCulture);
        BeepBox.IsChecked = _draft.BeepOnClip;
        CheckUpdatesBox.IsChecked = _draft.Updates.CheckOnStartup;
        PrereleaseBox.IsChecked = _draft.Updates.IncludePrereleases;
        SaveHint.Text = "Changes to games, audio, hotkeys and settings apply when you click Save.";
    }

    private bool ReadUiIntoDraft(out string error)
    {
        error = "";
        GamesGrid.CommitEdit(DataGridEditingUnit.Row, true);
        AudioGrid.CommitEdit(DataGridEditingUnit.Row, true);
        HotkeysGrid.CommitEdit(DataGridEditingUnit.Row, true);

        if (!int.TryParse(FpsBox.Text, out var fps) || fps is < 10 or > 240) { error = "Frame rate must be a number from 10 to 240."; return false; }
        if (!int.TryParse(BitrateBox.Text, out var kbps) || kbps is < 1000 or > 200000) { error = "Bitrate must be between 1000 and 200000 kbps."; return false; }
        if (!int.TryParse(RetentionBox.Text, out var days) || days < 0) { error = "Days must be 0 or more."; return false; }
        if (!int.TryParse(GraceBox.Text, out var grace) || grace < 0) { error = "Seconds must be 0 or more."; return false; }
        if (string.IsNullOrWhiteSpace(FolderBox.Text)) { error = "Choose a folder for recordings."; return false; }
        foreach (var h in _hotkeys)
        {
            if (!GlobalHotkeys.TryParse(h.Keys, out _, out _)) { error = $"Hotkey \"{h.Keys}\" isn't valid. Select it and click Set keys."; return false; }
            if (h.Action == "clip" && h.Seconds is < 5 or > 3600) { error = "Clip length must be between 5 and 3600 seconds."; return false; }
        }
        foreach (var g in _games)
        {
            if (string.IsNullOrWhiteSpace(g.Process)) { error = $"\"{g.Name}\" needs a process name."; return false; }
        }

        _draft.Games = _games.ToList();
        _draft.AudioTracks = _tracks.ToList();
        _draft.Hotkeys = _hotkeys.ToList();
        _draft.RecordingsFolder = FolderBox.Text.Trim();
        _draft.Video.MonitorIndex = Math.Max(0, MonitorBox.SelectedIndex);
        _draft.Video.Framerate = fps;
        _draft.Video.Encoder = EncoderBox.Text.Trim();
        _draft.Video.BitrateKbps = kbps;
        _draft.RetentionDays = days;
        _draft.GameExitGraceSeconds = grace;
        _draft.BeepOnClip = BeepBox.IsChecked == true;
        _draft.Updates.CheckOnStartup = CheckUpdatesBox.IsChecked == true;
        _draft.Updates.IncludePrereleases = PrereleaseBox.IsChecked == true;
        return true;
    }

    private void MarkDirty() => SaveHint.Text = "You have unsaved changes.";

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ReadUiIntoDraft(out var error))
        {
            MessageBox.Show(this, error, "Can't save yet", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            await _engine.ApplyConfigAsync(_draft);
            _draft = ConfigStore.Clone(_engine.Config);
            LoadDraftIntoUi();
            SaveHint.Text = _engine.IsRecording
                ? "Saved. Video and audio changes apply from the next recording."
                : "Saved.";
            UpdateStatus();
            RefreshClips();
            RefreshSessions();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Couldn't save settings", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        _draft = ConfigStore.Clone(_engine.Config);
        LoadDraftIntoUi();
    }

    private void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where should recordings be saved?" };
        var current = Environment.ExpandEnvironmentVariables(FolderBox.Text);
        if (Directory.Exists(current)) dlg.InitialDirectory = current;
        if (dlg.ShowDialog(this) == true)
        {
            FolderBox.Text = dlg.FolderName;
            MarkDirty();
        }
    }

    private void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        try { StartupRegistration.Set(StartWithWindowsBox.IsChecked == true); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Couldn't change startup setting");
            StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled;
        }
    }

    // ---------- updates ----------

    public void ShowUpdateAvailable(ReleaseInfo release)
    {
        _availableUpdate = release;
        UpdateBannerText.Text = $"GameChanger v{release.Version} is available (you have v{Updater.CurrentVersion}).";
        UpdateBanner.Visibility = Visibility.Visible;
        InstallUpdateButton.IsEnabled = true;
        UpdateStatusText.Text = $"v{release.Version} is available.";
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        UpdateStatusText.Text = "Checking...";
        try
        {
            using var updater = new Updater(_engine.Config.Updates);
            var latest = await updater.GetLatestAsync();
            if (latest != null && latest.Version > Updater.CurrentVersion) ShowUpdateAvailable(latest);
            else UpdateStatusText.Text = $"You're on the latest version (v{Updater.CurrentVersion}).";
        }
        catch (Exception ex)
        {
            UpdateStatusText.Text = $"Couldn't check: {ex.Message}";
        }
    }

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate is null) return;
        if (_engine.IsRecording)
        {
            MessageBox.Show(this, "Stop recording before updating.", "Update");
            return;
        }
        UpdateStatusText.Text = $"Downloading v{_availableUpdate.Version}...";
        UpdateBannerText.Text = UpdateStatusText.Text;
        using var updater = new Updater(_engine.Config.Updates);
        var ok = await updater.InstallAsync(_availableUpdate, force: false);
        if (!ok)
        {
            UpdateStatusText.Text = "Update failed. See the log below for details.";
            UpdateBannerText.Text = UpdateStatusText.Text;
            return;
        }
        UpdateBanner.Visibility = Visibility.Collapsed;
        UpdateStatusText.Text = $"Updated to v{_availableUpdate.Version}. Restart GameChanger to use it.";
        AskRestart($"Updated to v{_availableUpdate.Version}.");
    }

    private void RevertUpdate_Click(object sender, RoutedEventArgs e)
    {
        var backups = Updater.LocalBackups();
        if (backups.Count == 0)
        {
            MessageBox.Show(this, "There's no previous version saved on this PC yet. One is saved each time you update.", "Go back");
            return;
        }
        if (_engine.IsRecording)
        {
            MessageBox.Show(this, "Stop recording first.", "Go back");
            return;
        }
        if (MessageBox.Show(this, $"Go back to v{backups[0].Version}? (You can switch again later.)", "Go back to previous version",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        using var updater = new Updater(_engine.Config.Updates);
        if (updater.Revert(null, force: false)) AskRestart($"Switched to v{backups[0].Version}.");
        else UpdateStatusText.Text = "Couldn't switch versions. See the log below.";
    }

    private void AskRestart(string what)
    {
        if (MessageBox.Show(this, $"{what} Restart GameChanger now?", "GameChanger", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            RestartRequested?.Invoke();
    }
}

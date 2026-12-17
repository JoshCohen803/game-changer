using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameChanger.Config;
using GameChanger.Core;
using GameChanger.Input;
using GameChanger.Recording;
using GameChanger.Update;
using GameChanger.Util;
using NAudio.CoreAudioApi;

namespace GameChanger.Ui;

public sealed class ClipRow : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private string _durationText = "";

    public string Path { get; init; } = "";
    public string Title { get; init; } = "";
    public DateTime Saved { get; init; }
    public long Bytes { get; init; }

    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set { _thumbnail = value; Changed(); }
    }

    public string DurationText
    {
        get => _durationText;
        set { _durationText = value; Changed(); }
    }

    public string Subtitle => $"{Saved:MMM d, h:mm tt}  ·  {Bytes / 1024.0 / 1024:F0} MB";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>"2026-11-28_19-41-12_FiveM_300s" -> "FiveM"</summary>
    public static string TitleFrom(string fileName)
    {
        if (fileName.EndsWith("_overlay", StringComparison.OrdinalIgnoreCase))
            return TitleFrom(fileName[..^"_overlay".Length]) + "  ·  with overlays";
        var parts = fileName.Split('_');
        if (parts.Length >= 4) return string.Join(' ', parts[2..^1]);
        return fileName;
    }
}

public sealed class SessionRow
{
    public string Game { get; init; } = "";
    public string Folder { get; init; } = "";
    public DateTime Started { get; init; }
    public string LengthText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public bool Keep { get; init; }
    public string StartedText => $"{Started:dddd, MMM d  ·  h:mm tt}";
}

public partial class MainWindow : Window
{
    private readonly Engine _engine;
    private readonly DispatcherTimer _timer;
    private AppConfig _draft;
    private ReleaseInfo? _availableUpdate;
    private HotkeyConfig? _capturingFor;
    private bool _allowClose;
    private bool _sampleMode;

    public ObservableCollection<string> DeviceNames { get; } = new();
    private readonly ObservableCollection<ClipRow> _clips = new();
    private readonly ObservableCollection<SessionRow> _sessions = new();
    private ObservableCollection<GameConfig> _games = new();
    private ObservableCollection<AudioTrackConfig> _tracks = new();
    private ObservableCollection<HotkeyConfig> _hotkeys = new();

    public event Action? HiddenToTray;
    public event Action? RestartRequested;

    public MainWindow(Engine engine)
    {
        InitializeComponent();
        _engine = engine;
        DataContext = this;

        ClipsList.ItemsSource = _clips;
        SessionsList.ItemsSource = _sessions;

        _draft = ConfigStore.Clone(engine.Config);
        InitScenes();
        InitEditor();
        InitLive();
        LoadDraftIntoUi();
        LoadDevices();
        VersionLabel.Text = $"v{Updater.CurrentVersion}";
        VersionText.Text = $"You have GameChanger v{Updater.CurrentVersion}";
        StartWithWindowsBox.IsChecked = StartupRegistration.IsEnabled;

        foreach (var (_, _, line) in RecentLog.Lines) LogList.Items.Add(line);
        Log.Written += OnLogWritten;
        _engine.StateChanged += () => Dispatcher.BeginInvoke(() => { UpdateStatus(); RefreshSessions(); });
        _engine.ClipSaved += _ => Dispatcher.BeginInvoke(RefreshClips);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            UpdateStatus();
            UpdateSaveBar();
        };
        _timer.Start();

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

    public void ShowTab(string tag)
    {
        foreach (ListBoxItem item in Nav.Items)
        {
            if ((string)item.Tag == tag)
            {
                Nav.SelectedItem = item;
                return;
            }
        }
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
            if (_player?.IsPlaying == true) { _player.Pause(); UpdatePlayIcon(); }
            Hide();
            HiddenToTray?.Invoke();
            return;
        }
        Log.Written -= OnLogWritten;
        _timer.Stop();
        CloseEditorMedia();
        _live.Dispose();
        base.OnClosing(e);
    }

    private void OnLogWritten(string level, string message, string line) =>
        Dispatcher.BeginInvoke(() =>
        {
            LogList.Items.Add(line);
            while (LogList.Items.Count > 300) LogList.Items.RemoveAt(0);
            LogList.ScrollIntoView(LogList.Items[^1]);
        });

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not ListBoxItem item || ClipsPage is null) return;
        var tag = (string)item.Tag;
        LivePage.Visibility = tag == "live" ? Visibility.Visible : Visibility.Collapsed;
        ClipsPage.Visibility = tag == "clips" ? Visibility.Visible : Visibility.Collapsed;
        SessionsPage.Visibility = tag == "sessions" ? Visibility.Visible : Visibility.Collapsed;
        ScenesPage.Visibility = tag == "scenes" ? Visibility.Visible : Visibility.Collapsed;
        EditorPage.Visibility = tag == "editor" ? Visibility.Visible : Visibility.Collapsed;
        if (tag != "editor" && _player?.IsPlaying == true)
        {
            _player.Pause();
            UpdatePlayIcon();
        }
        GamesPage.Visibility = tag == "games" ? Visibility.Visible : Visibility.Collapsed;
        AudioPage.Visibility = tag == "audio" ? Visibility.Visible : Visibility.Collapsed;
        HotkeysPage.Visibility = tag == "hotkeys" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
        if (tag == "settings") RefreshStorage();
        ActivityPage.Visibility = tag == "activity" ? Visibility.Visible : Visibility.Collapsed;

        UpdatePreviewRunning();
        if (_sampleMode) return;
        if (tag == "clips") RefreshClips();
        else if (tag == "sessions") RefreshSessions();
    }

    // ---------- status ----------

    private void UpdateStatus()
    {
        if (_sampleMode) return;
        if (_engine.IsRecording)
        {
            StatusDot.Fill = (Brush)FindResource("RecordBrush");
            StatusText.Text = $"Recording {_engine.RecordingName}";
            StatusTimer.Text = $"{_engine.RecordingTime:hh\\:mm\\:ss}";
            StatusTimer.Visibility = Visibility.Visible;
            StatusDetail.Text = "Press your clip hotkey to save the last moments.";
            SetRecordButton(recording: true);
            ClipButton.IsEnabled = true;
        }
        else
        {
            StatusDot.Fill = (Brush)FindResource("IdleBrush");
            StatusTimer.Visibility = Visibility.Collapsed;
            var games = _engine.Config.Games.Where(g => g.Enabled).Select(g => g.Name).ToList();
            StatusText.Text = _engine.WaitingFor != null ? "Starting..." : games.Count > 0 ? "Ready" : "Not watching any games";
            StatusDetail.Text = _engine.WaitingFor != null
                ? $"{_engine.WaitingFor} Record now starts right away."
                : games.Count > 0
                    ? $"Starts recording when {JoinNames(games)} opens."
                    : "Add a game in Games & apps, or click Record now.";
            SetRecordButton(recording: false);
            ClipButton.IsEnabled = false;
        }
        ClipButtonText.Text = $"Save clip ({FormatSeconds(FirstClipSeconds())})";
        ShowActiveScene(_engine.Config.ActiveScene);
    }

    private void ShowActiveScene(string scene)
    {
        ActiveScenePanel.Visibility = string.IsNullOrEmpty(scene) ? Visibility.Collapsed : Visibility.Visible;
        ActiveSceneText.Text = $"Scene: {scene}";
    }

    /// <summary>Record = accent button; while recording it becomes a neutral Stop button with a red icon.</summary>
    private void SetRecordButton(bool recording)
    {
        if (recording)
        {
            RecordButton.ClearValue(StyleProperty);
            RecordButtonText.Text = "Stop recording";
            RecordButtonIcon.Text = "\uE71A";
            RecordButtonIcon.Foreground = (Brush)FindResource("RecordBrush");
        }
        else
        {
            RecordButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
            RecordButtonText.Text = "Record now";
            RecordButtonIcon.Text = "\uE7C8";
            RecordButtonIcon.ClearValue(TextBlock.ForegroundProperty);
        }
    }

    private static string JoinNames(List<string> names) => names.Count switch
    {
        1 => names[0],
        2 => $"{names[0]} or {names[1]}",
        _ => $"{names[0]}, {names[1]} or {names.Count - 2} more",
    };

    private int FirstClipSeconds() =>
        _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Seconds ?? 30;

    private static string FormatSeconds(int s) => s >= 60 && s % 60 == 0 ? $"last {s / 60} min" : $"last {s}s";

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
        if (_sampleMode) return;
        var selected = (ClipsList.SelectedItem as ClipRow)?.Path;
        _clips.Clear();
        var folder = _engine.Config.ClipsFolder;
        if (Directory.Exists(folder))
        {
            foreach (var f in new DirectoryInfo(folder).GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTime))
            {
                var row = new ClipRow
                {
                    Path = f.FullName,
                    Title = ClipRow.TitleFrom(Path.GetFileNameWithoutExtension(f.Name)),
                    Saved = f.LastWriteTime,
                    Bytes = f.Length,
                };
                _clips.Add(row);
                _ = LoadThumbnailAsync(row);
            }
        }
        ClipsList.SelectedItem = _clips.FirstOrDefault(c => c.Path == selected);
        UpdateClipsHeader();
    }

    private void UpdateClipsHeader()
    {
        ClipsEmpty.Visibility = _clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var total = _clips.Sum(c => c.Bytes) / 1024.0 / 1024 / 1024;
        ClipCountText.Text = _clips.Count == 0
            ? "Your saved moments show up here."
            : $"{_clips.Count} clip{(_clips.Count == 1 ? "" : "s")}  ·  {total:F1} GB  ·  Double-click to play, right-click for more";
        var key = _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Keys;
        ClipsEmptyHint.Text = key is null
            ? "While recording, click Save clip."
            : $"While recording, press {key} or click Save clip.";
    }

    private async Task LoadThumbnailAsync(ClipRow row)
    {
        var info = await Task.Run(() => Thumbnails.GetAsync(row.Path, _engine.FfmpegPath));
        if (info.Seconds is { } s) row.DurationText = TimeSpan.FromSeconds(s).ToString(s >= 3600 ? @"h\:mm\:ss" : @"m\:ss");
        if (info.ImagePath is null) return;
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad; // don't keep the file locked
            img.DecodePixelWidth = 544;
            img.UriSource = new Uri(info.ImagePath);
            img.EndInit();
            img.Freeze();
            row.Thumbnail = img;
        }
        catch { /* bad image: keep the placeholder */ }
    }

    private static ClipRow? RowFrom(object sender) => (sender as FrameworkElement)?.DataContext as ClipRow;

    private void ClipsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ClipsList.SelectedItem is ClipRow c) Shell.Open(c.Path);
    }

    private void ClipPlay_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is { } c) Shell.Open(c.Path);
    }

    private void ClipShow_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is { } c) Shell.ShowInFolder(c.Path);
    }

    private void ClipCopy_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is not { } c) return;
        Clipboard.SetText(c.Path);
        Log.Ok("Clip path copied.");
    }

    private void ClipDelete_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is not { } c) return;
        if (MessageBox.Show(this, $"Delete \"{Path.GetFileName(c.Path)}\"?", "Delete clip", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            File.Delete(c.Path);
            Thumbnails.Delete(c.Path);
            try { File.Delete(ClipInfo.PathFor(c.Path)); } catch { /* none */ }
            _clips.Remove(c);
            UpdateClipsHeader();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Couldn't delete"); }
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

    // ---------- sessions ----------

    private void RefreshSessions()
    {
        if (_sampleMode) return;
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
        SessionsEmpty.Visibility = _sessions.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var days = _engine.Config.RetentionDays;
        SessionsHint.Text = days > 0
            ? $"Full recordings of every session. Each is deleted after {days} days unless you tick Keep. Clips are never deleted."
            : "Full recordings of every session. Automatic deletion is off.";
    }

    private SessionRow ReadSession(DirectoryInfo dir)
    {
        long bytes = dir.GetFiles().Sum(f => f.Length);
        string game = dir.Name;
        DateTime started = dir.CreationTime;

        var info = Path.Combine(dir.FullName, "session.json");
        if (File.Exists(info))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(info));
            if (doc.RootElement.TryGetProperty("game", out var g)) game = g.GetString() ?? game;
            if (doc.RootElement.TryGetProperty("startedAt", out var s) && s.TryGetDateTime(out var dt)) started = dt;
        }

        double seconds;
        if (_engine.ActiveFolder != null && string.Equals(_engine.ActiveFolder, dir.FullName, StringComparison.OrdinalIgnoreCase))
            seconds = _engine.RecordingTime.TotalSeconds;
        else
            seconds = SegmentList.Load(dir.FullName).Select(x => x.End ?? x.Start).DefaultIfEmpty(0).Max();

        return new SessionRow
        {
            Game = game,
            Folder = dir.FullName,
            Started = started,
            LengthText = TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss"),
            SizeText = SizeText(bytes),
            Keep = File.Exists(Path.Combine(dir.FullName, "keep")),
        };
    }

    private static string SizeText(long bytes) =>
        bytes > 1024L * 1024 * 1024 ? $"{bytes / 1024.0 / 1024 / 1024:F1} GB" : $"{bytes / 1024.0 / 1024:F0} MB";

    private static SessionRow? SessionFrom(object sender) => (sender as FrameworkElement)?.DataContext as SessionRow;

    private void SessionOpen_Click(object sender, RoutedEventArgs e)
    {
        if (SessionFrom(sender) is { } s) Shell.Open(s.Folder);
    }

    private void SessionKeep_Click(object sender, RoutedEventArgs e)
    {
        if (SessionFrom(sender) is not { } s) return;
        var keep = Path.Combine(s.Folder, "keep");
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
        if (SessionFrom(sender) is not { } s) return;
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

        var process = Path.GetFileNameWithoutExtension(dlg.FileName);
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
        UpdateGamesEmpty();
    }

    private void RemoveGame_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GameConfig g)
        {
            _games.Remove(g);
            UpdateGamesEmpty();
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

    private void AddTrack_Click(object sender, RoutedEventArgs e) =>
        _tracks.Add(new AudioTrackConfig { Name = $"Track {_tracks.Count + 1}", Mode = "loopback", Enabled = true });

    private void RemoveTrack_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AudioTrackConfig t) _tracks.Remove(t);
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e) => LoadDevices();

    // ---------- hotkeys ----------

    private void AddHotkey_Click(object sender, RoutedEventArgs e)
    {
        var h = new HotkeyConfig { Keys = "Click to set", Action = "clip", Seconds = 60 };
        _hotkeys.Add(h);
        StartCapture(h);
    }

    private void RemoveHotkey_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HotkeyConfig h) _hotkeys.Remove(h);
    }

    private void SetKeys_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is HotkeyConfig h) StartCapture(h);
    }

    private void StartCapture(HotkeyConfig h)
    {
        _capturingFor = h;
        CaptureHint.Text = "Press the key combination now (Esc to cancel)...";
        Focus();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturingFor is null) return;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            _capturingFor = null;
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
        _capturingFor.Keys = combo;
        _capturingFor = null;
        CaptureHint.Text = $"Set to {combo}.";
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

    // ---------- settings: load, detect changes, save ----------

    private void LoadDraftIntoUi()
    {
        _games = new ObservableCollection<GameConfig>(_draft.Games);
        _tracks = new ObservableCollection<AudioTrackConfig>(_draft.AudioTracks);
        _hotkeys = new ObservableCollection<HotkeyConfig>(_draft.Hotkeys);
        GamesList.ItemsSource = _games;
        AudioList.ItemsSource = _tracks;
        LoadPttSwitches();
        HotkeysList.ItemsSource = _hotkeys;
        UpdateGamesEmpty();
        LoadScenesFromDraft();

        FolderBox.Text = _draft.RecordingsFolder;

        MonitorBox.Items.Clear();
        var screens = System.Windows.Forms.Screen.AllScreens;
        for (int i = 0; i < Math.Max(screens.Length, _draft.Video.MonitorIndex + 1); i++)
        {
            var label = i < screens.Length
                ? $"Display {i + 1}{(screens[i].Primary ? " (main)" : "")}  ·  {screens[i].Bounds.Width} x {screens[i].Bounds.Height}"
                : $"Display {i + 1}";
            MonitorBox.Items.Add(label);
        }
        MonitorBox.SelectedIndex = _draft.Video.MonitorIndex;
        CaptureBox.SelectedValue = _draft.Video.Capture is "display" or "window" ? _draft.Video.Capture : "game";
        LoadWindows(_draft.Video.CaptureProcess);

        FpsBox.ItemsSource = new[] { "30", "60", "120", "144" };
        FpsBox.Text = _draft.Video.Framerate.ToString(CultureInfo.InvariantCulture);
        EncoderBox.SelectedValue = _draft.Video.Encoder;
        if (EncoderBox.SelectedValue is null) EncoderBox.SelectedIndex = 0;
        BitrateBox.Text = _draft.Video.BitrateKbps.ToString(CultureInfo.InvariantCulture);
        RetentionBox.Text = _draft.RetentionDays.ToString(CultureInfo.InvariantCulture);
        GraceBox.Text = _draft.GameExitGraceSeconds.ToString(CultureInfo.InvariantCulture);
        MinFreeBox.Text = _draft.MinFreeGb.ToString(CultureInfo.InvariantCulture);
        BeepBox.IsChecked = _draft.BeepOnClip;
        CheckUpdatesBox.IsChecked = _draft.Updates.CheckOnStartup;
        PrereleaseBox.IsChecked = _draft.Updates.IncludePrereleases;
        SaveBar.Visibility = Visibility.Collapsed;
    }

    /// <summary>A comparable picture of the editable settings, from the UI or from the saved config.</summary>
    private string Snapshot(bool fromUi)
    {
        object data = fromUi
            ? new
            {
                games = _games, tracks = _tracks, hotkeys = _hotkeys, scenes = _scenes,
                folder = FolderBox.Text.Trim(), monitor = Math.Max(0, MonitorBox.SelectedIndex), capture = CaptureBox.SelectedValue as string ?? "game", window = WindowBox.SelectedValue as string ?? "", fps = FpsBox.Text.Trim(),
                encoder = EncoderBox.SelectedValue as string ?? "", bitrate = BitrateBox.Text.Trim(),
                retention = RetentionBox.Text.Trim(), grace = GraceBox.Text.Trim(), minfree = MinFreeBox.Text.Trim(), beep = BeepBox.IsChecked == true,
                check = CheckUpdatesBox.IsChecked == true, pre = PrereleaseBox.IsChecked == true,
            }
            : new
            {
                games = (IEnumerable<GameConfig>)_engine.Config.Games, tracks = (IEnumerable<AudioTrackConfig>)_engine.Config.AudioTracks,
                hotkeys = (IEnumerable<HotkeyConfig>)_engine.Config.Hotkeys, scenes = (IEnumerable<SceneConfig>)_engine.Config.Scenes,
                folder = _engine.Config.RecordingsFolder, monitor = _engine.Config.Video.MonitorIndex,
                capture = _engine.Config.Video.Capture is "display" or "window" ? _engine.Config.Video.Capture : "game",
                window = _engine.Config.Video.CaptureProcess,
                fps = _engine.Config.Video.Framerate.ToString(CultureInfo.InvariantCulture),
                encoder = _engine.Config.Video.Encoder, bitrate = _engine.Config.Video.BitrateKbps.ToString(CultureInfo.InvariantCulture),
                retention = _engine.Config.RetentionDays.ToString(CultureInfo.InvariantCulture),
                grace = _engine.Config.GameExitGraceSeconds.ToString(CultureInfo.InvariantCulture),
                minfree = _engine.Config.MinFreeGb.ToString(CultureInfo.InvariantCulture), beep = _engine.Config.BeepOnClip,
                check = _engine.Config.Updates.CheckOnStartup, pre = _engine.Config.Updates.IncludePrereleases,
            };
        return JsonSerializer.Serialize(data, AppConfig.JsonOptions);
    }

    private void UpdateSaveBar()
    {
        if (_sampleMode) return;
        var dirty = Snapshot(fromUi: true) != Snapshot(fromUi: false);
        SaveBar.Visibility = dirty ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool ReadUiIntoDraft(out string error)
    {
        error = "";
        if (!int.TryParse(FpsBox.Text, out var fps) || fps is < 10 or > 240) { error = "Frame rate must be a number from 10 to 240."; return false; }
        if (!int.TryParse(BitrateBox.Text, out var kbps) || kbps is < 1000 or > 200000) { error = "Bitrate must be between 1000 and 200000 kbps."; return false; }
        if (!int.TryParse(RetentionBox.Text, out var days) || days < 0) { error = "Days must be 0 or more."; return false; }
        if (!int.TryParse(GraceBox.Text, out var grace) || grace < 0) { error = "Seconds must be 0 or more."; return false; }
        if (CaptureBox.SelectedValue as string == "window" && WindowBox.SelectedValue is not string { Length: > 0 }) { error = "Pick the window to record."; return false; }
        if (!int.TryParse(MinFreeBox.Text, out var minFree) || minFree < 0) { error = "Free space must be 0 GB or more."; return false; }
        if (string.IsNullOrWhiteSpace(FolderBox.Text)) { error = "Choose a folder for recordings."; return false; }
        foreach (var h in _hotkeys)
        {
            if (!GlobalHotkeys.TryParse(h.Keys, out _, out _)) { error = $"Hotkey \"{h.Keys}\" isn't set. Click it on the Hotkeys page and press the keys."; return false; }
            if (h.Action == "clip" && h.Seconds is < 5 or > 3600) { error = "Clip length must be between 5 and 3600 seconds."; return false; }
        }
        foreach (var g in _games)
        {
            if (string.IsNullOrWhiteSpace(g.Process)) { error = $"\"{g.Name}\" needs a process name."; return false; }
        }
        if (_scenes.Any(sc => string.IsNullOrWhiteSpace(sc.Name))) { error = "Every scene needs a name."; return false; }
        var dup = _scenes.GroupBy(sc => sc.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) { error = $"Two scenes are called \"{dup.Key}\". Give each a different name."; return false; }
        foreach (var h in _hotkeys.Where(h => h.Action == "scene"))
        {
            if (!_scenes.Any(sc => sc.Name == h.Scene)) { error = $"Hotkey {h.Keys} switches to a scene that doesn't exist. Pick one on the Hotkeys page."; return false; }
        }

        _draft.Games = _games.ToList();
        _draft.AudioTracks = _tracks.ToList();
        _draft.Hotkeys = _hotkeys.ToList();
        _draft.Scenes = _scenes.ToList();
        _draft.RecordingsFolder = FolderBox.Text.Trim();
        _draft.Video.MonitorIndex = Math.Max(0, MonitorBox.SelectedIndex);
        _draft.Video.Capture = CaptureBox.SelectedValue as string ?? "game";
        _draft.Video.CaptureProcess = WindowBox.SelectedValue as string ?? "";
        _draft.Video.Framerate = fps;
        _draft.Video.Encoder = EncoderBox.SelectedValue as string ?? "hevc_nvenc";
        _draft.Video.BitrateKbps = kbps;
        _draft.RetentionDays = days;
        _draft.GameExitGraceSeconds = grace;
        _draft.MinFreeGb = minFree;
        _draft.BeepOnClip = BeepBox.IsChecked == true;
        _draft.Updates.CheckOnStartup = CheckUpdatesBox.IsChecked == true;
        _draft.Updates.IncludePrereleases = PrereleaseBox.IsChecked == true;
        return true;
    }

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
        if (dlg.ShowDialog(this) == true) FolderBox.Text = dlg.FolderName;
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
        UpdateBannerText.Text = $"GameChanger v{release.Version} is available. You have v{Updater.CurrentVersion}.";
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
            else UpdateStatusText.Text = "You're on the latest version.";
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
            UpdateStatusText.Text = "Update failed. See Activity for details.";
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
        if (MessageBox.Show(this, $"Go back to v{backups[0].Version}? You can switch again later.", "Go back to previous version",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

        using var updater = new Updater(_engine.Config.Updates);
        if (updater.Revert(null, force: false)) AskRestart($"Switched to v{backups[0].Version}.");
        else UpdateStatusText.Text = "Couldn't switch versions. See Activity.";
    }

    private void AskRestart(string what)
    {
        if (MessageBox.Show(this, $"{what} Restart GameChanger now?", "GameChanger", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            RestartRequested?.Invoke();
    }

    // ---------- screenshots (CI) ----------

    /// <summary>Fills the window with realistic sample content for design screenshots.</summary>
    public void LoadSampleData()
    {
        _sampleMode = true;
        StatusDot.Fill = (Brush)FindResource("RecordBrush");
        StatusText.Text = "Recording FiveM";
        StatusTimer.Text = "01:12:48";
        StatusTimer.Visibility = Visibility.Visible;
        StatusDetail.Text = "Press your clip hotkey to save the last moments.";
        SetRecordButton(recording: true);
        ClipButton.IsEnabled = true;
        ClipButtonText.Text = "Save clip (last 30s)";

        var hues = new[] { (0x3A, 0x7B, 0xD5), (0xD5, 0x5A, 0x3A), (0x3A, 0xB5, 0x7B), (0x8E, 0x4F, 0xD8), (0xD8, 0xA2, 0x3A), (0x2F, 0x9E, 0xB3), (0xC2, 0x3A, 0x6A), (0x5E, 0x6E, 0x80) };
        var titles = new[] { "FiveM", "FiveM", "Rocket League", "FiveM", "Desktop", "FiveM", "Rocket League", "FiveM" };
        var durations = new[] { "0:30", "5:00", "2:00", "0:30", "1:12", "5:00", "0:30", "2:00" };
        var start = new DateTime(2026, 11, 28, 21, 40, 0);
        _clips.Clear();
        for (int i = 0; i < titles.Length; i++)
        {
            var (r, g, b) = hues[i];
            var brush = new LinearGradientBrush(Color.FromRgb((byte)r, (byte)g, (byte)b), Color.FromRgb(0x18, 0x1A, 0x20), 35);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawRectangle(brush, null, new Rect(0, 0, 272, 153));
            var bmp = new RenderTargetBitmap(272, 153, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            _clips.Add(new ClipRow
            {
                Path = $@"C:\Users\you\Videos\GameChanger\clips\clip{i}.mp4",
                Title = titles[i],
                Saved = start.AddMinutes(-37 * i),
                Bytes = (long)((i % 3 + 1) * 48.5 * 1024 * 1024),
                Thumbnail = bmp,
                DurationText = durations[i],
            });
        }
        ClipsList.SelectedIndex = 1;
        UpdateClipsHeader();

        _sessions.Clear();
        _sessions.Add(new SessionRow { Game = "FiveM", Started = start.AddHours(-1.2), LengthText = "1:12:48", SizeText = "10.8 GB", Keep = false });
        _sessions.Add(new SessionRow { Game = "Rocket League", Started = start.AddDays(-1), LengthText = "0:48:10", SizeText = "7.1 GB", Keep = true });
        _sessions.Add(new SessionRow { Game = "FiveM", Started = start.AddDays(-2), LengthText = "2:31:02", SizeText = "22.4 GB", Keep = false });
        SessionsEmpty.Visibility = Visibility.Collapsed;
        SessionsHint.Text = "Full recordings of every session. Each is deleted after 7 days unless you tick Keep. Clips are never deleted.";

        DeviceNames.Clear();
        foreach (var d in new[] { "Game (Elgato Virtual Audio)", "Voice Chat (Elgato Virtual Audio)", "Music (Elgato Virtual Audio)", "Microphone (Elgato Wave XLR)" })
            DeviceNames.Add(d);

        LoadSampleScenes();
        LoadSampleEditor();
        LoadSampleLive();
        LoadSampleStorage();
        LoadSampleCapture();
        if (_tracks.Count > 0 && _tracks.FirstOrDefault(t => t.IsInput) is { } mic) { mic.PushToTalk = "N, NumpadMinus"; AudioList.Items.Refresh(); }
        ShowActiveScene("Bodycam");

        foreach (var line in new[]
                 {
                     "21:02:11 [INFO] GameChanger v0.4.0 started.",
                     "21:02:11 [INFO] Watching for: FiveM (FiveM_*GTAProcess), Rocket League (RocketLeague)",
                     "21:05:40 [INFO] FiveM detected.",
                     "21:05:41 [ OK ] Recording \"FiveM\"",
                     "21:31:09 [ OK ] Clip saved: 2026-11-28_21-31-09_FiveM_30s.mp4 (30s, 49 MB)",
                 })
            LogList.Items.Add(line);
    }

    /// <summary>Renders each page to a PNG in the folder (used by CI to review the design).</summary>
    public void RenderPages(string folder)
    {
        Directory.CreateDirectory(folder);
        var root = (FrameworkElement)Content;
        var background = TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20));

        // Let the window finish sizing before the first capture.
        Nav.SelectedItem = Nav.Items[^1];
        for (int i = 0; i < 3; i++)
        {
            root.UpdateLayout();
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        foreach (ListBoxItem item in Nav.Items)
        {
            Nav.SelectedItem = item;
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            root.UpdateLayout();
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            int w = (int)Math.Ceiling(root.ActualWidth), h = (int)Math.Ceiling(root.ActualHeight);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(background, null, new Rect(0, 0, w, h));
                dc.DrawRectangle(new VisualBrush(root)
                {
                    // Map the window's own bounds 1:1, not the bounds of everything drawn (which can overflow and shrink the shot).
                    Viewbox = new Rect(0, 0, w, h), ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top,
                }, null, new Rect(0, 0, w, h));
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(Path.Combine(folder, $"{Nav.Items.IndexOf(item) + 1}-{item.Tag}.png"));
            encoder.Save(fs);
        }
    }
}

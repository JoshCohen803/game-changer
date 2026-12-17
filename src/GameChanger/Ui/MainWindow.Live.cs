using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GameChanger.Ui;

/// <summary>The Live page and sidebar preview: live video of what's recording, audio meters, quick controls.</summary>
public partial class MainWindow
{
    private LivePreview _live = null!;
    private MeterPanel _liveMeters = null!;
    private DispatcherTimer _liveTimer = null!;
    private string _clipButtonsKey = "";
    private string _sceneBoxKey = "";
    private bool _settingScene;
    private long _sessionBytes;
    private DateTime _sizeCheckedAt;

    /// <summary>The shared preview (the mini window shows it too).</summary>
    internal LivePreview Preview => _live;

    /// <summary>Set while the mini window is open, so the preview keeps running for it.</summary>
    public bool MiniOpen { get; set; }

    /// <summary>The user asked for mini mode.</summary>
    public event Action? MiniModeRequested;

    private void InitLive()
    {
        _live = new LivePreview(Dispatcher);
        _live.BitmapChanged += BindPreview;
        _liveMeters = new MeterPanel(compact: false);
        LiveMetersHost.Content = _liveMeters;
        ShowPreviewBox.IsChecked = _engine.Config.Ui.ShowPreview;
        PreviewIdleBox.IsChecked = _engine.Config.Ui.PreviewWhenIdle;

        _liveTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _liveTimer.Tick += (_, _) => UpdateLive();
        _liveTimer.Start();
        _engine.SceneChanged += _ => Dispatcher.BeginInvoke(() => _sceneBoxKey = "");
        IsVisibleChanged += (_, _) => UpdatePreviewState();
    }

    private void BindPreview()
    {
        SidebarPreview.Source = _live.Bitmap;
        LivePreviewImage.Source = _live.Bitmap;
    }

    private bool PreviewWantedNow =>
        !_sampleMode &&
        _engine.Config.Ui.ShowPreview &&
        (_engine.IsRecording || _engine.Config.Ui.PreviewWhenIdle) &&
        (IsVisible || MiniOpen);

    /// <summary>Starts or stops the preview capture as recording, visibility and options change.</summary>
    public void UpdatePreviewState()
    {
        if (_sampleMode) return;
        // Preview what's recorded: the game window during window capture, otherwise the monitor.
        var target = _engine.CaptureWindow;
        if (_live.Running && PreviewWantedNow && _live.Window != target) _live.Stop();
        if (PreviewWantedNow && !_live.Running)
        {
            _live.Start(_engine.FfmpegPath, _engine.Config.Video.MonitorIndex, _engine.Config.Video.DrawMouse, target);
            BindPreview();
        }
        else if (!PreviewWantedNow && _live.Running)
        {
            _live.Stop();
        }
    }

    private void UpdateLive()
    {
        if (_sampleMode) return;
        UpdatePreviewState();
        var recording = _engine.IsRecording;
        var showing = _live.Running;

        // Preview surfaces
        SidebarPreviewBox.Visibility = showing && recording ? Visibility.Visible : Visibility.Collapsed;
        LivePreviewImage.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
        LivePlaceholder.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
        LiveRecBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (recording) LiveRecText.Text = $"REC  {_engine.RecordingTime:hh\\:mm\\:ss}";
        if (!showing)
        {
            LivePlaceholderTitle.Text = recording ? "Preview is off" : "Not recording";
            LivePlaceholderText.Text = recording
                ? "Tick Preview above to see what's being recorded."
                : _engine.Config.Games.Any(g => g.Enabled)
                    ? "Recording starts when one of your games opens. The preview shows here."
                    : "Click Record now, or add a game in Games & apps. The preview shows here.";
        }

        // Meters (only refresh while the Live page is on screen)
        if (LivePage.Visibility == Visibility.Visible) _liveMeters.Update(_engine.AudioLevels);

        // Subtitle: what's recording and how big it is
        if (recording)
        {
            if (DateTime.UtcNow - _sizeCheckedAt > TimeSpan.FromSeconds(2) && _engine.ActiveFolder is { } folder)
            {
                _sizeCheckedAt = DateTime.UtcNow;
                try { _sessionBytes = new DirectoryInfo(folder).GetFiles().Sum(f => f.Length); } catch { /* busy */ }
            }
            var v = _engine.Config.Video;
            var what = _engine.CaptureWindow != IntPtr.Zero ? $"{_engine.RecordingName} window" : $"Display {v.MonitorIndex + 1}";
            LiveSubtitle.Text = $"Recording {_engine.RecordingName}  ·  {_sessionBytes / 1024.0 / 1024 / 1024:F2} GB so far  ·  " +
                                $"{what}, {v.Framerate} fps, {v.BitrateKbps / 1000.0:0.#} Mbps";
        }
        else
        {
            LiveSubtitle.Text = _engine.WaitingFor ?? "What's being recorded, live. Video only; the meters show each audio source.";
        }

        // Controls
        LiveRecordText.Text = recording ? "Stop recording" : "Record now";
        LiveRecordIcon.Text = recording ? "" : "";
        if (recording) LiveRecordButton.ClearValue(StyleProperty);
        else LiveRecordButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        LiveMarkerButton.IsEnabled = recording;
        RebuildLiveClipButtons(recording);
        RebuildLiveScenes();
    }

    private void RebuildLiveClipButtons(bool recording)
    {
        var lengths = _engine.Config.Hotkeys
            .Where(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))
            .Select(h => h.Seconds).Distinct().OrderBy(x => x).ToList();
        if (lengths.Count == 0) lengths.Add(30);
        var key = string.Join(",", lengths);
        if (key != _clipButtonsKey)
        {
            _clipButtonsKey = key;
            LiveClipButtons.Children.Clear();
            foreach (var s in lengths)
            {
                var b = new Button
                {
                    Content = $"Clip {(s >= 60 && s % 60 == 0 ? $"{s / 60}m" : $"{s}s")}",
                    Tag = s,
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = $"Save the last {s} seconds",
                };
                b.Click += (_, _) => _engine.SaveClip(s);
                LiveClipButtons.Children.Add(b);
            }
        }
        foreach (UIElement b in LiveClipButtons.Children) b.IsEnabled = recording;
    }

    private void RebuildLiveScenes()
    {
        var names = _engine.Config.Scenes.Select(s => s.Name).ToList();
        LiveScenePanel.Visibility = names.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var key = string.Join("|", names) + "#" + _engine.Config.ActiveScene;
        if (key == _sceneBoxKey) return;
        _sceneBoxKey = key;
        _settingScene = true;
        LiveSceneBox.ItemsSource = names;
        LiveSceneBox.SelectedItem = _engine.Config.ActiveScene;
        _settingScene = false;
    }

    private void LiveScene_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingScene || LiveSceneBox.SelectedItem is not string name) return;
        _engine.SwitchScene(name);
    }

    private void LiveMarker_Click(object sender, RoutedEventArgs e) => _engine.AddMarker();

    private void PreviewOption_Click(object sender, RoutedEventArgs e)
    {
        _engine.Config.Ui.ShowPreview = ShowPreviewBox.IsChecked == true;
        _engine.Config.Ui.PreviewWhenIdle = PreviewIdleBox.IsChecked == true;
        _engine.SaveUiSettings();
        UpdatePreviewState();
    }

    private void SidebarPreview_Click(object sender, MouseButtonEventArgs e) => ShowTab("live");

    private void MiniMode_Click(object sender, RoutedEventArgs e) => MiniModeRequested?.Invoke();

    // ---------- sample content for screenshots ----------

    private void LoadSampleLive()
    {
        var still = SampleImage(960, 540, Color.FromRgb(0x5A, 0x7F, 0xA8), Color.FromRgb(0x2B, 0x2E, 0x26));
        _live.ShowStill(still);
        BindPreview();
        SidebarPreviewBox.Visibility = Visibility.Visible;
        LivePreviewImage.Visibility = Visibility.Visible;
        LivePlaceholder.Visibility = Visibility.Collapsed;
        LiveRecBadge.Visibility = Visibility.Visible;
        LiveRecText.Text = "REC  01:12:48";
        LiveSubtitle.Text = "Recording FiveM  ·  10.84 GB so far  ·  Display 1, 60 fps, 20 Mbps";
        _liveMeters.Update(new List<(string, float)> { ("Game", 0.42f), ("Discord", 0.18f), ("Mic", 0.81f) });
        LiveRecordText.Text = "Stop recording";
        LiveRecordIcon.Text = "";
        LiveRecordButton.ClearValue(StyleProperty);
        _clipButtonsKey = "";
        RebuildLiveClipButtons(recording: true);
        _sceneBoxKey = "";
        RebuildLiveScenes();
    }

    /// <summary>Meter levels for the mini window's screenshot.</summary>
    internal static readonly List<(string, float)> SampleLevels = new() { ("Game", 0.42f), ("Discord", 0.18f), ("Mic", 0.81f) };

    internal static BitmapSource SamplePreviewImage() =>
        SampleImage(960, 540, Color.FromRgb(0x5A, 0x7F, 0xA8), Color.FromRgb(0x2B, 0x2E, 0x26));
}

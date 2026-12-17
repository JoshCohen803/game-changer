using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using GameChanger.Core;
using Forms = System.Windows.Forms;

namespace GameChanger.Ui;

/// <summary>
/// Mini mode: a compact window with the live preview, audio meters, record/clip/marker and the scene.
/// Stays on top (pin), and snaps to the screen's edges and corners when dragged near them.
/// </summary>
public partial class MiniWindow : Window
{
    private const double SnapDistance = 28, EdgeGap = 10;

    private readonly Engine _engine;
    private readonly LivePreview _preview;
    private readonly MeterPanel _meters = new(compact: true);
    private readonly DispatcherTimer _timer;
    private string _sceneKey = "";
    private bool _settingScene;
    private bool _allowClose;
    private bool _sample;

    public event Action? ExpandRequested;
    public event Action? Hidden;

    internal MiniWindow(Engine engine, LivePreview preview)
    {
        InitializeComponent();
        _engine = engine;
        _preview = preview;
        MetersHost.Content = _meters;
        PinButton.IsChecked = engine.Config.Ui.MiniOnTop;
        Topmost = engine.Config.Ui.MiniOnTop;
        _preview.BitmapChanged += () => PreviewImage.Source = _preview.Bitmap;
        PreviewImage.Source = _preview.Bitmap;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => { if (IsVisible) _timer.Start(); else _timer.Stop(); };

        Loaded += (_, _) => PlaceInitially();
    }

    private void PlaceInitially()
    {
        var ui = _engine.Config.Ui;
        var area = SystemParameters.WorkArea;
        Left = ui.MiniLeft ?? area.Right - ActualWidth - EdgeGap;
        Top = ui.MiniTop ?? area.Bottom - ActualHeight - EdgeGap;
        KeepOnScreen();
    }

    private void Refresh()
    {
        if (_sample) return;
        var recording = _engine.IsRecording;
        StatusDot.Fill = (Brush)FindResource(recording ? "RecordBrush" : "IdleBrush");
        StatusText.Text = recording
            ? $"Recording {_engine.RecordingName}"
            : _engine.WaitingFor != null ? "Waiting for the game window..."
            : _engine.Config.Games.Any(g => g.Enabled) ? "Ready" : "Not watching any games";

        var showing = _preview.Running;
        PreviewImage.Visibility = showing ? Visibility.Visible : Visibility.Collapsed;
        PreviewPlaceholder.Visibility = showing ? Visibility.Collapsed : Visibility.Visible;
        PreviewPlaceholder.Text = _engine.Config.Ui.ShowPreview ? "Preview shows while recording" : "Preview is off (Live page)";
        RecBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        if (recording) RecText.Text = $"REC  {_engine.RecordingTime:hh\\:mm\\:ss}";

        _meters.Update(_engine.AudioLevels);

        RecordText.Text = recording ? "Stop" : "Record";
        RecordIcon.Text = recording ? "" : "";
        if (recording) RecordButton.ClearValue(StyleProperty);
        else RecordButton.SetResourceReference(StyleProperty, "AccentButtonStyle");
        var seconds = _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Seconds ?? 30;
        ClipText.Text = $"Clip {(seconds >= 60 && seconds % 60 == 0 ? $"{seconds / 60}m" : $"{seconds}s")}";
        ClipButton.IsEnabled = MarkerButton.IsEnabled = recording;

        var names = _engine.Config.Scenes.Select(s => s.Name).ToList();
        ScenePanel.Visibility = names.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var key = string.Join("|", names) + "#" + _engine.Config.ActiveScene;
        if (key != _sceneKey)
        {
            _sceneKey = key;
            _settingScene = true;
            SceneBox.ItemsSource = names;
            SceneBox.SelectedItem = _engine.Config.ActiveScene;
            _settingScene = false;
        }
    }

    // ---------- moving and snapping ----------

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        try { DragMove(); } catch { /* released early */ }
        SnapToEdges();
    }

    /// <summary>Snaps to the nearest edge/corner of the screen it's on when within reach.</summary>
    private void SnapToEdges()
    {
        var area = WorkAreaFor(this);
        if (Math.Abs(Left - area.Left) < SnapDistance) Left = area.Left + EdgeGap;
        if (Math.Abs(area.Right - (Left + ActualWidth)) < SnapDistance) Left = area.Right - ActualWidth - EdgeGap;
        if (Math.Abs(Top - area.Top) < SnapDistance) Top = area.Top + EdgeGap;
        if (Math.Abs(area.Bottom - (Top + ActualHeight)) < SnapDistance) Top = area.Bottom - ActualHeight - EdgeGap;
        KeepOnScreen();
        _engine.Config.Ui.MiniLeft = Left;
        _engine.Config.Ui.MiniTop = Top;
        _engine.SaveUiSettings();
    }

    private void KeepOnScreen()
    {
        var area = WorkAreaFor(this);
        Left = Math.Clamp(Left, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
        Top = Math.Clamp(Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
    }

    /// <summary>The work area (screen minus taskbar) of the monitor the window is on, in WPF units.</summary>
    private static Rect WorkAreaFor(Window w)
    {
        var source = PresentationSource.FromVisual(w);
        var scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1;
        var scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1;
        var centre = new System.Drawing.Point((int)((w.Left + w.ActualWidth / 2) * scaleX), (int)((w.Top + w.ActualHeight / 2) * scaleY));
        var wa = Forms.Screen.FromPoint(centre).WorkingArea;
        return new Rect(wa.Left / scaleX, wa.Top / scaleY, wa.Width / scaleX, wa.Height / scaleY);
    }

    // ---------- buttons ----------

    private void Pin_Click(object sender, RoutedEventArgs e)
    {
        Topmost = PinButton.IsChecked == true;
        _engine.Config.Ui.MiniOnTop = Topmost;
        _engine.SaveUiSettings();
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => ExpandRequested?.Invoke();

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Hide();
        Hidden?.Invoke();
    }

    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        RecordButton.IsEnabled = false;
        try
        {
            if (_engine.IsRecording) await _engine.StopManualAsync();
            else await _engine.StartManualAsync("Desktop");
        }
        finally { RecordButton.IsEnabled = true; }
    }

    private void Clip_Click(object sender, RoutedEventArgs e)
    {
        var seconds = _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Seconds ?? 30;
        _engine.SaveClip(seconds);
    }

    private void Marker_Click(object sender, RoutedEventArgs e) => _engine.AddMarker();

    private void Scene_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_settingScene || SceneBox.SelectedItem is not string name) return;
        _engine.SwitchScene(name);
    }

    public void CloseForReal()
    {
        _allowClose = true;
        _timer.Stop();
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            Hidden?.Invoke();
            return;
        }
        base.OnClosing(e);
    }

    // ---------- screenshots ----------

    internal void LoadSample()
    {
        _sample = true;
        StatusDot.Fill = (Brush)FindResource("RecordBrush");
        StatusText.Text = "Recording FiveM";
        PreviewImage.Source = _preview.Bitmap;
        PreviewImage.Visibility = Visibility.Visible;
        PreviewPlaceholder.Visibility = Visibility.Collapsed;
        RecBadge.Visibility = Visibility.Visible;
        RecText.Text = "REC  01:12:48";
        _meters.Update(MainWindow.SampleLevels);
        RecordText.Text = "Stop";
        RecordIcon.Text = "";
        RecordButton.ClearValue(StyleProperty);
        ClipText.Text = "Clip 30s";
        SceneBox.ItemsSource = new[] { "Bodycam", "Clean" };
        SceneBox.SelectedIndex = 0;
    }
}

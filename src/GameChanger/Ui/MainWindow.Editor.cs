using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameChanger.Editor;
using GameChanger.Recording;
using GameChanger.Util;

namespace GameChanger.Ui;

public sealed class TrackToggle
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public bool On { get; set; } = true;
}

/// <summary>The Editor page: play a session or clip, scrub the timeline, pick a range, save it as a clip.</summary>
public partial class MainWindow
{
    private Timeline _timeline = null!;
    private MediaSource? _media;
    private FfmpegPlayer? _player;
    private WriteableBitmap? _frame;
    private CancellationTokenSource? _thumbCts;
    private DispatcherTimer _editorTimer = null!;
    private readonly ObservableCollection<TrackToggle> _trackToggles = new();
    private bool _resumeAfterScrub;

    private void InitEditor()
    {
        _timeline = new Timeline();
        TimelineSlot.Child = _timeline;
        TrackToggles.ItemsSource = _trackToggles;

        _timeline.SeekRequested += t =>
        {
            if (_player is null) return;
            if (_player.IsPlaying)
            {
                _resumeAfterScrub = true;
                _player.Pause();
            }
            _player.Seek(t);
            UpdateEditorTime(t);
        };
        _timeline.ScrubEnded += _ =>
        {
            if (_resumeAfterScrub) _player?.Play();
            _resumeAfterScrub = false;
            UpdatePlayIcon();
        };
        _timeline.RangeChanged += UpdateRangeText;

        _editorTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _editorTimer.Tick += (_, _) =>
        {
            if (_player is null || !_player.IsPlaying) return;
            var pos = _player.Position;
            _timeline.SetPosition(pos);
            UpdateEditorTime(pos);
        };
        _editorTimer.Start();
        TrackPanel.Visibility = Visibility.Collapsed;

        PreviewKeyDown += EditorKeyDown;
        SetEditorEnabled(false);
    }

    private void SetEditorEnabled(bool on)
    {
        EditorBottom.IsEnabled = on;
        TimelineSlot.IsEnabled = on;
        PlayButton.IsEnabled = on;
        EditorEmpty.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    // ---------- opening ----------

    public Task OpenSessionInEditorAsync(string folder) => OpenInEditorAsync(ff => MediaSource.OpenSessionAsync(folder, ff));
    public Task OpenClipInEditorAsync(string clip) => OpenInEditorAsync(ff => MediaSource.OpenClipAsync(clip, ff));

    private async Task OpenInEditorAsync(Func<string, Task<MediaSource>> open)
    {
        if (_engine.FfmpegPath is not { } ffmpeg)
        {
            MessageBox.Show(this, "ffmpeg.exe wasn't found next to GameChanger.", "Editor");
            return;
        }
        ShowTab("editor");
        CloseEditorMedia();
        EditorLoading.Visibility = Visibility.Visible;
        EditorEmpty.Visibility = Visibility.Collapsed;
        try
        {
            var media = await open(ffmpeg);
            _media = media;
            _player = new FfmpegPlayer(ffmpeg, media);
            _frame = new WriteableBitmap(_player.FrameWidth, _player.FrameHeight, 96, 96, PixelFormats.Bgra32, null);
            EditorVideo.Source = _frame;
            _player.FrameReady += OnEditorFrame;
            _player.Ended += () => Dispatcher.BeginInvoke(() =>
            {
                _timeline.SetPosition(media.Duration);
                UpdateEditorTime(media.Duration);
                UpdatePlayIcon();
            });

            EditorTitle.Text = media.IsSession ? media.Title : ClipRow.TitleFrom(media.Title);
            EditorSubtitle.Text = media.IsSession
                ? $"Full session  ·  {Timeline.Format(media.Duration)}  ·  {media.Markers.Count} marker{(media.Markers.Count == 1 ? "" : "s")}  ·  Space plays, I/O set start and end"
                : $"Clip  ·  {Timeline.Format(media.Duration)}  ·  Space plays, I/O set start and end";

            _trackToggles.Clear();
            if (media.IsSession && media.Tracks.Count > 1)
                for (int i = 0; i < media.Tracks.Count; i++) _trackToggles.Add(new TrackToggle { Index = i, Name = media.Tracks[i] });
            TrackPanel.Visibility = _trackToggles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EditorExportButton.Visibility = Visibility.Visible;
            EditorSaveText.Text = media.IsSession ? "Save as clip" : "Save trimmed copy";

            _timeline.Load(media.Duration, media.Markers, media.Scenes);
            UpdateRangeText();
            UpdateEditorTime(0);
            SetEditorEnabled(true);
            _player.Seek(0);
            UpdatePlayIcon();
            _ = LoadTimelineThumbnailsAsync(ffmpeg, media);
        }
        catch (Exception ex)
        {
            Log.Error($"Couldn't open in the editor: {ex.Message}");
            MessageBox.Show(this, ex.Message, "Couldn't open");
            SetEditorEnabled(false);
        }
        finally
        {
            EditorLoading.Visibility = Visibility.Collapsed;
        }
    }

    private async Task LoadTimelineThumbnailsAsync(string ffmpeg, MediaSource media)
    {
        _thumbCts = new CancellationTokenSource();
        var ct = _thumbCts.Token;
        var count = (int)Math.Clamp(media.Duration / 5, 12, 150);
        _timeline.SetThumbnailCount(count);
        try
        {
            await Task.Run(() => TimelineThumbnails.GenerateAsync(ffmpeg, media, count, (i, t, file) =>
            {
                try
                {
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.UriSource = new Uri(file);
                    img.EndInit();
                    img.Freeze();
                    Dispatcher.BeginInvoke(() => { if (_media == media) _timeline.SetThumbnail(i, t, img); });
                }
                catch { /* skip */ }
            }, ct), ct);
        }
        catch (OperationCanceledException) { }
    }

    private void CloseEditorMedia()
    {
        _thumbCts?.Cancel();
        _thumbCts = null;
        _player?.Dispose();
        _player = null;
        _media = null;
        _frame = null;
        EditorVideo.Source = null;
        _trackToggles.Clear();
    }

    private void OnEditorFrame(byte[] data)
    {
        try
        {
            Dispatcher.Invoke(() =>
            {
                if (_frame is null || _player is null || data.Length != _player.FrameBytes) return;
                _frame.WritePixels(new Int32Rect(0, 0, _player.FrameWidth, _player.FrameHeight), data, _player.FrameWidth * 4, 0);
            }, DispatcherPriority.Render);
        }
        catch (TaskCanceledException) { /* closing */ }
    }

    // ---------- transport ----------

    private void UpdatePlayIcon() => PlayIcon.Text = _player?.IsPlaying == true ? "" : "";

    private void UpdateEditorTime(double pos)
    {
        var dur = _media?.Duration ?? 0;
        var tenths = (int)(pos * 10 % 10);
        EditorTimeText.Text = $"{Timeline.Format(pos)}.{tenths} / {Timeline.Format(dur)}";
    }

    private void PlayPause_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void EditorVideo_Click(object sender, MouseButtonEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (_player is null) return;
        _player.TogglePlay();
        UpdatePlayIcon();
        if (!_player.IsPlaying)
        {
            _timeline.SetPosition(_player.Position);
            UpdateEditorTime(_player.Position);
        }
    }

    private void SeekTo(double t)
    {
        if (_player is null || _media is null) return;
        t = Math.Clamp(t, 0, _media.Duration);
        _player.Seek(t);
        _timeline.SetPosition(t);
        UpdateEditorTime(t);
    }

    private double CurrentTime => _player?.Position ?? 0;

    private void Back5_Click(object sender, RoutedEventArgs e) => SeekTo(CurrentTime - 5);
    private void Fwd5_Click(object sender, RoutedEventArgs e) => SeekTo(CurrentTime + 5);

    private void PrevMarker_Click(object sender, RoutedEventArgs e)
    {
        var now = CurrentTime;
        var m = _media?.Markers.Where(x => x.At < now - 0.5).Select(x => (double?)x.At).LastOrDefault();
        SeekTo(m ?? 0);
    }

    private void NextMarker_Click(object sender, RoutedEventArgs e)
    {
        var now = CurrentTime;
        var m = _media?.Markers.Where(x => x.At > now + 0.5).Select(x => (double?)x.At).FirstOrDefault();
        if (m is { } t) SeekTo(t);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => _timeline.ZoomBy(0.5);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => _timeline.ZoomBy(2);
    private void ZoomFit_Click(object sender, RoutedEventArgs e) => _timeline.ZoomToFit();

    private void EditorKeyDown(object sender, KeyEventArgs e)
    {
        if (EditorPage.Visibility != Visibility.Visible || _player is null || _capturingFor != null) return;
        if (Keyboard.FocusedElement is TextBox) return;
        switch (e.Key)
        {
            case Key.Space: TogglePlayback(); break;
            case Key.I: SetIn_Click(this, e); break;
            case Key.O: SetOut_Click(this, e); break;
            case Key.Left: SeekTo(CurrentTime - (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1.0 / FfmpegPlayer.Fps : 5)); break;
            case Key.Right: SeekTo(CurrentTime + (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 1.0 / FfmpegPlayer.Fps : 5)); break;
            case Key.Home: SeekTo(0); break;
            case Key.End: SeekTo(_media?.Duration ?? 0); break;
            default: return;
        }
        e.Handled = true;
    }

    // ---------- range ----------

    private void SetIn_Click(object sender, RoutedEventArgs e)
    {
        var t = CurrentTime;
        _timeline.SetRange(t, _timeline.OutPoint is { } o && o > t + 0.5 ? o : null);
    }

    private void SetOut_Click(object sender, RoutedEventArgs e)
    {
        var t = CurrentTime;
        double? start = _timeline.InPoint is { } i && i < t - 0.5 ? i : null;
        _timeline.SetRange(start, t);
    }

    private void ClearRange_Click(object sender, RoutedEventArgs e) => _timeline.SetRange(null, null);

    private (double Start, double End)? SelectedRange()
    {
        if (_media is null || (_timeline.InPoint is null && _timeline.OutPoint is null)) return null;
        var a = _timeline.InPoint ?? 0;
        var b = _timeline.OutPoint ?? _media.Duration;
        return b - a >= 0.5 ? (a, b) : null;
    }

    private void UpdateRangeText()
    {
        var r = SelectedRange();
        RangeText.Text = r is { } x
            ? $"{Timeline.Format(x.Start)} to {Timeline.Format(x.End)}  ·  {Timeline.Format(x.End - x.Start)} long"
            : "Set a start and end to make a clip.";
        RangeText.ToolTip = "Clips are cut without re-encoding, so the start lands on the keyframe just before it (up to 1 second earlier).";
        EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = r is not null;
    }

    private void TrackToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_player is null) return;
        _player.MutedTracks.Clear();
        foreach (var t in _trackToggles.Where(t => !t.On)) _player.MutedTracks.Add(t.Index);
        _player.RefreshAudio();
    }

    // ---------- saving ----------

    private async Task<string?> SaveSelectionAsync()
    {
        if (_media is null || _engine.FfmpegPath is not { } ffmpeg || SelectedRange() is not { } r) return null;
        EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = false;
        RangeText.Text = "Saving...";
        try
        {
            string? output;
            if (_media.IsSession)
            {
                var excluded = _trackToggles.Where(t => !t.On).Select(t => t.Index).ToHashSet();
                output = await ClipSaver.SaveRangeAsync(_engine.Config, ffmpeg, _media.ToSessionRef(), r.Start, r.End, "", excluded);
            }
            else
            {
                output = await ClipSaver.TrimClipAsync(ffmpeg, _media.Location, r.Start, r.End);
            }
            RangeText.Text = output is null ? "Couldn't save. See Activity." : $"Saved {Path.GetFileName(output)}";
            RefreshClips();
            return output;
        }
        finally
        {
            EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = SelectedRange() is not null;
        }
    }

    private async void EditorSave_Click(object sender, RoutedEventArgs e) => await SaveSelectionAsync();

    private async void EditorSaveExport_Click(object sender, RoutedEventArgs e)
    {
        var clip = await SaveSelectionAsync();
        if (clip is null || _engine.FfmpegPath is null) return;
        new ExportWindow(_engine.Config, _engine.FfmpegPath, clip) { Owner = this }.ShowDialog();
        RefreshClips();
    }

    // ---------- entry points ----------

    private async void SessionEdit_Click(object sender, RoutedEventArgs e)
    {
        if (SessionFrom(sender) is { } s) await OpenSessionInEditorAsync(s.Folder);
    }

    private async void ClipEdit_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is { } c) await OpenClipInEditorAsync(c.Path);
    }

    // ---------- sample content for screenshots ----------

    private void LoadSampleEditor()
    {
        const double duration = 4368;
        var markers = new List<TimelineMarker>
        {
            new(640, "moment", false), new(1302, "clip 30s", true), new(2405, "moment", false),
            new(2590, "clip 300s", true), new(3610, "clip 120s", true),
        };
        var scenes = new List<SceneMark> { new() { At = 0, Scene = "Clean" }, new() { At = 1980, Scene = "Bodycam" }, new() { At = 3900, Scene = "Clean" } };
        _timeline.Load(duration, markers, scenes);
        const int count = 60;
        _timeline.SetThumbnailCount(count);
        for (int i = 0; i < count; i++)
        {
            var hue = (byte)(60 + (i * 37) % 140);
            var bmp = SampleImage(192, 108, Color.FromRgb((byte)(hue / 2), (byte)(hue * 0.8), hue), Color.FromRgb(0x22, 0x24, 0x20));
            _timeline.SetThumbnail(i, (i + 0.5) * duration / count, bmp);
        }
        _timeline.SetRange(2290, 2590);
        _timeline.SetPosition(2410);

        EditorVideo.Source = SampleImage(960, 540, Color.FromRgb(0x5A, 0x7F, 0xA8), Color.FromRgb(0x2B, 0x2E, 0x26));
        EditorTitle.Text = "FiveM  ·  Saturday, Nov 28, 8:28 PM";
        EditorSubtitle.Text = "Full session  ·  1:12:48  ·  5 markers  ·  Space plays, I/O set start and end";
        _trackToggles.Clear();
        foreach (var (n, i) in new[] { ("Game", 0), ("Discord", 1), ("Mic", 2) }) _trackToggles.Add(new TrackToggle { Index = i, Name = n });
        _trackToggles[1].On = false;
        TrackToggles.Items.Refresh();
        TrackPanel.Visibility = Visibility.Visible;
        EditorEmpty.Visibility = Visibility.Collapsed;
        EditorBottom.IsEnabled = TimelineSlot.IsEnabled = PlayButton.IsEnabled = true;
        EditorTimeText.Text = "40:10.0 / 1:12:48";
        RangeText.Text = "38:10 to 43:10  ·  5:00 long";
        EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = true;
    }

    private static BitmapSource SampleImage(int w, int h, Color top, Color bottom)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(top, bottom, 90), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x33)), null, new Rect(0, h * 0.65, w, h * 0.35));
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}

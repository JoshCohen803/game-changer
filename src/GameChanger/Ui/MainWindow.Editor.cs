using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameChanger.Editor;
using GameChanger.Recording;
using GameChanger.Util;

namespace GameChanger.Ui;

/// <summary>One audio source in the editor: its lane, and whether it's muted or soloed.</summary>
internal sealed class AudioLane
{
    public required int Track { get; init; }
    public required string Name { get; init; }
    public required WaveformLane View { get; init; }
    public required ToggleButton Mute { get; init; }
    public required ToggleButton Solo { get; init; }
}

/// <summary>
/// The Editor page: play a session or clip at full quality, scrub the timeline, hear and mute each
/// audio source on its own lane, pick a range (drag, quick lengths, markers) and save it as a clip.
/// </summary>
public partial class MainWindow
{
    private const double LabelColumn = 150;

    private Timeline _timeline = null!;
    private MediaSource? _media;
    private FfmpegPlayer? _player;
    private WriteableBitmap? _frame;
    private CancellationTokenSource? _loadCts;
    private DispatcherTimer _editorTimer = null!;
    private readonly List<AudioLane> _lanes = new();
    private bool _resumeAfterScrub;

    private static readonly Color[] LaneColors =
    {
        Color.FromRgb(0x4C, 0xC2, 0xFF), Color.FromRgb(0x6C, 0xCB, 0x5F), Color.FromRgb(0xF7, 0xA8, 0x3E),
        Color.FromRgb(0xC2, 0x7B, 0xE8), Color.FromRgb(0xFF, 0x7A, 0x8A), Color.FromRgb(0x4E, 0xD6, 0xC3),
    };

    private void InitEditor()
    {
        _timeline = new Timeline();
        BuildTimelineArea();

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
        _timeline.MarkerDoubleClicked += m =>
        {
            // The moment around a marker: 30 s before it to 5 s after.
            _timeline.SetRange(Math.Max(0, m.At - 30), Math.Min(_timeline.Duration, m.At + 5));
            SeekTo(Math.Max(0, m.At - 30));
        };

        _editorTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
        _editorTimer.Tick += (_, _) =>
        {
            if (_player is null || !_player.IsPlaying) return;
            var pos = _player.Position;
            _timeline.SetPosition(pos);
            UpdateEditorTime(pos);
        };
        _editorTimer.Start();

        PreviewKeyDown += EditorKeyDown;
        SetEditorEnabled(false);
        UpdateRangeText();
    }

    /// <summary>Label column on the left, timeline and one lane per audio source on the right.</summary>
    private void BuildTimelineArea()
    {
        TimelineArea.Children.Clear();
        TimelineArea.RowDefinitions.Clear();
        TimelineArea.ColumnDefinitions.Clear();
        TimelineArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelColumn) });
        TimelineArea.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        TimelineArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var labels = new Canvas { Height = _timeline.Height };
        foreach (var (text, y) in new[] { ("Scenes", 22.0), ("Video", 64.0), ("Markers", 108.0) })
        {
            var tb = new TextBlock { Text = text, FontSize = 12 };
            tb.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            Canvas.SetTop(tb, y);
            labels.Children.Add(tb);
        }
        TimelineArea.Children.Add(labels);

        if (_timeline.Parent is Panel old) old.Children.Remove(_timeline);
        Grid.SetColumn(_timeline, 1);
        TimelineArea.Children.Add(_timeline);
    }

    private void AddLane(int track, string name, int colorIndex)
    {
        var row = TimelineArea.RowDefinitions.Count;
        TimelineArea.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var mute = new ToggleButton { Content = "M", Width = 32, Padding = new Thickness(0, 4, 0, 4), Margin = new Thickness(0, 0, 4, 0), ToolTip = $"Mute {name}" };
        var solo = new ToggleButton { Content = "S", Width = 32, Padding = new Thickness(0, 4, 0, 4), ToolTip = $"Hear only {name}" };
        var title = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        var swatch = new Border
        {
            Width = 4, Height = 24, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(LaneColors[colorIndex % LaneColors.Length]),
        };
        var header = new DockPanel { Margin = new Thickness(0, 6, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(mute);
        buttons.Children.Add(solo);
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(swatch, Dock.Left);
        header.Children.Add(buttons);
        header.Children.Add(swatch);
        header.Children.Add(title);
        Grid.SetRow(header, row);
        TimelineArea.Children.Add(header);

        var view = new WaveformLane(_timeline, LaneColors[colorIndex % LaneColors.Length]) { Margin = new Thickness(0, 6, 0, 0) };
        Grid.SetRow(view, row);
        Grid.SetColumn(view, 1);
        TimelineArea.Children.Add(view);

        var lane = new AudioLane { Track = track, Name = name, View = view, Mute = mute, Solo = solo };
        mute.Click += (_, _) => ApplyLaneMutes();
        solo.Click += (_, _) => ApplyLaneMutes();
        _lanes.Add(lane);
    }

    /// <summary>Tracks you won't hear: muted ones, or everything not soloed when any lane is soloed.</summary>
    private HashSet<int> SilencedTracks()
    {
        var anySolo = _lanes.Any(l => l.Solo.IsChecked == true);
        return _lanes.Where(l => anySolo ? l.Solo.IsChecked != true : l.Mute.IsChecked == true).Select(l => l.Track).ToHashSet();
    }

    private void ApplyLaneMutes()
    {
        var silenced = SilencedTracks();
        foreach (var l in _lanes) l.View.Muted = silenced.Contains(l.Track);
        if (_player != null)
        {
            _player.MutedTracks.Clear();
            foreach (var t in silenced) _player.MutedTracks.Add(t);
            _player.RefreshAudio();
        }
        UpdateRangeText();
    }

    private void SetEditorEnabled(bool on)
    {
        EditorBottom.IsEnabled = on;
        TimelineArea.IsEnabled = on;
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
            var kind = media.IsSession ? "Full session" : "Clip";
            EditorSubtitle.Text = $"{kind}  ·  {Timeline.Format(media.Duration)}  ·  {media.Width} x {media.Height}" +
                                  (media.Markers.Count > 0 ? $"  ·  {media.Markers.Count} marker{(media.Markers.Count == 1 ? "" : "s")}" : "") +
                                  "  ·  Drag across the thumbnails to select, Space plays";
            EditorSaveText.Text = media.IsSession ? "Save as clip" : "Save trimmed copy";
            ClipNameBox.Text = "";

            _timeline.Load(media.Duration, media.Markers, media.Scenes);
            BuildTimelineArea();
            _lanes.Clear();
            var tracks = media.SourceTracks;
            for (int i = 0; i < tracks.Count; i++) AddLane(tracks[i], media.Tracks[tracks[i]], i);

            UpdateRangeText();
            UpdateEditorTime(0);
            SetEditorEnabled(true);
            _player.Seek(0);
            UpdatePlayIcon();

            _loadCts = new CancellationTokenSource();
            _ = LoadTimelineThumbnailsAsync(ffmpeg, media, _loadCts.Token);
            _ = LoadWaveformsAsync(ffmpeg, media, _loadCts.Token);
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

    private async Task LoadTimelineThumbnailsAsync(string ffmpeg, MediaSource media, CancellationToken ct)
    {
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

    private async Task LoadWaveformsAsync(string ffmpeg, MediaSource media, CancellationToken ct)
    {
        var lanes = _lanes.ToList();
        await Task.WhenAll(lanes.Select(lane => Task.Run(async () =>
        {
            try
            {
                var peaks = await Waveforms.PeaksAsync(ffmpeg, media, lane.Track, ct);
                await Dispatcher.BeginInvoke(() => { if (_media == media) lane.View.Peaks = peaks; });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Warn($"Couldn't draw the {lane.Name} waveform: {ex.Message}"); }
        }, ct)));
    }

    private void CloseEditorMedia()
    {
        _loadCts?.Cancel();
        _loadCts = null;
        _player?.Dispose();
        _player = null;
        _media = null;
        _frame = null;
        EditorVideo.Source = null;
        _lanes.Clear();
        BuildTimelineArea();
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
            case Key.Escape: ClearRange_Click(this, e); break;
            case Key.Enter: EditorSave_Click(this, e); break;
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

    /// <summary>Quick lengths: select N seconds ending at the playhead.</summary>
    private void QuickRange_Click(object sender, RoutedEventArgs e)
    {
        if (_media is null || (sender as FrameworkElement)?.Tag is not string tag || !int.TryParse(tag, out var seconds)) return;
        var end = Math.Max(CurrentTime, Math.Min(seconds, _media.Duration));
        _timeline.SetRange(Math.Max(0, end - seconds), end);
    }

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
        var silenced = SilencedTracks();
        var leftOut = _lanes.Where(l => silenced.Contains(l.Track)).Select(l => l.Name).ToList();
        RangeText.Text = r is { } x
            ? $"{Timeline.Format(x.Start)} to {Timeline.Format(x.End)}  ·  {Timeline.Format(x.End - x.Start)} long" +
              (leftOut.Count > 0 ? $"  ·  mix without {string.Join(", ", leftOut)}" : "")
            : "Drag across the thumbnails to select a clip, or use Quick.";
        RangeText.ToolTip = "Clips are cut without re-encoding, so the start lands on the keyframe just before it (up to 1 second earlier).";
        EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = r is not null;
    }

    private void ClipNameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        EditorSave_Click(sender, e);
        e.Handled = true;
    }

    // ---------- saving ----------

    private async Task<string?> SaveSelectionAsync()
    {
        if (_media is null || _engine.FfmpegPath is not { } ffmpeg || SelectedRange() is not { } r) return null;
        var silenced = SilencedTracks();
        if (_lanes.Count > 0 && silenced.Count == _lanes.Count)
        {
            MessageBox.Show(this, "Every audio track is muted. Turn at least one back on to save.", "Save clip");
            return null;
        }
        EditorSaveButton.IsEnabled = EditorExportButton.IsEnabled = false;
        RangeText.Text = "Saving...";
        var label = ClipNameBox.Text.Trim();
        try
        {
            string? output = _media.IsSession
                ? await ClipSaver.SaveRangeAsync(_engine.Config, ffmpeg, _media.ToSessionRef(), r.Start, r.End, label, silenced)
                : await ClipSaver.TrimClipAsync(ffmpeg, _media.Location, r.Start, r.End,
                    _media.HasMixTrack ? _media.Tracks : null, _media.HasMixTrack ? silenced : null, label);
            RefreshClips();
            if (output is null)
            {
                RangeText.Text = "Couldn't save. See Activity.";
            }
            else
            {
                ClipNameBox.Text = "";
                UpdateRangeText();
                RangeText.Text = $"Saved {Path.GetFileName(output)}  ·  " + RangeText.Text;
            }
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

        BuildTimelineArea();
        _lanes.Clear();
        var rng = new Random(7);
        var names = new[] { "Game", "Discord", "Mic" };
        for (int i = 0; i < names.Length; i++)
        {
            AddLane(i, names[i], i);
            var peaks = new float[(int)duration * 20];
            for (int k = 0; k < peaks.Length; k++)
            {
                // Game: steady bed with swells; voices: bursts of talk with gaps.
                var level = i == 0
                    ? 0.18 + 0.12 * Math.Sin(k / 900.0) + 0.05 * Math.Sin(k / 97.0)
                    : (Math.Sin(k / (700.0 + i * 260)) + 0.35 * Math.Sin(k / 53.0) > 0.45 ? 0.55 : 0.01);
                peaks[k] = (float)Math.Clamp(level * (0.6 + rng.NextDouble() * 0.5), 0, 1);
            }
            _lanes[i].View.Peaks = peaks;
        }
        _lanes[2].Mute.IsChecked = true;
        foreach (var l in _lanes) l.View.Muted = l.Mute.IsChecked == true;

        _timeline.SetRange(2290, 2590);
        _timeline.SetPosition(2410);

        EditorVideo.Source = SampleImage(1920, 1080, Color.FromRgb(0x5A, 0x7F, 0xA8), Color.FromRgb(0x2B, 0x2E, 0x26));
        EditorTitle.Text = "FiveM  ·  Saturday, Nov 28, 8:28 PM";
        EditorSubtitle.Text = "Full session  ·  1:12:48  ·  2560 x 1440  ·  5 markers  ·  Drag across the thumbnails to select, Space plays";
        EditorEmpty.Visibility = Visibility.Collapsed;
        EditorBottom.IsEnabled = TimelineArea.IsEnabled = PlayButton.IsEnabled = true;
        EditorTimeText.Text = "40:10.0 / 1:12:48";
        RangeText.Text = "38:10 to 43:10  ·  5:00 long  ·  mix without Mic";
        ClipNameBox.Text = "traffic-stop";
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

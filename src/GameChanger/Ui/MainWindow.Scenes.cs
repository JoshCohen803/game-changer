using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameChanger.Config;
using GameChanger.Overlay;
using GameChanger.Util;

namespace GameChanger.Ui;

/// <summary>The Scenes page: scene list, sources, live preview with drag/resize, pop-out.</summary>
public partial class MainWindow
{
    private ObservableCollection<SceneConfig> _scenes = new();
    private SceneConfig? _editScene;
    private SourceConfig? _editSource;
    private ScenePreview _preview = null!;
    private ScreenGrabber _grabber = null!;
    private readonly Dictionary<string, HtmlRenderer> _liveHtml = new();
    private readonly HashSet<string> _liveHtmlStarting = new();
    private DispatcherTimer _htmlTimer = null!;
    private Window? _popout;
    private bool _previewRunning;
    private bool _loadingSource;

    public ObservableCollection<string> SceneNames { get; } = new();

    private void InitScenes()
    {
        _preview = new ScenePreview();
        PreviewSlot.Content = _preview;
        _preview.SourceSelected += src => SourcesList.SelectedItem = src;
        _preview.SourceEdited += (src, final) =>
        {
            if (final && src.IsHtml) RestartHtml(src);
        };

        _grabber = new ScreenGrabber(Dispatcher);
        _grabber.Frame += frame => _preview.SetScreen(frame);

        _htmlTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _htmlTimer.Tick += async (_, _) => await RefreshLiveHtmlAsync();

        IsVisibleChanged += (_, _) => UpdatePreviewRunning();
        _engine.SceneChanged += _ => Dispatcher.BeginInvoke(() => { UpdateStatus(); UpdateSceneHint(); });
    }

    private void LoadScenesFromDraft()
    {
        _scenes = new ObservableCollection<SceneConfig>(_draft.Scenes);
        ScenesList.ItemsSource = _scenes;
        RefreshSceneNames();
        ScenesList.SelectedItem = _scenes.FirstOrDefault(s => s.Name == _engine.Config.ActiveScene) ?? _scenes.FirstOrDefault();
        if (ScenesList.SelectedItem is null) ShowScene(null);
    }

    private void RefreshSceneNames()
    {
        SceneNames.Clear();
        foreach (var s in _scenes) SceneNames.Add(s.Name);
        NoScenesText.Visibility = _scenes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- preview lifecycle ----------

    private bool PreviewWanted => IsVisible && (ScenesPage.Visibility == Visibility.Visible || _popout != null);

    private void UpdatePreviewRunning()
    {
        if (_sampleMode) return;
        if (PreviewWanted && !_previewRunning)
        {
            _previewRunning = true;
            _grabber.MonitorIndex = Math.Max(0, MonitorBox.SelectedIndex);
            var size = ScreenGrabber.MonitorSize(_grabber.MonitorIndex);
            _preview.SetFrameSize(size.Width, size.Height);
            _grabber.Start();
            _htmlTimer.Start();
            _ = RefreshLiveHtmlAsync();
        }
        else if (!PreviewWanted && _previewRunning)
        {
            _previewRunning = false;
            _grabber.Stop();
            _htmlTimer.Stop();
            StopAllHtml();
        }
    }

    private void StopAllHtml()
    {
        foreach (var r in _liveHtml.Values) r.Dispose();
        _liveHtml.Clear();
    }

    private void RestartHtml(SourceConfig src)
    {
        if (_liveHtml.Remove(src.Id, out var r)) r.Dispose();
    }

    /// <summary>Keeps one live renderer per visible HTML source in the scene, and shows its latest picture.</summary>
    private async Task RefreshLiveHtmlAsync()
    {
        if (!_previewRunning) return;
        var wanted = _editScene?.Sources.Where(s => s.Visible && s.IsHtml && File.Exists(s.Path)).ToList() ?? new();

        foreach (var id in _liveHtml.Keys.Where(id => wanted.All(s => s.Id != id)).ToList())
            RestartHtml(new SourceConfig { Id = id });

        var size = ScreenGrabber.MonitorSize(Math.Max(0, MonitorBox.SelectedIndex));
        foreach (var src in wanted)
        {
            if (!_liveHtml.TryGetValue(src.Id, out var renderer))
            {
                if (!_liveHtmlStarting.Add(src.Id)) continue;
                try
                {
                    renderer = await HtmlRenderer.CreateAsync(
                        (int)Math.Round(src.Width * size.Width), (int)Math.Round(src.Height * size.Height), replayStartUtc: null);
                    await renderer.LoadAsync(src.Path);
                    if (!_previewRunning || _editScene?.Sources.Contains(src) != true) { renderer.Dispose(); continue; }
                    _liveHtml[src.Id] = renderer;
                }
                catch (Exception ex)
                {
                    Log.Warn($"Preview couldn't show {src.Name}: {ex.Message}");
                    continue;
                }
                finally { _liveHtmlStarting.Remove(src.Id); }
            }
            try
            {
                var png = await renderer.CaptureAsync();
                _preview.SetSourceImage(src.Id, ToImage(png));
            }
            catch { /* page busy; next tick */ }
        }
    }

    private static BitmapImage ToImage(byte[] png)
    {
        var img = new BitmapImage();
        using var ms = new MemoryStream(png);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static BitmapImage? LoadImageFile(string path)
    {
        try
        {
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(Path.GetFullPath(path));
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    private void ShowScene(SceneConfig? scene)
    {
        _editScene = scene;
        SceneEditPanel.Visibility = scene is null ? Visibility.Collapsed : Visibility.Visible;
        SourcesCard.IsEnabled = scene is not null;
        SourcesList.ItemsSource = scene?.Sources;
        SceneNameBox.Text = scene?.Name ?? "";
        foreach (var src in scene?.Sources.Where(s => !s.IsHtml) ?? Enumerable.Empty<SourceConfig>())
            _preview.SetSourceImage(src.Id, LoadImageFile(src.Path));
        _preview.SetScene(scene);
        SelectSource(null);
        UpdateSceneHint();
        if (_previewRunning) _ = RefreshLiveHtmlAsync();
    }

    private void UpdateSceneHint()
    {
        if (_editScene is null) return;
        var saved = _engine.Config.Scenes.Any(s => s.Name == _editScene.Name);
        var active = _engine.Config.ActiveScene == _editScene.Name;
        UseSceneButton.IsEnabled = !active;
        UseSceneButton.Content = active ? "In use" : "Use this scene";
        SceneActiveHint.Text = active
            ? "This is the scene in use now."
            : saved ? $"In use now: {(_engine.Config.ActiveScene is { Length: > 0 } a ? a : "none")}" : "Save your changes before using this scene.";
    }

    // ---------- scenes ----------

    private void ScenesList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowScene(ScenesList.SelectedItem as SceneConfig);

    private void AddScene_Click(object sender, RoutedEventArgs e)
    {
        var n = 1;
        while (_scenes.Any(s => s.Name == $"Scene {n}")) n++;
        var scene = new SceneConfig { Name = $"Scene {n}" };
        _scenes.Add(scene);
        RefreshSceneNames();
        ScenesList.SelectedItem = scene;
        SceneNameBox.Focus();
        SceneNameBox.SelectAll();
    }

    private void DeleteScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editScene is null) return;
        if (MessageBox.Show(this, $"Delete the scene \"{_editScene.Name}\"?", "Delete scene", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        _scenes.Remove(_editScene);
        RefreshSceneNames();
        ScenesList.SelectedItem = _scenes.FirstOrDefault();
    }

    private void SceneName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_editScene is null || _editScene.Name == SceneNameBox.Text) return;
        _editScene.Name = SceneNameBox.Text;
        ScenesList.Items.Refresh();
        RefreshSceneNames();
        UpdateSceneHint();
    }

    private void UseScene_Click(object sender, RoutedEventArgs e)
    {
        if (_editScene is null) return;
        if (!_engine.Config.Scenes.Any(s => s.Name == _editScene.Name))
        {
            MessageBox.Show(this, "Save your changes first, then use this scene.", "Use scene");
            return;
        }
        _engine.SwitchScene(_editScene.Name);
    }

    // ---------- sources ----------

    private void SourcesList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        SelectSource(SourcesList.SelectedItem as SourceConfig);

    private void SelectSource(SourceConfig? src)
    {
        _editSource = src;
        _preview.Select(src);
        SourcePanel.Visibility = src is null ? Visibility.Collapsed : Visibility.Visible;
        if (src is null) return;
        _loadingSource = true;
        SourceNameBox.Text = src.Name;
        SourcePathText.Text = src.Path;
        SourcePathText.ToolTip = src.Path;
        OpacitySlider.Value = src.Opacity;
        SourceFpsBox.Text = src.Fps.ToString(CultureInfo.InvariantCulture);
        FpsRow.Visibility = src.IsHtml ? Visibility.Visible : Visibility.Collapsed;
        _loadingSource = false;
    }

    private static readonly string HtmlFilter = "Web pages (*.html;*.htm)|*.html;*.htm|All files (*.*)|*.*";
    private static readonly string ImageFilter = "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.webp";

    private static string? PickFile(Window owner, string title, string filter)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter };
        return dlg.ShowDialog(owner) == true ? dlg.FileName : null;
    }

    private void AddHtml_Click(object sender, RoutedEventArgs e)
    {
        if (_editScene is null) return;
        var path = PickFile(this, "Choose an HTML file", HtmlFilter);
        if (path is null) return;
        AddSource(new SourceConfig
        {
            Type = "html",
            Name = Path.GetFileNameWithoutExtension(path),
            Path = path,
            X = 0, Y = 0, Width = 1, Height = 1,
        });
    }

    private void AddImage_Click(object sender, RoutedEventArgs e)
    {
        if (_editScene is null) return;
        var path = PickFile(this, "Choose an image", ImageFilter);
        if (path is null) return;
        var img = LoadImageFile(path);
        if (img is null)
        {
            MessageBox.Show(this, "That image couldn't be opened.", "Add image");
            return;
        }
        var frame = ScreenGrabber.MonitorSize(Math.Max(0, MonitorBox.SelectedIndex));
        var w = Math.Min(0.25, img.PixelWidth / frame.Width);
        var h = w * frame.Width / frame.Height * img.PixelHeight / img.PixelWidth;
        var src = new SourceConfig
        {
            Type = "image",
            Name = Path.GetFileNameWithoutExtension(path),
            Path = path,
            X = 0.03, Y = 0.04, Width = w, Height = h,
        };
        _preview.SetSourceImage(src.Id, img);
        AddSource(src);
    }

    private void AddSource(SourceConfig src)
    {
        _editScene!.Sources.Add(src);
        SourcesList.Items.Refresh();
        _preview.Rebuild();
        SourcesList.SelectedItem = src;
        if (_previewRunning) _ = RefreshLiveHtmlAsync();
    }

    private void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (_editScene is null || _editSource is null) return;
        RestartHtml(_editSource);
        _editScene.Sources.Remove(_editSource);
        SourcesList.Items.Refresh();
        _preview.Rebuild();
        SelectSource(null);
    }

    private void MoveSource(int delta)
    {
        if (_editScene is null || _editSource is null) return;
        var list = _editScene.Sources;
        var i = list.IndexOf(_editSource);
        var j = Math.Clamp(i + delta, 0, list.Count - 1);
        if (i == j) return;
        list.RemoveAt(i);
        list.Insert(j, _editSource);
        var keep = _editSource;
        SourcesList.Items.Refresh();
        _preview.Rebuild();
        SourcesList.SelectedItem = keep;
    }

    private void SourceUp_Click(object sender, RoutedEventArgs e) => MoveSource(-1);
    private void SourceDown_Click(object sender, RoutedEventArgs e) => MoveSource(+1);

    private void SourceVisible_Click(object sender, RoutedEventArgs e)
    {
        _preview.Rebuild();
        if (_previewRunning) _ = RefreshLiveHtmlAsync();
    }

    private void SourceName_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSource || _editSource is null) return;
        _editSource.Name = SourceNameBox.Text;
        SourcesList.Items.Refresh();
    }

    private void Opacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingSource || _editSource is null) return;
        _editSource.Opacity = Math.Round(OpacitySlider.Value, 2);
        _preview.Rebuild();
    }

    private void SourceFps_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loadingSource || _editSource is null) return;
        if (int.TryParse(SourceFpsBox.Text, out var fps)) _editSource.Fps = Math.Clamp(fps, 1, 30);
    }

    private void ChangeSourceFile_Click(object sender, RoutedEventArgs e)
    {
        if (_editSource is null) return;
        var path = PickFile(this, "Choose a file", _editSource.IsHtml ? HtmlFilter : ImageFilter);
        if (path is null) return;
        _editSource.Path = path;
        SourcePathText.Text = path;
        if (_editSource.IsHtml) RestartHtml(_editSource);
        else _preview.SetSourceImage(_editSource.Id, LoadImageFile(path));
        _preview.Rebuild();
    }

    private void FillFrame_Click(object sender, RoutedEventArgs e)
    {
        if (_editSource is null) return;
        (_editSource.X, _editSource.Y, _editSource.Width, _editSource.Height) = (0, 0, 1, 1);
        if (_editSource.IsHtml) RestartHtml(_editSource);
        _preview.Rebuild();
    }

    private void CenterSource_Click(object sender, RoutedEventArgs e)
    {
        if (_editSource is null) return;
        _editSource.X = (1 - _editSource.Width) / 2;
        _editSource.Y = (1 - _editSource.Height) / 2;
        _preview.Rebuild();
    }

    // ---------- pop-out ----------

    private void PopOut_Click(object sender, RoutedEventArgs e)
    {
        if (_popout != null)
        {
            _popout.Activate();
            return;
        }
        PreviewSlot.Content = null;
        PreviewPoppedText.Visibility = Visibility.Visible;
        PopOutButton.IsEnabled = false;
        _popout = new Window
        {
            Title = "GameChanger preview",
            Width = 1000,
            Height = 600,
            Content = _preview,
            Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x14)),
            Icon = Icon,
        };
        _popout.Closed += (_, _) =>
        {
            _popout.Content = null;
            _popout = null;
            PreviewSlot.Content = _preview;
            PreviewPoppedText.Visibility = Visibility.Collapsed;
            PopOutButton.IsEnabled = true;
            UpdatePreviewRunning();
        };
        _popout.Show();
        UpdatePreviewRunning();
    }

    // ---------- clips: export ----------

    private void ClipExport_Click(object sender, RoutedEventArgs e)
    {
        if (RowFrom(sender) is not { } c) return;
        if (_engine.FfmpegPath is null)
        {
            MessageBox.Show(this, "ffmpeg.exe wasn't found next to GameChanger.", "Export");
            return;
        }
        if (SaveBar.Visibility == Visibility.Visible)
            MessageBox.Show(this, "You have unsaved changes. The export uses your saved scenes.", "Export");
        new ExportWindow(_engine.Config, _engine.FfmpegPath, c.Path) { Owner = this }.ShowDialog();
        RefreshClips();
    }

    // ---------- sample content for screenshots ----------

    private void LoadSampleScenes()
    {
        _preview.SetFrameSize(1920, 1080);
        var sky = new LinearGradientBrush(Color.FromRgb(0x5A, 0x7F, 0xA8), Color.FromRgb(0x2B, 0x2E, 0x26), 90);
        _preview.SetScreen(Render(1920, 1080, dc =>
        {
            dc.DrawRectangle(sky, null, new Rect(0, 0, 1920, 1080));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x33)), null, new Rect(0, 700, 1920, 380));
        }));

        var scene = _scenes.FirstOrDefault();
        ScenesList.SelectedItem = scene;
        if (scene is null) return;
        foreach (var src in scene.Sources)
        {
            if (src.IsHtml)
            {
                _preview.SetSourceImage(src.Id, Render(1920, 1080, dc =>
                {
                    var face = new Typeface("Consolas");
                    var lines = new[] { "2026-11-28  21:41:07 -0500", "AXON BODY 3  X6031234A" };
                    for (int i = 0; i < lines.Length; i++)
                    {
                        var ft = new FormattedText(lines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, 38, Brushes.White, 1.0);
                        dc.DrawText(ft, new Point(1920 - ft.Width - 48, 40 + i * 48));
                    }
                }));
            }
            else
            {
                _preview.SetSourceImage(src.Id, Render(400, 400, dc =>
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE5, 0x45, 0x3A)), new Pen(Brushes.White, 16), new Point(200, 200), 180, 180)));
            }
        }
        SourcesList.SelectedItem = scene.Sources.LastOrDefault();
    }

    private static BitmapSource Render(int w, int h, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) draw(dc);
        var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }
}

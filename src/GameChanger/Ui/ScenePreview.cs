using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameChanger.Config;

namespace GameChanger.Ui;

/// <summary>
/// The scene editor surface: the live screen with the scene's sources on top. Sources can be
/// dragged to move and pulled at the corner to resize. Positions are stored as fractions of the frame.
/// </summary>
internal sealed class ScenePreview : Border
{
    private readonly Canvas _canvas = new() { ClipToBounds = true };
    private readonly Image _screen = new() { Stretch = Stretch.Fill };
    private readonly Dictionary<string, SourceVisual> _visuals = new();
    private readonly Dictionary<string, ImageSource> _images = new();
    private SceneConfig? _scene;
    private SourceConfig? _selected;
    private double _frameW = 1920, _frameH = 1080;

    private static readonly ControlTemplate ClearThumb = (ControlTemplate)XamlReader.Parse(
        "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Thumb'>" +
        "<Border Background='Transparent'/></ControlTemplate>");

    /// <summary>The user clicked a source.</summary>
    public event Action<SourceConfig>? SourceSelected;
    /// <summary>A source was moved or resized (final=true when the drag ended).</summary>
    public event Action<SourceConfig, bool>? SourceEdited;

    public ScenePreview()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x10, 0x11, 0x14));
        CornerRadius = new CornerRadius(8);
        ClipToBounds = true;

        var frame = new Grid();
        frame.Children.Add(_screen);
        frame.Children.Add(_canvas);
        Child = new Viewbox { Child = frame, Stretch = Stretch.Uniform };
        SetFrameSize(1920, 1080);
        _canvas.MouseLeftButtonDown += (_, _) => Select(null);
    }

    public void SetFrameSize(double width, double height)
    {
        _frameW = Math.Max(16, width);
        _frameH = Math.Max(16, height);
        var frame = (Grid)((Viewbox)Child).Child;
        frame.Width = _canvas.Width = _screen.Width = _frameW;
        frame.Height = _canvas.Height = _screen.Height = _frameH;
        Rebuild();
    }

    public void SetScreen(ImageSource? frame) => _screen.Source = frame;

    public void SetScene(SceneConfig? scene)
    {
        _scene = scene;
        if (_selected != null && scene?.Sources.Contains(_selected) != true) _selected = null;
        Rebuild();
    }

    /// <summary>The picture shown for a source (image file, or the latest render of an HTML page).</summary>
    public void SetSourceImage(string sourceId, ImageSource? image)
    {
        if (image is null) _images.Remove(sourceId);
        else _images[sourceId] = image;
        if (_visuals.TryGetValue(sourceId, out var v)) v.Picture.Source = image;
    }

    public void Select(SourceConfig? source)
    {
        _selected = source;
        foreach (var v in _visuals.Values) v.SetSelected(v.Source == source);
    }

    /// <summary>Redraws the sources from the scene (after adding, removing, reordering or hiding).</summary>
    public void Rebuild()
    {
        _canvas.Children.Clear();
        _visuals.Clear();
        if (_scene is null) return;

        foreach (var src in _scene.Sources)
        {
            if (!src.Visible) continue;
            var v = new SourceVisual(this, src);
            _visuals[src.Id] = v;
            _canvas.Children.Add(v.Root);
            v.Picture.Source = _images.GetValueOrDefault(src.Id);
            v.Place(_frameW, _frameH);
            v.SetSelected(src == _selected);
        }
    }

    private sealed class SourceVisual
    {
        private readonly ScenePreview _owner;
        private readonly Border _outline;
        private readonly Thumb _resize;
        private readonly TextBlock _label;

        public SourceConfig Source { get; }
        public Grid Root { get; } = new();
        public Image Picture { get; } = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };

        public SourceVisual(ScenePreview owner, SourceConfig source)
        {
            _owner = owner;
            Source = source;
            var unit = owner._frameW / 1920.0; // keep handles a sensible size at any resolution

            Picture.Opacity = source.Opacity;
            _outline = new Border
            {
                BorderThickness = new Thickness(3 * unit),
                BorderBrush = Brushes.Transparent,
                IsHitTestVisible = false,
            };
            _label = new TextBlock
            {
                Text = source.Name,
                FontSize = 22 * unit,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0, 0, 0)),
                Padding = new Thickness(8 * unit, 3 * unit, 8 * unit, 3 * unit),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };

            var move = new Thumb { Template = ClearThumb, Cursor = Cursors.SizeAll };
            move.PreviewMouseLeftButtonDown += (_, e) =>
            {
                _owner.Select(Source);
                _owner.SourceSelected?.Invoke(Source);
            };
            move.DragDelta += (_, e) =>
            {
                Source.X = Math.Clamp(Source.X + e.HorizontalChange / _owner._frameW, -Source.Width + 0.02, 0.98);
                Source.Y = Math.Clamp(Source.Y + e.VerticalChange / _owner._frameH, -Source.Height + 0.02, 0.98);
                Place(_owner._frameW, _owner._frameH);
                _owner.SourceEdited?.Invoke(Source, false);
            };
            move.DragCompleted += (_, _) => _owner.SourceEdited?.Invoke(Source, true);

            var handle = 28 * unit;
            _resize = new Thumb
            {
                Width = handle,
                Height = handle,
                Cursor = Cursors.SizeNWSE,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Visibility = Visibility.Collapsed,
                Template = (ControlTemplate)XamlReader.Parse(
                    "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Thumb'>" +
                    "<Border Background='#4CC2FF' BorderBrush='White' BorderThickness='2' CornerRadius='3'/></ControlTemplate>"),
            };
            _resize.DragDelta += (_, e) =>
            {
                Source.Width = Math.Clamp(Source.Width + e.HorizontalChange / _owner._frameW, 0.02, 2);
                Source.Height = Math.Clamp(Source.Height + e.VerticalChange / _owner._frameH, 0.02, 2);
                Place(_owner._frameW, _owner._frameH);
                _owner.SourceEdited?.Invoke(Source, false);
            };
            _resize.DragCompleted += (_, _) => _owner.SourceEdited?.Invoke(Source, true);

            Root.Children.Add(Picture);
            Root.Children.Add(_outline);
            Root.Children.Add(_label);
            Root.Children.Add(move);
            Root.Children.Add(_resize);
        }

        public void Place(double frameW, double frameH)
        {
            Canvas.SetLeft(Root, Source.X * frameW);
            Canvas.SetTop(Root, Source.Y * frameH);
            Root.Width = Math.Max(4, Source.Width * frameW);
            Root.Height = Math.Max(4, Source.Height * frameH);
        }

        public void SetSelected(bool selected)
        {
            _outline.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x4C, 0xC2, 0xFF)) : Brushes.Transparent;
            _resize.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            _label.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

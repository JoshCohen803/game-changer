using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using GameChanger.Editor;
using GameChanger.Recording;

namespace GameChanger.Ui;

/// <summary>
/// The editor timeline: time ruler, scene bands, thumbnail strip, hotkey markers, the selected
/// start/end range and the playhead. Click or drag to scrub, drag the range edges to adjust,
/// mouse wheel to zoom, Shift+wheel to scroll.
/// </summary>
internal sealed class Timeline : FrameworkElement
{
    private const double RulerH = 20, SceneY = 22, SceneH = 16, StripY = 42, StripH = 64, MarkerY = 110;
    private readonly Dictionary<int, (double At, ImageSource Image)> _thumbs = new();
    private int _thumbCount;
    private enum Drag { None, Seek, In, Out, Select }
    private Drag _drag;
    private double _downX, _anchor;
    private bool _selectMoved;

    public double Duration { get; private set; } = 1;
    public double Position { get; private set; }
    public double? InPoint { get; private set; }
    public double? OutPoint { get; private set; }
    public double ViewStart { get; private set; }
    public double ViewEnd { get; private set; } = 1;
    public IReadOnlyList<TimelineMarker> Markers { get; private set; } = Array.Empty<TimelineMarker>();
    public IReadOnlyList<SceneMark> Scenes { get; private set; } = Array.Empty<SceneMark>();

    public event Action<double>? SeekRequested;
    public event Action<double>? ScrubEnded;
    public event Action? RangeChanged;
    /// <summary>Anything visible changed (view, playhead, range): the audio lanes redraw with it.</summary>
    public event Action? Changed;
    /// <summary>A marker was double-clicked.</summary>
    public event Action<TimelineMarker>? MarkerDoubleClicked;

    private void Redraw()
    {
        InvalidateVisual();
        Changed?.Invoke();
    }

    /// <summary>Scrubbing from an audio lane (same width and time scale as the timeline).</summary>
    public void ScrubTo(double seconds, bool finished)
    {
        Position = Math.Clamp(seconds, 0, Duration);
        Redraw();
        SeekRequested?.Invoke(Position);
        if (finished) ScrubEnded?.Invoke(Position);
    }

    public Timeline()
    {
        Height = 128;
        Focusable = true;
        Cursor = Cursors.Hand;
        ClipToBounds = true;
    }

    // ---------- data ----------

    public void Load(double duration, IReadOnlyList<TimelineMarker> markers, IReadOnlyList<SceneMark> scenes)
    {
        Duration = Math.Max(0.1, duration);
        Markers = markers;
        Scenes = scenes;
        ViewStart = 0;
        ViewEnd = Duration;
        Position = 0;
        InPoint = OutPoint = null;
        _thumbs.Clear();
        _thumbCount = 0;
        Redraw();
    }

    public void SetThumbnailCount(int count)
    {
        _thumbCount = count;
        _thumbs.Clear();
        Redraw();
    }

    public void SetThumbnail(int index, double at, ImageSource image)
    {
        _thumbs[index] = (at, image);
        Redraw();
    }

    public void SetPosition(double seconds)
    {
        Position = Math.Clamp(seconds, 0, Duration);
        // Keep the playhead in view while playing when zoomed in.
        if (Position > ViewEnd || Position < ViewStart)
        {
            var span = ViewEnd - ViewStart;
            ViewStart = Math.Clamp(Position - span * 0.1, 0, Math.Max(0, Duration - span));
            ViewEnd = ViewStart + span;
        }
        Redraw();
    }

    public void SetRange(double? inPoint, double? outPoint)
    {
        InPoint = inPoint is { } a ? Math.Clamp(a, 0, Duration) : null;
        OutPoint = outPoint is { } b ? Math.Clamp(b, 0, Duration) : null;
        if (InPoint > OutPoint) (InPoint, OutPoint) = (OutPoint, InPoint);
        Redraw();
        RangeChanged?.Invoke();
    }

    public void ZoomBy(double factor, double? around = null)
    {
        var center = around ?? Position;
        var span = Math.Clamp((ViewEnd - ViewStart) * factor, Math.Min(5, Duration), Duration);
        var ratio = (center - ViewStart) / Math.Max(0.001, ViewEnd - ViewStart);
        ViewStart = Math.Clamp(center - span * ratio, 0, Duration - span);
        ViewEnd = ViewStart + span;
        Redraw();
    }

    public void ZoomToFit()
    {
        ViewStart = 0;
        ViewEnd = Duration;
        Redraw();
    }

    // ---------- mapping ----------

    private double X(double t) => (t - ViewStart) / Math.Max(0.001, ViewEnd - ViewStart) * ActualWidth;
    private double T(double x) => Math.Clamp(ViewStart + x / Math.Max(1, ActualWidth) * (ViewEnd - ViewStart), 0, Duration);

    // ---------- drawing ----------

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static readonly Brush Back = Frozen(Color.FromRgb(0x1B, 0x1C, 0x20));
    private static readonly Brush StripBack = Frozen(Color.FromRgb(0x2A, 0x2C, 0x31));
    private static readonly Brush TickBrush = Frozen(Color.FromArgb(0x70, 0xFF, 0xFF, 0xFF));
    private static readonly Brush TextBrush = Frozen(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
    private static readonly Brush PlayheadBrush = Frozen(Color.FromRgb(0xFF, 0x4D, 0x4D));
    private static readonly Brush MarkerBrush = Frozen(Color.FromRgb(0xFF, 0xC8, 0x3D));
    private static readonly Brush ClipMarkerBrush = Frozen(Color.FromRgb(0x4C, 0xC2, 0xFF));
    private static readonly Brush Shade = Frozen(Color.FromArgb(0x90, 0x10, 0x11, 0x14));
    private static readonly Color[] ScenePalette =
    {
        Color.FromRgb(0x8E, 0x6B, 0xD8), Color.FromRgb(0x3A, 0xB5, 0x7B), Color.FromRgb(0xD8, 0x8A, 0x3A),
        Color.FromRgb(0x2F, 0x9E, 0xB3), Color.FromRgb(0xC2, 0x3A, 0x6A), Color.FromRgb(0x6E, 0x8B, 0x3D),
    };

    private Brush Accent => TryFindResource("AccentFillColorDefaultBrush") as Brush ?? ClipMarkerBrush;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 10) return;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface("Segoe UI");

        dc.DrawRoundedRectangle(Back, null, new Rect(0, 0, w, h), 8, 8);

        // Ruler
        var span = ViewEnd - ViewStart;
        var step = new[] { 1.0, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600 }
            .FirstOrDefault(s => s / span * w >= 80, 3600);
        for (var t = Math.Floor(ViewStart / step) * step; t <= ViewEnd; t += step)
        {
            var x = X(t);
            if (x < 0) continue;
            dc.DrawRectangle(TickBrush, null, new Rect(x, RulerH - 6, 1, 6));
            var label = new FormattedText(Format(t, step < 60), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10.5, TextBrush, dpi);
            dc.DrawText(label, new Point(x + 4, 3));
        }

        // Scenes
        for (int i = 0; i < Scenes.Count; i++)
        {
            var a = Scenes[i].At;
            var b = i + 1 < Scenes.Count ? Scenes[i + 1].At : Duration;
            double x0 = Math.Max(0, X(a)), x1 = Math.Min(w, X(b));
            if (x1 <= x0) continue;
            var color = ScenePalette[StableHash(Scenes[i].Scene) % ScenePalette.Length];
            dc.DrawRoundedRectangle(Frozen(Color.FromArgb(0xC0, color.R, color.G, color.B)), null, new Rect(x0, SceneY, Math.Max(1, x1 - x0 - 1), SceneH), 3, 3);
            if (x1 - x0 > 40)
            {
                var label = new FormattedText(Scenes[i].Scene, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, 10.5, Brushes.White, dpi)
                {
                    MaxTextWidth = x1 - x0 - 8,
                    MaxLineCount = 1,
                    Trimming = TextTrimming.CharacterEllipsis,
                };
                dc.DrawText(label, new Point(x0 + 5, SceneY + 1));
            }
        }

        // Thumbnail strip: tiles at their natural 16:9 width, each showing the nearest frame.
        var strip = new Rect(0, StripY, w, StripH);
        dc.DrawRectangle(StripBack, null, strip);
        if (_thumbs.Count > 0)
        {
            dc.PushClip(new RectangleGeometry(strip));
            var tileW = StripH * 16 / 9;
            for (double x = 0; x < w; x += tileW)
            {
                var t = T(x + tileW / 2);
                var slot = Math.Clamp((int)(t / Duration * _thumbCount), 0, Math.Max(0, _thumbCount - 1));
                if (!_thumbs.TryGetValue(slot, out var th))
                {
                    var near = _thumbs.Keys.OrderBy(k => Math.Abs(k - slot)).FirstOrDefault(-1);
                    if (near < 0) continue;
                    th = _thumbs[near];
                }
                dc.DrawImage(th.Image, new Rect(x, StripY, tileW - 1, StripH));
            }
            dc.Pop();
        }

        // Selected range: dim outside it, outline inside.
        if (InPoint is not null || OutPoint is not null)
        {
            var a = X(InPoint ?? 0);
            var b = X(OutPoint ?? Duration);
            if (a > 0) dc.DrawRectangle(Shade, null, new Rect(0, StripY, Math.Min(w, a), StripH));
            if (b < w) dc.DrawRectangle(Shade, null, new Rect(Math.Max(0, b), StripY, w - Math.Max(0, b), StripH));
            var pen = new Pen(Accent, 2);
            dc.DrawRectangle(null, pen, new Rect(a, StripY + 1, Math.Max(1, b - a), StripH - 2));
            if (InPoint != null) dc.DrawRoundedRectangle(Accent, null, new Rect(a - 4, StripY, 8, StripH), 3, 3);
            if (OutPoint != null) dc.DrawRoundedRectangle(Accent, null, new Rect(b - 4, StripY, 8, StripH), 3, 3);
        }

        // Markers
        foreach (var m in Markers)
        {
            var x = X(m.At);
            if (x < -6 || x > w + 6) continue;
            var brush = m.IsClip ? ClipMarkerBrush : MarkerBrush;
            dc.DrawRectangle(brush, null, new Rect(x - 0.5, StripY, 1, StripH));
            var tri = new StreamGeometry();
            using (var g = tri.Open())
            {
                g.BeginFigure(new Point(x, MarkerY), true, true);
                g.LineTo(new Point(x - 6, MarkerY + 10), true, false);
                g.LineTo(new Point(x + 6, MarkerY + 10), true, false);
            }
            tri.Freeze();
            dc.DrawGeometry(brush, null, tri);
        }

        // Playhead
        var px = X(Position);
        if (px >= -2 && px <= w + 2)
        {
            dc.DrawRectangle(PlayheadBrush, null, new Rect(px - 1, RulerH - 2, 2, h - RulerH));
            dc.DrawEllipse(PlayheadBrush, null, new Point(px, RulerH - 2), 6, 6);
        }
    }

    /// <summary>Same number for the same scene name every time (string.GetHashCode changes per launch).</summary>
    private static int StableHash(string s)
    {
        unchecked
        {
            int h = 17;
            foreach (var c in s.ToLowerInvariant()) h = h * 31 + c;
            return Math.Abs(h % 1_000_003);
        }
    }

    public static string Format(double seconds, bool withSeconds = true)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, seconds));
        if (ts.TotalHours >= 1) return withSeconds ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"h\:mm");
        return ts.ToString(@"m\:ss");
    }

    // ---------- mouse ----------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        var p = e.GetPosition(this);
        var x = p.X;
        _downX = x;

        // Markers: click to jump, double-click to select the moment around it.
        if (p.Y >= MarkerY - 4)
        {
            var hit = Markers.OrderBy(m => Math.Abs(X(m.At) - x)).FirstOrDefault(m => Math.Abs(X(m.At) - x) < 9);
            if (hit != null)
            {
                if (e.ClickCount >= 2) MarkerDoubleClicked?.Invoke(hit);
                else ScrubTo(hit.At, finished: true);
                e.Handled = true;
                return;
            }
        }

        _drag = InPoint is { } a && Math.Abs(X(a) - x) < 8 ? Drag.In
              : OutPoint is { } b && Math.Abs(X(b) - x) < 8 ? Drag.Out
              : p.Y >= StripY && p.Y <= StripY + StripH ? Drag.Select
              : Drag.Seek;
        CaptureMouse();
        if (_drag == Drag.Select)
        {
            _anchor = T(x);
            _selectMoved = false;
        }
        else Apply(x);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        var x = p.X;
        if (_drag != Drag.None && e.LeftButton == MouseButtonState.Pressed)
        {
            Apply(x);
            return;
        }
        var nearEdge = (InPoint is { } a && Math.Abs(X(a) - x) < 8) || (OutPoint is { } b && Math.Abs(X(b) - x) < 8);
        var inStrip = p.Y >= StripY && p.Y <= StripY + StripH;
        Cursor = nearEdge ? Cursors.SizeWE : inStrip ? Cursors.IBeam : Cursors.Hand;
        ToolTip = inStrip && !nearEdge ? "Drag to select a clip; click to jump here"
                : p.Y >= MarkerY - 4 ? "Click a marker to jump to it; double-click to select the moment around it"
                : null;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        var x = e.GetPosition(this).X;
        if (_drag == Drag.Select && !_selectMoved)
        {
            // A click, not a drag: jump there.
            _drag = Drag.Seek;
            Apply(x);
        }
        if (_drag is Drag.Seek or Drag.Select) ScrubEnded?.Invoke(Position);
        _drag = Drag.None;
        ReleaseMouseCapture();
    }

    private void Apply(double x)
    {
        var t = T(x);
        switch (_drag)
        {
            case Drag.In:
                SetRange(Math.Min(t, (OutPoint ?? Duration) - 0.5), OutPoint);
                SeekRequested?.Invoke(InPoint ?? t);
                break;
            case Drag.Out:
                SetRange(InPoint, Math.Max(t, (InPoint ?? 0) + 0.5));
                SeekRequested?.Invoke(OutPoint ?? t);
                break;
            case Drag.Select:
                if (!_selectMoved && Math.Abs(x - _downX) < 4) return;
                _selectMoved = true;
                SetRange(Math.Min(_anchor, t), Math.Max(_anchor, t));
                Position = t;
                Redraw();
                SeekRequested?.Invoke(t);
                break;
            case Drag.Seek:
                Position = t;
                Redraw();
                SeekRequested?.Invoke(t);
                break;
        }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            var span = ViewEnd - ViewStart;
            var shift = -Math.Sign(e.Delta) * span * 0.15;
            ViewStart = Math.Clamp(ViewStart + shift, 0, Math.Max(0, Duration - span));
            ViewEnd = ViewStart + span;
            Redraw();
        }
        else
        {
            ZoomBy(e.Delta > 0 ? 0.75 : 1 / 0.75, T(e.GetPosition(this).X));
        }
        e.Handled = true;
    }
}

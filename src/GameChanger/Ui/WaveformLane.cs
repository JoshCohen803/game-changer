using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace GameChanger.Ui;

/// <summary>
/// One audio source's waveform, lined up with the timeline (same zoom, selection and playhead).
/// Greyed out when the track is muted. Click or drag to scrub.
/// </summary>
internal sealed class WaveformLane : FrameworkElement
{
    private readonly Timeline _timeline;
    private float[]? _peaks;
    private bool _muted;
    private bool _dragging;
    private readonly Brush _wave;

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static readonly Brush Back = Frozen(Color.FromRgb(0x1B, 0x1C, 0x20));
    private static readonly Brush MutedWave = Frozen(Color.FromArgb(0x70, 0x9A, 0x9D, 0xA3));
    private static readonly Brush Shade = Frozen(Color.FromArgb(0x90, 0x10, 0x11, 0x14));
    private static readonly Brush Playhead = Frozen(Color.FromRgb(0xFF, 0x4D, 0x4D));
    private static readonly Brush Loading = Frozen(Color.FromArgb(0x60, 0xFF, 0xFF, 0xFF));

    public WaveformLane(Timeline timeline, Color color)
    {
        _timeline = timeline;
        _wave = Frozen(color);
        Height = 40;
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        timeline.Changed += InvalidateVisual;
    }

    public float[]? Peaks
    {
        get => _peaks;
        set { _peaks = value; InvalidateVisual(); }
    }

    public bool Muted
    {
        get => _muted;
        set { _muted = value; InvalidateVisual(); }
    }

    private double X(double t) => (t - _timeline.ViewStart) / Math.Max(0.001, _timeline.ViewEnd - _timeline.ViewStart) * ActualWidth;
    private double T(double x) => Math.Clamp(_timeline.ViewStart + x / Math.Max(1, ActualWidth) * (_timeline.ViewEnd - _timeline.ViewStart), 0, _timeline.Duration);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 4) return;
        dc.DrawRoundedRectangle(Back, null, new Rect(0, 0, w, h), 6, 6);

        var mid = h / 2;
        if (_peaks is { Length: > 0 } peaks)
        {
            var duration = Math.Max(0.001, _timeline.Duration);
            var geometry = new StreamGeometry();
            using (var g = geometry.Open())
            {
                var amp = (h / 2) - 3;
                var tops = new List<Point>();
                for (double x = 0; x <= w; x += 2)
                {
                    int b0 = (int)(T(x) / duration * peaks.Length);
                    int b1 = Math.Max(b0 + 1, (int)(T(x + 2) / duration * peaks.Length));
                    // Blend of average and peak: zoomed out you still see where the talking is.
                    float max = 0, sum = 0;
                    int n = 0;
                    for (int b = Math.Max(0, b0); b < Math.Min(peaks.Length, b1); b++)
                    {
                        max = Math.Max(max, peaks[b]);
                        sum += peaks[b];
                        n++;
                    }
                    var v = n == 0 ? 0 : 0.65 * (sum / n) + 0.35 * max;
                    var y = Math.Max(0.5, Math.Sqrt(v) * amp); // sqrt: quiet sounds stay visible
                    tops.Add(new Point(x, mid - y));
                }
                if (tops.Count > 1)
                {
                    g.BeginFigure(tops[0], true, true);
                    for (int i = 1; i < tops.Count; i++) g.LineTo(tops[i], false, false);
                    for (int i = tops.Count - 1; i >= 0; i--) g.LineTo(new Point(tops[i].X, mid + (mid - tops[i].Y)), false, false);
                }
            }
            geometry.Freeze();
            dc.DrawGeometry(_muted ? MutedWave : _wave, null, geometry);
        }
        else
        {
            dc.DrawRectangle(Loading, null, new Rect(0, mid, w, 1));
        }

        // Selection: dim outside it, like the timeline.
        if (_timeline.InPoint is not null || _timeline.OutPoint is not null)
        {
            var a = X(_timeline.InPoint ?? 0);
            var b = X(_timeline.OutPoint ?? _timeline.Duration);
            if (a > 0) dc.DrawRectangle(Shade, null, new Rect(0, 0, Math.Min(w, a), h));
            if (b < w) dc.DrawRectangle(Shade, null, new Rect(Math.Max(0, b), 0, w - Math.Max(0, b), h));
        }

        var px = X(_timeline.Position);
        if (px >= -2 && px <= w + 2) dc.DrawRectangle(Playhead, null, new Rect(px - 1, 0, 2, h));
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _dragging = true;
        CaptureMouse();
        _timeline.ScrubTo(T(e.GetPosition(this).X), finished: false);
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging && e.LeftButton == MouseButtonState.Pressed)
            _timeline.ScrubTo(T(e.GetPosition(this).X), finished: false);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        _timeline.ScrubTo(T(e.GetPosition(this).X), finished: true);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        // Same zoom behaviour as the timeline.
        _timeline.ZoomBy(e.Delta > 0 ? 0.75 : 1 / 0.75, T(e.GetPosition(this).X));
        e.Handled = true;
    }
}

using System.Windows;
using System.Windows.Media;

namespace GameChanger.Ui;

/// <summary>
/// A horizontal audio meter: -60 dB to 0 dB, green / yellow (from -12 dB) / red (from -3 dB),
/// with a peak-hold tick that lingers for a second.
/// </summary>
internal sealed class LevelMeter : FrameworkElement
{
    private const double FloorDb = -60;
    private double _level;
    private double _hold;
    private DateTime _holdAt;

    private static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    private static readonly Brush Back = Frozen(Color.FromRgb(0x24, 0x26, 0x2B));
    private static readonly Brush Green = Frozen(Color.FromRgb(0x4C, 0xC9, 0x6A));
    private static readonly Brush Yellow = Frozen(Color.FromRgb(0xF2, 0xC2, 0x3A));
    private static readonly Brush Red = Frozen(Color.FromRgb(0xFF, 0x4D, 0x4D));
    private static readonly Brush HoldBrush = Frozen(Color.FromRgb(0xE8, 0xE8, 0xEA));

    public LevelMeter()
    {
        Height = 8;
        SnapsToDevicePixels = true;
    }

    /// <summary>Linear peak level, 0..1.</summary>
    public double Level
    {
        get => _level;
        set
        {
            _level = Math.Clamp(value, 0, 1);
            var f = Fraction(_level);
            if (f >= _hold || DateTime.UtcNow - _holdAt > TimeSpan.FromSeconds(1))
            {
                _hold = f;
                _holdAt = DateTime.UtcNow;
            }
            InvalidateVisual();
        }
    }

    public static double Fraction(double linear)
    {
        if (linear <= 0) return 0;
        var db = 20 * Math.Log10(linear);
        return Math.Clamp((db - FloorDb) / -FloorDb, 0, 1);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 4) return;
        dc.DrawRoundedRectangle(Back, null, new Rect(0, 0, w, h), h / 2, h / 2);

        var fill = Fraction(_level) * w;
        var yellowAt = Fraction(Math.Pow(10, -12 / 20.0)) * w;
        var redAt = Fraction(Math.Pow(10, -3 / 20.0)) * w;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), h / 2, h / 2));
        dc.DrawRectangle(Green, null, new Rect(0, 0, Math.Min(fill, yellowAt), h));
        if (fill > yellowAt) dc.DrawRectangle(Yellow, null, new Rect(yellowAt, 0, Math.Min(fill, redAt) - yellowAt, h));
        if (fill > redAt) dc.DrawRectangle(Red, null, new Rect(redAt, 0, fill - redAt, h));
        if (_hold > 0.01) dc.DrawRectangle(HoldBrush, null, new Rect(Math.Max(0, _hold * w - 2), 0, 2, h));
        dc.Pop();
    }
}

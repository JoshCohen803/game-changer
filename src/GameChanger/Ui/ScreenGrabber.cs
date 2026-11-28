using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace GameChanger.Ui;

/// <summary>
/// A light live view of a monitor for the scene preview: a small screenshot several times a second,
/// only while the preview is on screen. (Recording itself uses FFmpeg's capture, not this.)
/// </summary>
internal sealed class ScreenGrabber : IDisposable
{
    private readonly DispatcherTimer _timer;
    private bool _busy;

    public int MonitorIndex { get; set; }
    public event Action<BitmapSource>? Frame;

    public ScreenGrabber(Dispatcher dispatcher)
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    /// <summary>Physical size of the chosen monitor (what the recording's frame will be).</summary>
    public static Size MonitorSize(int index)
    {
        var screens = Forms.Screen.AllScreens;
        var s = index >= 0 && index < screens.Length ? screens[index] : Forms.Screen.PrimaryScreen!;
        return new Size(s.Bounds.Width, s.Bounds.Height);
    }

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var index = MonitorIndex;
            var frame = await Task.Run(() => Grab(index));
            if (frame != null) Frame?.Invoke(frame);
        }
        catch { /* screen locked, UAC prompt, etc. */ }
        finally { _busy = false; }
    }

    private static BitmapSource? Grab(int index)
    {
        var screens = Forms.Screen.AllScreens;
        var screen = index >= 0 && index < screens.Length ? screens[index] : Forms.Screen.PrimaryScreen;
        if (screen is null) return null;
        var b = screen.Bounds;

        using var full = new Drawing.Bitmap(b.Width, b.Height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Drawing.Graphics.FromImage(full))
            g.CopyFromScreen(b.Location, Drawing.Point.Empty, b.Size);

        const int width = 960;
        var height = Math.Max(1, width * b.Height / b.Width);
        using var small = new Drawing.Bitmap(width, height, Drawing.Imaging.PixelFormat.Format32bppRgb);
        using (var g = Drawing.Graphics.FromImage(small))
        {
            g.InterpolationMode = Drawing.Drawing2D.InterpolationMode.Bilinear;
            g.DrawImage(full, 0, 0, width, height);
        }

        var data = small.LockBits(new Drawing.Rectangle(0, 0, width, height), Drawing.Imaging.ImageLockMode.ReadOnly, small.PixelFormat);
        try
        {
            var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, data.Scan0, data.Stride * height, data.Stride);
            bmp.Freeze();
            return bmp;
        }
        finally
        {
            small.UnlockBits(data);
        }
    }

    public void Dispose() => _timer.Stop();
}

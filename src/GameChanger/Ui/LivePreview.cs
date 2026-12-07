using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GameChanger.Util;

namespace GameChanger.Ui;

/// <summary>
/// The live preview: a small, separate capture of the monitor being recorded (FFmpeg ddagrab, the same
/// capture method the recording uses), at 15 fps. It runs in its own process, so it can never slow
/// down or stall the recording. If it can't start, it falls back to a simple screenshot preview.
/// One shared bitmap feeds every preview on screen (sidebar, Live page, mini window).
/// </summary>
internal sealed class LivePreview : IDisposable
{
    private const int Fps = 15;
    private readonly Dispatcher _dispatcher;
    private Process? _process;
    private CancellationTokenSource? _cts;
    private ScreenGrabber? _fallback;
    private int _width, _height;

    /// <summary>Latest frame. Replaced when the size changes.</summary>
    public WriteableBitmap? Bitmap { get; private set; }
    public bool Running { get; private set; }

    /// <summary>A new bitmap was created (bind it again).</summary>
    public event Action? BitmapChanged;

    public LivePreview(Dispatcher dispatcher) => _dispatcher = dispatcher;

    /// <summary>The game window being previewed, or zero for the monitor.</summary>
    public IntPtr Window { get; private set; }

    public void Start(string? ffmpeg, int monitorIndex, bool drawMouse, IntPtr window = default)
    {
        if (Running) return;
        Running = true;
        Window = window;

        double srcW = 16, srcH = 9; // e.g. a minimized game window reports no size
        if (window != IntPtr.Zero)
        {
            var (ww, wh) = GameChanger.Watch.GameWindow.ClientSize(window);
            if (ww > 0 && wh > 0) (srcW, srcH) = (ww, wh);
        }
        else
        {
            var monitor = ScreenGrabber.MonitorSize(monitorIndex);
            (srcW, srcH) = (monitor.Width, monitor.Height);
        }
        _width = 960;
        _height = Math.Max(2, (int)Math.Round(_width * srcH / srcW / 2) * 2);
        EnsureBitmap(_width, _height);

        if (ffmpeg is null)
        {
            StartFallback(monitorIndex);
            return;
        }

        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[]
                 {
                     "-hide_banner", "-loglevel", "error",
                     "-f", "lavfi", "-i", Recording.SessionRecorder.VideoSource(new GameChanger.Config.VideoConfig { MonitorIndex = monitorIndex, DrawMouse = drawMouse }, window, Fps),
                     "-vf", $"hwdownload,format=bgra,scale={_width}:{_height}:flags=bilinear{(window != IntPtr.Zero ? $",fps={Fps}" : "")}",
                     "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1",
                 })
            psi.ArgumentList.Add(a);

        try
        {
            _process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            Log.Warn($"Live preview: {ex.Message}");
        }
        if (_process is null)
        {
            StartFallback(monitorIndex);
            return;
        }

        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        var p = _process;
        var index = monitorIndex;
        new Thread(() => Pump(p, ct, index)) { IsBackground = true, Name = "Live preview" }.Start();
    }

    private void Pump(Process p, CancellationToken ct, int monitorIndex)
    {
        var frame = new byte[_width * _height * 4];
        var gotAny = false;
        try
        {
            var stream = p.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                int total = 0;
                while (total < frame.Length)
                {
                    var n = stream.Read(frame, total, frame.Length - total);
                    if (n <= 0) break;
                    total += n;
                }
                if (total < frame.Length) break;
                gotAny = true;
                _dispatcher.Invoke(() =>
                {
                    if (Bitmap is { } b && b.PixelWidth == _width && b.PixelHeight == _height)
                        b.WritePixels(new Int32Rect(0, 0, _width, _height), frame, _width * 4, 0);
                }, DispatcherPriority.Render);
            }
        }
        catch { /* stopped */ }

        if (!ct.IsCancellationRequested)
        {
            // FFmpeg capture isn't available (e.g. no desktop duplication): use screenshots instead.
            if (!gotAny) Log.Warn("Live preview: screen capture didn't start; using a simpler preview.");
            _dispatcher.BeginInvoke(() => { if (Running && _fallback is null) StartFallback(monitorIndex); });
        }
    }

    private void StartFallback(int monitorIndex)
    {
        _fallback = new ScreenGrabber(_dispatcher) { MonitorIndex = monitorIndex };
        _fallback.Frame += frame =>
        {
            // Draw the screenshot into the shared bitmap so every preview keeps the same source.
            if (Bitmap is null) return;
            var scaled = new TransformedBitmap(frame, new ScaleTransform((double)Bitmap.PixelWidth / frame.PixelWidth, (double)Bitmap.PixelHeight / frame.PixelHeight));
            var converted = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
            var stride = Bitmap.PixelWidth * 4;
            var pixels = new byte[stride * Bitmap.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            Bitmap.WritePixels(new Int32Rect(0, 0, Bitmap.PixelWidth, Bitmap.PixelHeight), pixels, stride, 0);
        };
        _fallback.Start();
    }

    private void EnsureBitmap(int w, int h)
    {
        if (Bitmap is { } b && b.PixelWidth == w && b.PixelHeight == h) return;
        Bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
        BitmapChanged?.Invoke();
    }

    public void Stop()
    {
        if (!Running) return;
        Running = false;
        _cts?.Cancel();
        try { if (_process is { HasExited: false }) _process.Kill(); } catch { /* gone */ }
        _process?.Dispose();
        _process = null;
        _fallback?.Dispose();
        _fallback = null;
    }

    /// <summary>For screenshots: show a still picture in every preview.</summary>
    public void ShowStill(BitmapSource image)
    {
        EnsureBitmap(image.PixelWidth, image.PixelHeight);
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        Bitmap!.WritePixels(new Int32Rect(0, 0, image.PixelWidth, image.PixelHeight), pixels, stride, 0);
    }

    public void Dispose() => Stop();
}

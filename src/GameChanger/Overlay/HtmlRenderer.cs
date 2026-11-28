using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace GameChanger.Overlay;

/// <summary>
/// Renders a local HTML page with Edge (WebView2) in a hidden window and captures it as PNG with
/// a transparent background.
///
/// Replay mode (exports): the page's clock is replaced before any of its scripts run. Date, Date.now(),
/// performance.now(), setTimeout/setInterval and requestAnimationFrame all follow a virtual clock that
/// starts at the real time the footage was recorded and only moves when <see cref="AdvanceAsync"/> is
/// called. A body-cam style timer therefore shows the time of the recording, frame by frame.
///
/// Live mode (preview): the page runs normally.
/// Must be used on the UI thread.
/// </summary>
public sealed class HtmlRenderer : IDisposable
{
    private static Task<CoreWebView2Environment>? _environment;

    private readonly Window _host;
    private readonly WebView2 _view;

    public int PixelWidth { get; }
    public int PixelHeight { get; }

    private HtmlRenderer(Window host, WebView2 view, int width, int height)
    {
        _host = host;
        _view = view;
        PixelWidth = width;
        PixelHeight = height;
    }

    private static Task<CoreWebView2Environment> Environment()
    {
        return _environment ??= CoreWebView2Environment.CreateAsync(
            browserExecutableFolder: null,
            userDataFolder: Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "GameChanger", "WebView2"),
            options: new CoreWebView2EnvironmentOptions(
                // Keep rendering while the window is hidden off-screen.
                "--disable-features=CalculateNativeWinOcclusion --disable-background-timer-throttling " +
                "--disable-renderer-backgrounding --disable-backgrounding-occluded-windows --allow-file-access-from-files"));
    }

    /// <param name="replayStartUtc">Real time to start the page's clock at (replay mode), or null for live mode.</param>
    public static async Task<HtmlRenderer> CreateAsync(int pixelWidth, int pixelHeight, DateTime? replayStartUtc)
    {
        pixelWidth = Math.Clamp(pixelWidth, 16, 7680);
        pixelHeight = Math.Clamp(pixelHeight, 16, 4320);

        var view = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        var host = new Window
        {
            Title = "GameChanger overlay renderer",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = false,
            Left = SystemParameters.VirtualScreenLeft - pixelWidth - 200,
            Top = SystemParameters.VirtualScreenTop,
            Content = view,
        };
        host.Show();

        // Size the page in physical pixels regardless of Windows display scaling.
        var dpi = VisualTreeHelper.GetDpi(host);
        host.Width = view.Width = pixelWidth / dpi.DpiScaleX;
        host.Height = view.Height = pixelHeight / dpi.DpiScaleY;

        await view.EnsureCoreWebView2Async(await Environment());
        var core = view.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDevToolsEnabled = false;

        if (replayStartUtc is { } start)
        {
            var epochMs = (start - DateTime.UnixEpoch).TotalMilliseconds;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(
                ClockScript.Replace("__START__", epochMs.ToString("F0", CultureInfo.InvariantCulture)));
        }
        return new HtmlRenderer(host, view, pixelWidth, pixelHeight);
    }

    /// <summary>Opens a local file (or URL) and waits until it has loaded.</summary>
    public async Task LoadAsync(string pathOrUrl)
    {
        var uri = File.Exists(pathOrUrl) ? new Uri(Path.GetFullPath(pathOrUrl)).AbsoluteUri : pathOrUrl;
        var done = new TaskCompletionSource<bool>();
        void OnDone(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        _view.CoreWebView2.NavigationCompleted += OnDone;
        try
        {
            _view.CoreWebView2.Navigate(uri);
            var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(15)));
            if (finished != done.Task || !done.Task.Result)
                throw new InvalidOperationException($"Couldn't load {pathOrUrl}");
        }
        finally
        {
            _view.CoreWebView2.NavigationCompleted -= OnDone;
        }
        await Task.Delay(400); // fonts, images, first paint
    }

    /// <summary>Replay mode: moves the page's clock forward and runs whatever timers became due.</summary>
    public Task AdvanceAsync(double milliseconds) =>
        _view.CoreWebView2.ExecuteScriptAsync(
            $"window.__gcAdvance && window.__gcAdvance({milliseconds.ToString("F3", CultureInfo.InvariantCulture)})");

    /// <summary>Captures what the page shows now as a PNG (transparent where the page is).</summary>
    public async Task<byte[]> CaptureAsync()
    {
        // Give the page a moment to paint what the last script run changed.
        await Task.Delay(35);
        using var ms = new MemoryStream();
        await _view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, ms);
        return ms.ToArray();
    }

    public void Dispose()
    {
        try { _view.Dispose(); } catch { /* already gone */ }
        try { _host.Close(); } catch { /* already closed */ }
    }

    /// <summary>
    /// Injected before the page's own scripts. Replaces the page's sense of time with a clock that
    /// only moves when GameChanger advances it.
    /// </summary>
    private const string ClockScript = """
        (() => {
          let now = __START__;
          const RealDate = Date;
          const perfStart = now;
          function FakeDate(...args) {
            if (!(this instanceof FakeDate)) return new RealDate(now).toString();
            return args.length ? new RealDate(...args) : new RealDate(now);
          }
          FakeDate.prototype = RealDate.prototype;
          FakeDate.now = () => now;
          FakeDate.UTC = RealDate.UTC;
          FakeDate.parse = RealDate.parse;
          window.Date = FakeDate;
          try { performance.now = () => now - perfStart; } catch (e) {}

          const timers = new Map();
          let nextId = 1;
          const add = (fn, delay, args, repeat) => {
            const d = Math.max(0, Number(delay) || 0);
            const id = nextId++;
            timers.set(id, { fn, at: now + d, delay: d, args, repeat });
            return id;
          };
          window.setTimeout = (fn, d, ...a) => add(fn, d, a, false);
          window.setInterval = (fn, d, ...a) => add(fn, d, a, true);
          window.clearTimeout = window.clearInterval = id => timers.delete(id);

          let rafs = new Map();
          let rafId = 1;
          window.requestAnimationFrame = fn => { const id = rafId++; rafs.set(id, fn); return id; };
          window.cancelAnimationFrame = id => rafs.delete(id);

          const run = t => {
            try { typeof t.fn === 'function' ? t.fn(...t.args) : (0, eval)(String(t.fn)); } catch (e) { console.error(e); }
          };

          window.__gcAdvance = ms => {
            const target = now + ms;
            for (let guard = 0; guard < 100000; guard++) {
              let nextIdFound = null, next = null;
              for (const [id, t] of timers) if (t.at <= target && (!next || t.at < next.at)) { next = t; nextIdFound = id; }
              if (!next) break;
              now = Math.max(now, next.at);
              if (next.repeat) next.at += Math.max(1, next.delay); else timers.delete(nextIdFound);
              run(next);
            }
            now = target;
            const frame = [...rafs.values()];
            rafs = new Map();
            for (const f of frame) { try { f(now - perfStart); } catch (e) { console.error(e); } }
          };
        })();
        """;
}

using System.Reflection;
using System.Windows.Threading;
using GameChanger.Core;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace GameChanger.Ui;

/// <summary>The notification-area icon: shows recording state, quick actions and "clip saved" pop-ups.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly Engine _engine;
    private readonly Dispatcher _dispatcher;
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _idleIcon;
    private readonly Drawing.Icon _recIcon;
    private readonly Forms.ToolStripMenuItem _recordItem;
    private readonly Forms.ToolStripMenuItem _clipItem;
    private string? _lastClipPath;

    public event Action? OpenRequested;
    public event Action? MiniRequested;
    public event Action? ExitRequested;

    public TrayIcon(Engine engine, Dispatcher dispatcher)
    {
        _engine = engine;
        _dispatcher = dispatcher;
        _idleIcon = LoadIcon("idle.ico");
        _recIcon = LoadIcon("rec.ico");

        var menu = new Forms.ContextMenuStrip();
        var open = new Forms.ToolStripMenuItem("Open GameChanger", null, (_, _) => OpenRequested?.Invoke())
        {
            Font = new Drawing.Font(Forms.Control.DefaultFont, Drawing.FontStyle.Bold),
        };
        _recordItem = new Forms.ToolStripMenuItem("Record now", null, async (_, _) =>
        {
            if (_engine.IsRecording) await _engine.StopManualAsync();
            else await _engine.StartManualAsync("Desktop");
        });
        _clipItem = new Forms.ToolStripMenuItem("Save clip", null, (_, _) => _engine.SaveClip(FirstClipSeconds()));
        var mini = new Forms.ToolStripMenuItem("Mini mode", null, (_, _) => MiniRequested?.Invoke());
        var clipsFolder = new Forms.ToolStripMenuItem("Open clips folder", null, (_, _) =>
        {
            Directory.CreateDirectory(_engine.Config.ClipsFolder);
            Shell.Open(_engine.Config.ClipsFolder);
        });
        var exit = new Forms.ToolStripMenuItem("Exit", null, (_, _) => ExitRequested?.Invoke());

        menu.Items.AddRange(new Forms.ToolStripItem[]
        {
            open, mini, new Forms.ToolStripSeparator(), _recordItem, _clipItem, clipsFolder, new Forms.ToolStripSeparator(), exit,
        });
        menu.Opening += (_, _) => RefreshMenu();

        _icon = new Forms.NotifyIcon
        {
            Icon = _idleIcon,
            Text = "GameChanger",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) OpenRequested?.Invoke();
        };
        _icon.BalloonTipClicked += (_, _) =>
        {
            if (_lastClipPath != null) Shell.ShowInFolder(_lastClipPath);
            else OpenRequested?.Invoke();
        };

        _engine.StateChanged += () => _dispatcher.BeginInvoke(RefreshState);
        _engine.ClipSaved += path => _dispatcher.BeginInvoke(() =>
        {
            _lastClipPath = path;
            Notify("Clip saved", Path.GetFileName(path));
        });
        RefreshState();
    }

    private int FirstClipSeconds() =>
        _engine.Config.Hotkeys.FirstOrDefault(h => h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase))?.Seconds ?? 30;

    private void RefreshMenu()
    {
        _recordItem.Text = _engine.IsRecording ? "Stop recording" : "Record now";
        _clipItem.Enabled = _engine.IsRecording;
        var s = FirstClipSeconds();
        _clipItem.Text = $"Save clip (last {(s >= 60 && s % 60 == 0 ? $"{s / 60} min" : $"{s}s")})";
    }

    private void RefreshState()
    {
        var recording = _engine.IsRecording;
        _icon.Icon = recording ? _recIcon : _idleIcon;
        var text = recording ? $"GameChanger - recording {_engine.RecordingName}" : "GameChanger - waiting for a game";
        _icon.Text = text.Length > 63 ? text[..63] : text;
        RefreshMenu();
    }

    /// <summary>Shows a Windows notification. Clicking a "clip saved" one opens its folder.</summary>
    public void Notify(string title, string text, bool forClip = true)
    {
        if (!forClip) _lastClipPath = null;
        _icon.ShowBalloonTip(3000, title, text, Forms.ToolTipIcon.Info);
    }

    private static Drawing.Icon LoadIcon(string name)
    {
        var asm = Assembly.GetExecutingAssembly();
        var resource = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
        if (resource != null)
        {
            using var stream = asm.GetManifestResourceStream(resource)!;
            return new Drawing.Icon(stream);
        }
        return Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _idleIcon.Dispose();
        _recIcon.Dispose();
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Watch;

/// <summary>Finds a running game's main window, for window capture.</summary>
public static class GameWindow
{
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    /// <summary>The game's main window if it's visible and big enough to be the game (not a splash screen), else zero.</summary>
    public static IntPtr Find(GameConfig game)
    {
        var rx = Glob.ToRegex(game.Process);
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (!rx.IsMatch(p.ProcessName)) continue;
                var h = p.MainWindowHandle;
                if (h == IntPtr.Zero || !IsWindowVisible(h)) continue;
                var (w, hgt) = ClientSize(h);
                long area = (long)w * hgt;
                if (w >= 640 && hgt >= 360 && area > bestArea) { best = h; bestArea = area; }
            }
            catch { /* exited or access denied */ }
            finally { p.Dispose(); }
        }
        return best;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder text, int max);

    /// <summary>Open app windows big enough to record, for picking one in Settings: (process name, window title).</summary>
    public static List<(string Process, string Title)> OpenWindows()
    {
        var list = new List<(string, string)>();
        var self = Environment.ProcessId;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.Id == self) continue;
                var h = p.MainWindowHandle;
                if (h == IntPtr.Zero || !IsWindowVisible(h)) continue;
                var (w, hgt) = ClientSize(h);
                if (w < 320 || hgt < 200) continue;
                var sb = new System.Text.StringBuilder(256);
                GetWindowText(h, sb, sb.Capacity);
                var title = sb.ToString();
                if (title.Length == 0) continue;
                list.Add((p.ProcessName, title));
            }
            catch { /* exited or access denied */ }
            finally { p.Dispose(); }
        }
        return list.OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static bool IsAlive(IntPtr h) => h != IntPtr.Zero && IsWindow(h);

    public static (int Width, int Height) ClientSize(IntPtr h) =>
        GetClientRect(h, out var r) ? (r.Right - r.Left, r.Bottom - r.Top) : (0, 0);
}

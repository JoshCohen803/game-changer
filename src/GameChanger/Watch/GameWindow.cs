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

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    private delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    /// <summary>pid -> (parent pid, exe name without .exe) for every running process.</summary>
    private static Dictionary<uint, (uint Parent, string Name)> ProcessTree()
    {
        var map = new Dictionary<uint, (uint, string)>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new ProcessEntry { dwSize = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
                map[e.th32ProcessID] = (e.th32ParentProcessID, Path.GetFileNameWithoutExtension(e.szExeFile));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    /// <summary>
    /// The game's window: the largest visible top-level window of a process that matches the game,
    /// or of any process it started. Launchers like FiveM.exe run the actual game in a child process
    /// (FiveM_b3258_GTAProcess), so the children count too. Zero if there isn't one yet.
    /// </summary>
    public static IntPtr Find(GameConfig game)
    {
        var rx = Glob.ToRegex(game.Process);
        var tree = ProcessTree();
        var pids = new HashSet<uint>(tree.Where(p => rx.IsMatch(p.Value.Name)).Select(p => p.Key));
        if (pids.Count == 0) return IntPtr.Zero;
        // Add descendants (a few levels is plenty).
        for (int depth = 0; depth < 4; depth++)
            foreach (var (pid, info) in tree)
                if (pids.Contains(info.Parent) && info.Parent != 0) pids.Add(pid);

        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(h)) return true;
            if (GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true; // dialogs, popups
            if ((GetWindowLong(h, -20 /* GWL_EXSTYLE */) & 0x80 /* WS_EX_TOOLWINDOW */) != 0) return true;
            var (w, hgt) = ClientSize(h);
            long area = (long)w * hgt;
            // Game-sized windows only: skips launcher splash screens (FiveM shows one before the game window).
            if (w >= 1280 && hgt >= 720 && area > bestArea) { best = h; bestArea = area; }
            return true;
        }, IntPtr.Zero);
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

using System.Runtime.InteropServices;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Input;

/// <summary>
/// System-wide hotkeys via Win32 RegisterHotKey. They fire while a game has focus,
/// and a Stream Deck "Hotkey" action can send the same combos.
/// </summary>
public sealed class GlobalHotkeys : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int WM_QUIT = 0x0012;
    private const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_WIN = 0x8, MOD_NOREPEAT = 0x4000;

    private readonly Thread _thread;
    private uint _threadId;

    public GlobalHotkeys(IReadOnlyList<HotkeyConfig> hotkeys, Action<HotkeyConfig> onPressed)
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(hotkeys, onPressed, ready)) { IsBackground = true, Name = "Hotkeys" };
        _thread.Start();
        ready.Wait();
    }

    private void Run(IReadOnlyList<HotkeyConfig> hotkeys, Action<HotkeyConfig> onPressed, ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        var registered = new List<int>();

        for (int i = 0; i < hotkeys.Count; i++)
        {
            var h = hotkeys[i];
            if (!TryParse(h.Keys, out var mods, out var vk))
            {
                Log.Warn($"Hotkey \"{h.Keys}\" isn't recognised; skipped.");
                continue;
            }
            int id = i + 1;
            if (RegisterHotKey(IntPtr.Zero, id, mods | MOD_NOREPEAT, vk))
            {
                registered.Add(id);
                var what = h.Action.Equals("clip", StringComparison.OrdinalIgnoreCase) ? $"save last {h.Seconds}s" : h.Action;
                Log.Info($"Hotkey {h.Keys} -> {what}");
            }
            else
            {
                Log.Warn($"Hotkey {h.Keys} is already used by another app; skipped.");
            }
        }
        ready.Set();

        while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.message != WM_HOTKEY) continue;
            int index = (int)msg.wParam - 1;
            if (index >= 0 && index < hotkeys.Count)
            {
                var h = hotkeys[index];
                ThreadPool.QueueUserWorkItem(_ => onPressed(h));
            }
        }

        foreach (var id in registered) UnregisterHotKey(IntPtr.Zero, id);
    }

    public static bool TryParse(string text, out uint modifiers, out uint vk)
    {
        modifiers = 0;
        vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var part = raw.ToUpperInvariant();
            switch (part)
            {
                case "CTRL" or "CONTROL": modifiers |= MOD_CONTROL; continue;
                case "ALT": modifiers |= MOD_ALT; continue;
                case "SHIFT": modifiers |= MOD_SHIFT; continue;
                case "WIN" or "WINDOWS": modifiers |= MOD_WIN; continue;
            }
            if (vk != 0) return false; // only one non-modifier key
            vk = KeyCode(part);
            if (vk == 0) return false;
        }
        return vk != 0;
    }

    private static uint KeyCode(string key)
    {
        if (key.Length == 1 && key[0] is >= 'A' and <= 'Z' or >= '0' and <= '9') return key[0];
        if (key.Length >= 2 && key[0] == 'F' && int.TryParse(key[1..], out var f) && f is >= 1 and <= 24)
            return (uint)(0x70 + f - 1);
        if (key.StartsWith("NUMPAD") && int.TryParse(key[6..], out var np) && np is >= 0 and <= 9)
            return (uint)(0x60 + np);
        return key switch
        {
            "PRINTSCREEN" or "PRTSC" => 0x2C,
            "PAUSE" => 0x13,
            "SCROLLLOCK" => 0x91,
            "INSERT" or "INS" => 0x2D,
            "DELETE" or "DEL" => 0x2E,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            _ => 0,
        };
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(TimeSpan.FromSeconds(2));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX;
        public int ptY;
        public uint lPrivate;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostThreadMessage(uint idThread, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}

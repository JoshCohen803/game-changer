using System.Runtime.InteropServices;

namespace GameChanger.Input;

/// <summary>
/// A key or key combo that is checked by polling (GetAsyncKeyState), not registered as a hotkey,
/// so the key still reaches the game and voice chat. Used for push-to-talk on audio tracks.
/// Accepts things like "N", "CapsLock", "Mouse4", "Ctrl+B", "Alt", and several separated by commas
/// ("N, NumpadMinus"): holding any one of them counts.
/// </summary>
public sealed class KeyState
{
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);

    private readonly int[][] _combos;
    public string Text { get; }

    private KeyState(string text, int[][] combos) { Text = text; _combos = combos; }

    /// <summary>True while any of the keys (or key combos) is held.</summary>
    public bool IsDown
    {
        get
        {
            foreach (var combo in _combos)
            {
                bool all = true;
                foreach (var k in combo)
                    if ((GetAsyncKeyState(k) & 0x8000) == 0) { all = false; break; }
                if (all) return true;
            }
            return false;
        }
    }

    /// <summary>Splits "N, Ctrl+B" into its separate keys.</summary>
    public static List<string> Split(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>Parses the keys; ones it doesn't recognize are skipped. Null if none are usable.</summary>
    public static KeyState? Parse(string? text)
    {
        var combos = new List<int[]>();
        foreach (var part in Split(text))
        {
            var keys = new List<int>();
            foreach (var raw in part.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var k = Code(raw.ToUpperInvariant().Replace(" ", ""));
                if (k == 0) { keys.Clear(); break; }
                keys.Add(k);
            }
            if (keys.Count > 0) combos.Add(keys.ToArray());
        }
        return combos.Count == 0 ? null : new KeyState(text!.Trim(), combos.ToArray());
    }

    /// <summary>The name to show and save for a virtual-key code (matches what Parse accepts).</summary>
    public static string Name(int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => "Ctrl",
        0x12 or 0xA4 or 0xA5 => "Alt",
        0x10 or 0xA0 or 0xA1 => "Shift",
        0x5B or 0x5C => "Win",
        0x04 => "Mouse3",
        0x05 => "Mouse4",
        0x06 => "Mouse5",
        0x14 => "CapsLock",
        0x09 => "Tab",
        0x20 => "Space",
        0xC0 => "Backtick",
        0x13 => "Pause",
        0x91 => "ScrollLock",
        0x2D => "Insert",
        0x2E => "Delete",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Numpad{vk - 0x60}",
        0x6A => "NumpadMultiply",
        0x6B => "NumpadPlus",
        0x6D => "NumpadMinus",
        0x6E => "NumpadDot",
        0x6F => "NumpadDivide",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        _ => $"Key{vk}",
    };

    private static int Code(string k)
    {
        if (k.Length == 1 && (k[0] is >= 'A' and <= 'Z' or >= '0' and <= '9')) return k[0];
        if (k.Length >= 2 && k[0] == 'F' && int.TryParse(k[1..], out var f) && f is >= 1 and <= 24) return 0x6F + f;
        if (k.StartsWith("NUMPAD") && int.TryParse(k[6..], out var n) && n is >= 0 and <= 9) return 0x60 + n;
        switch (k)
        {
            case "NUMPADMULTIPLY" or "NUMPAD*": return 0x6A;
            case "NUMPADPLUS" or "NUMPAD+": return 0x6B;
            case "NUMPADMINUS" or "NUMPAD-": return 0x6D;
            case "NUMPADDOT" or "NUMPAD.": return 0x6E;
            case "NUMPADDIVIDE" or "NUMPAD/": return 0x6F;
        }
        if (k.StartsWith("KEY") && int.TryParse(k[3..], out var raw) && raw is > 0 and < 256) return raw;
        return k switch
        {
            "CTRL" or "CONTROL" => 0x11,
            "ALT" => 0x12,
            "SHIFT" => 0x10,
            "WIN" or "WINDOWS" => 0x5B,
            "MOUSE3" or "MIDDLEMOUSE" => 0x04,
            "MOUSE4" or "XBUTTON1" => 0x05,
            "MOUSE5" or "XBUTTON2" => 0x06,
            "CAPSLOCK" or "CAPS" => 0x14,
            "TAB" => 0x09,
            "SPACE" => 0x20,
            "BACKTICK" or "`" or "TILDE" or "~" => 0xC0,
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
}

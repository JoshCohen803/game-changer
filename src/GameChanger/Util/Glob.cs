using System.Text.RegularExpressions;

namespace GameChanger.Util;

public static class Glob
{
    /// <summary>Builds a case-insensitive matcher for a process name pattern with * and ? wildcards.</summary>
    public static Regex ToRegex(string pattern)
    {
        pattern = pattern.Trim();
        if (pattern.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            pattern = pattern[..^4];
        var body = Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".");
        return new Regex($"^{body}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static string SafeFileName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "Session" : clean;
    }
}

using System.Globalization;

namespace GameChanger.Recording;

/// <summary>A session segment file and its place on the session timeline (seconds).</summary>
public sealed record Segment(string Path, double Start, double? End)
{
    public bool InProgress => End is null;
}

public static class SegmentList
{
    public const string CsvName = "segments.csv";

    /// <summary>
    /// Reads FFmpeg's segments.csv (finished segments) and adds the segment still being written.
    /// </summary>
    public static List<Segment> Load(string folder)
    {
        var finished = new Dictionary<string, (double Start, double End)>(StringComparer.OrdinalIgnoreCase);
        var csv = System.IO.Path.Combine(folder, CsvName);
        if (File.Exists(csv))
        {
            using var fs = new FileStream(csv, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                var parts = line.Split(',');
                if (parts.Length < 3) continue;
                if (!double.TryParse(parts[^2], NumberStyles.Float, CultureInfo.InvariantCulture, out var start)) continue;
                if (!double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var end)) continue;
                var name = System.IO.Path.GetFileName(string.Join(',', parts[..^2]).Trim('"'));
                finished[name] = (start, end);
            }
        }

        var result = new List<Segment>();
        double lastEnd = 0;
        foreach (var file in Directory.GetFiles(folder, "seg_*.mkv").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = System.IO.Path.GetFileName(file);
            if (finished.TryGetValue(name, out var t))
            {
                result.Add(new Segment(file, t.Start, t.End));
                lastEnd = t.End;
            }
            else
            {
                result.Add(new Segment(file, lastEnd, null));
            }
        }
        return result;
    }
}

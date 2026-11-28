using System.Globalization;
using System.Text.Json;
using GameChanger.Config;

namespace GameChanger.Recording;

public sealed class SceneMark
{
    /// <summary>Seconds from the start of the clip (or session).</summary>
    public double At { get; set; }
    public string Scene { get; set; } = "";
}

/// <summary>
/// Saved next to each clip as "&lt;clip&gt;.json": when its first frame was recorded (real time)
/// and which scene was active when. Overlay export uses it to replay HTML clocks and scene switches.
/// </summary>
public sealed class ClipInfo
{
    public int Version { get; set; } = 1;
    public string Game { get; set; } = "";
    /// <summary>Real-world time of the clip's first frame.</summary>
    public DateTime StartedAtUtc { get; set; }
    public double LengthSeconds { get; set; }
    public List<SceneMark> Scenes { get; set; } = new();

    public static string PathFor(string clip) => Path.ChangeExtension(clip, ".json");

    public void Save(string clip) =>
        File.WriteAllText(PathFor(clip), JsonSerializer.Serialize(this, AppConfig.JsonOptions));

    public static ClipInfo? Load(string clip)
    {
        var p = PathFor(clip);
        if (!File.Exists(p)) return null;
        try { return JsonSerializer.Deserialize<ClipInfo>(File.ReadAllText(p), AppConfig.JsonOptions); }
        catch { return null; }
    }
}

/// <summary>The session's scene timeline: scenes.csv lines of "seconds,scene name".</summary>
public static class SceneLog
{
    public const string FileName = "scenes.csv";

    public static void Append(string sessionFolder, double seconds, string scene) =>
        File.AppendAllText(Path.Combine(sessionFolder, FileName),
            $"{seconds.ToString("F3", CultureInfo.InvariantCulture)},{scene.Replace(',', ' ').Replace('\n', ' ')}{Environment.NewLine}");

    public static List<SceneMark> Load(string sessionFolder)
    {
        var list = new List<SceneMark>();
        var p = Path.Combine(sessionFolder, FileName);
        if (!File.Exists(p)) return list;
        foreach (var line in File.ReadAllLines(p))
        {
            var i = line.IndexOf(',');
            if (i <= 0) continue;
            if (double.TryParse(line[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var t))
                list.Add(new SceneMark { At = t, Scene = line[(i + 1)..] });
        }
        return list.OrderBy(m => m.At).ToList();
    }

    /// <summary>The scene marks that apply to [start, start+length], shifted to clip time (first mark at 0).</summary>
    public static List<SceneMark> Slice(List<SceneMark> marks, double start, double length)
    {
        var result = new List<SceneMark>();
        var before = marks.LastOrDefault(m => m.At <= start);
        if (before != null) result.Add(new SceneMark { At = 0, Scene = before.Scene });
        foreach (var m in marks.Where(m => m.At > start && m.At < start + length))
            result.Add(new SceneMark { At = m.At - start, Scene = m.Scene });
        return result;
    }
}

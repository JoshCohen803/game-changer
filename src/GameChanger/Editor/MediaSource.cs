using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameChanger.Recording;

namespace GameChanger.Editor;

public sealed record TimelineMarker(double At, string Label, bool IsClip);

/// <summary>
/// Something the editor can play: a full session (many segment files played as one) or a single clip.
/// </summary>
public sealed class MediaSource
{
    public bool IsSession { get; private init; }
    /// <summary>Session folder or clip file.</summary>
    public string Location { get; private init; } = "";
    public string Game { get; private init; } = "";
    public string Title { get; private init; } = "";
    public DateTime StartedAtUtc { get; private init; }
    public double Duration { get; private init; }
    public int Width { get; private init; } = 1920;
    public int Height { get; private init; } = 1080;
    /// <summary>Audio track names. For clips the first is usually the "Mix".</summary>
    public IReadOnlyList<string> Tracks { get; private init; } = Array.Empty<string>();
    public IReadOnlyList<TimelineMarker> Markers { get; private init; } = Array.Empty<TimelineMarker>();
    public IReadOnlyList<SceneMark> Scenes { get; private init; } = Array.Empty<SceneMark>();

    private string? _concatList;

    /// <summary>Clips start with a ready-made mix track; sessions don't.</summary>
    /// <summary>
    /// Clips made from more than one track always have the mix first (older clips may not say so by name);
    /// playing only that avoids hearing everything twice.
    /// </summary>
    public bool HasMixTrack => !IsSession && Tracks.Count > 0 &&
        (Tracks[0].Equals("Mix", StringComparison.OrdinalIgnoreCase) || Tracks.Count > 1);

    /// <summary>
    /// The separate audio sources you can mute: every track of a session; for a clip, the tracks
    /// after its mix (or its only track).
    /// </summary>
    public IReadOnlyList<int> SourceTracks => HasMixTrack && Tracks.Count >= 2
        ? Enumerable.Range(1, Tracks.Count - 1).ToList()
        : Enumerable.Range(0, Tracks.Count).ToList();

    /// <summary>FFmpeg input arguments, starting playback at the given time.</summary>
    public IEnumerable<string> InputArgs(double seekTo)
    {
        var ss = Math.Max(0, seekTo).ToString("F3", CultureInfo.InvariantCulture);
        return _concatList != null
            ? new[] { "-ss", ss, "-f", "concat", "-safe", "0", "-i", _concatList }
            : new[] { "-ss", ss, "-i", Location };
    }

    public SessionRef ToSessionRef() => new(Location, Game, Tracks, StartedAtUtc);

    // ---------- opening ----------

    public static async Task<MediaSource> OpenSessionAsync(string folder, string ffmpeg)
    {
        var segments = SegmentList.Load(folder);
        if (segments.Count == 0) throw new InvalidOperationException("This session has no video files.");

        // One list of all segments so FFmpeg can play and seek across them as a single video.
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("ffconcat version 1.0\n");
        foreach (var s in segments)
        {
            sb.Append("file '").Append(s.Path.Replace('\\', '/').Replace("'", @"'\''")).Append("'\n");
            if (s.End is { } end) sb.Append("duration ").Append((end - s.Start).ToString("F3", inv)).Append('\n');
        }
        var list = Path.Combine(Path.GetTempPath(), $"gamechanger_session_{Guid.NewGuid():N}.ffconcat");
        await File.WriteAllTextAsync(list, sb.ToString());

        var probe = await Probe(ffmpeg, segments[0].Path);
        var duration = segments.Max(s => s.End ?? s.Start);
        if (segments[^1].End is null)
        {
            var last = await Probe(ffmpeg, segments[^1].Path);
            duration = segments[^1].Start + last.Duration;
        }

        string game = Path.GetFileName(folder), title = game;
        var startedUtc = Directory.GetCreationTimeUtc(folder);
        var tracks = probe.Tracks;
        var info = Path.Combine(folder, "session.json");
        if (File.Exists(info))
        {
            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(info));
            var root = doc.RootElement;
            if (root.TryGetProperty("game", out var g)) game = g.GetString() ?? game;
            if (root.TryGetProperty("startedAtUtc", out var su) && su.TryGetDateTime(out var u)) startedUtc = DateTime.SpecifyKind(u, DateTimeKind.Utc);
            else if (root.TryGetProperty("startedAt", out var sl) && sl.TryGetDateTime(out var l)) startedUtc = l.ToUniversalTime();
            if (root.TryGetProperty("audioTracks", out var at) && at.ValueKind == JsonValueKind.Array)
            {
                var names = at.EnumerateArray().Select(e => e.GetString() ?? "").ToList();
                if (names.Count == tracks.Count) tracks = names;
            }
            title = $"{game}  ·  {startedUtc.ToLocalTime():dddd, MMM d, h:mm tt}";
        }

        return new MediaSource
        {
            IsSession = true,
            Location = folder,
            Game = game,
            Title = title,
            StartedAtUtc = startedUtc,
            Duration = duration,
            Width = probe.Width,
            Height = probe.Height,
            Tracks = tracks,
            Markers = ReadMarkers(folder),
            Scenes = SceneLog.Load(folder),
            _concatList = list,
        };
    }

    public static async Task<MediaSource> OpenClipAsync(string clip, string ffmpeg)
    {
        var probe = await Probe(ffmpeg, clip);
        var info = ClipInfo.Load(clip);
        var name = Path.GetFileNameWithoutExtension(clip);
        return new MediaSource
        {
            IsSession = false,
            Location = clip,
            Game = info?.Game ?? "",
            Title = name,
            StartedAtUtc = info?.StartedAtUtc ?? File.GetLastWriteTimeUtc(clip).AddSeconds(-probe.Duration),
            Duration = probe.Duration,
            Width = probe.Width,
            Height = probe.Height,
            Tracks = probe.Tracks,
            Scenes = info?.Scenes ?? new List<SceneMark>(),
        };
    }

    private static List<TimelineMarker> ReadMarkers(string folder)
    {
        var list = new List<TimelineMarker>();
        var p = Path.Combine(folder, "markers.csv");
        if (!File.Exists(p)) return list;
        foreach (var line in File.ReadAllLines(p))
        {
            var i = line.IndexOf(',');
            if (i <= 0 || !double.TryParse(line[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var t)) continue;
            var label = line[(i + 1)..];
            list.Add(new TimelineMarker(t, label, label.StartsWith("clip ", StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    // ---------- probing ----------

    public sealed record ProbeResult(double Duration, int Width, int Height, List<string> Tracks);

    public static async Task<ProbeResult> Probe(string ffmpeg, string file)
    {
        var r = await Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-i", file }, TimeSpan.FromSeconds(30));
        var err = r.StdErr;
        var dm = Regex.Match(err, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        var duration = dm.Success
            ? int.Parse(dm.Groups[1].Value) * 3600 + int.Parse(dm.Groups[2].Value) * 60 + double.Parse(dm.Groups[3].Value, CultureInfo.InvariantCulture)
            : 0;
        var vm = Regex.Match(err, @"Video:.*?(\d{2,5})x(\d{2,5})");
        int w = vm.Success ? int.Parse(vm.Groups[1].Value) : 1920, h = vm.Success ? int.Parse(vm.Groups[2].Value) : 1080;

        // Audio streams and their titles ("Stream #0:1 ... Audio: ..." then "title : Game").
        var tracks = new List<string>();
        var inAudio = false;
        foreach (var raw in err.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Stream #"))
            {
                inAudio = line.Contains("Audio:");
                if (inAudio) tracks.Add($"Track {tracks.Count + 1}");
                continue;
            }
            // MKV keeps "title"; MP4 keeps "handler_name" (ignore the generic default).
            var isTitle = line.StartsWith("title", StringComparison.OrdinalIgnoreCase);
            var isHandler = line.StartsWith("handler_name", StringComparison.OrdinalIgnoreCase);
            if (inAudio && (isTitle || isHandler))
            {
                var colon = line.IndexOf(':');
                var value = colon > 0 ? line[(colon + 1)..].Trim() : "";
                var generic = value.Length == 0 || value.Equals("SoundHandler", StringComparison.OrdinalIgnoreCase);
                if (!generic && (isTitle || tracks[^1].StartsWith("Track "))) tracks[^1] = value;
            }
        }
        return new ProbeResult(duration, w, h, tracks);
    }
}

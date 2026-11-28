using System.Globalization;
using GameChanger.Recording;

namespace GameChanger.Editor;

/// <summary>
/// Small frames along the timeline. Each is grabbed with a fast seek into the right segment file,
/// a few at a time, and cached so reopening is instant.
/// </summary>
public static class TimelineThumbnails
{
    public static string CacheFolder(MediaSource source) => source.IsSession
        ? Path.Combine(source.Location, ".thumbs")
        : Path.Combine(Path.GetDirectoryName(source.Location)!, ".thumbs", Path.GetFileNameWithoutExtension(source.Location) + "_strip");

    /// <summary>Creates <paramref name="count"/> evenly spaced thumbnails; reports each (index, time, file) as it's ready.</summary>
    public static async Task GenerateAsync(string ffmpeg, MediaSource source, int count, Action<int, double, string> ready, CancellationToken ct)
    {
        if (count <= 0 || source.Duration <= 0) return;
        var folder = Directory.CreateDirectory(CacheFolder(source));
        try { folder.Attributes |= FileAttributes.Hidden; } catch { /* cosmetic */ }

        var segments = source.IsSession ? SegmentList.Load(source.Location) : null;
        var inv = CultureInfo.InvariantCulture;
        using var gate = new SemaphoreSlim(4, 4);
        var tasks = new List<Task>();

        for (int i = 0; i < count; i++)
        {
            var index = i;
            var t = (i + 0.5) * source.Duration / count;
            var file = Path.Combine(folder.FullName, $"t{count}_{i:D4}.jpg");
            if (File.Exists(file))
            {
                ready(index, t, file);
                continue;
            }

            await gate.WaitAsync(ct);
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    string input = source.Location;
                    double local = t;
                    if (segments != null)
                    {
                        var seg = segments.LastOrDefault(s => s.Start <= t) ?? segments[0];
                        input = seg.Path;
                        local = Math.Max(0, t - seg.Start);
                    }
                    await Ffmpeg.RunAsync(ffmpeg, new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-y",
                        "-ss", local.ToString("F2", inv), "-i", input,
                        "-frames:v", "1", "-vf", "scale=192:-2", "-q:v", "6", file,
                    }, TimeSpan.FromSeconds(20));
                    if (File.Exists(file) && !ct.IsCancellationRequested) ready(index, t, file);
                }
                catch { /* skip this one */ }
                finally { gate.Release(); }
            }, ct));
        }
        try { await Task.WhenAll(tasks); } catch (OperationCanceledException) { }
    }
}

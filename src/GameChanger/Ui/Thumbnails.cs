using System.Globalization;
using System.Text.RegularExpressions;
using GameChanger.Recording;

namespace GameChanger.Ui;

/// <summary>
/// Makes a thumbnail (one frame, 2 s in) and reads the length of each clip with the bundled FFmpeg.
/// Results are cached in a hidden ".thumbs" folder next to the clips.
/// </summary>
internal static class Thumbnails
{
    private static readonly SemaphoreSlim Gate = new(2, 2);

    public sealed record Info(string? ImagePath, double? Seconds);

    public static string CacheFolder(string clipsFolder) => Path.Combine(clipsFolder, ".thumbs");

    public static async Task<Info> GetAsync(string clip, string? ffmpeg)
    {
        var folder = CacheFolder(Path.GetDirectoryName(clip)!);
        var name = Path.GetFileNameWithoutExtension(clip);
        var jpg = Path.Combine(folder, name + ".jpg");
        var len = Path.Combine(folder, name + ".len");

        if (File.Exists(jpg) && File.Exists(len) && File.GetLastWriteTimeUtc(jpg) >= File.GetLastWriteTimeUtc(clip))
            return new Info(jpg, ReadSeconds(len));
        if (ffmpeg is null) return new Info(null, null);

        await Gate.WaitAsync();
        try
        {
            var dir = Directory.CreateDirectory(folder);
            try { dir.Attributes |= FileAttributes.Hidden; } catch { /* cosmetic */ }

            var result = await Ffmpeg.RunAsync(ffmpeg, new[]
            {
                "-hide_banner", "-y", "-ss", "2", "-i", clip, "-frames:v", "1",
                "-vf", "scale=544:-2", "-q:v", "3", jpg,
            }, TimeSpan.FromSeconds(30));

            if (!File.Exists(jpg))
            {
                // Clip shorter than 2 s: take the first frame instead.
                await Ffmpeg.RunAsync(ffmpeg, new[]
                {
                    "-hide_banner", "-y", "-i", clip, "-frames:v", "1", "-vf", "scale=544:-2", "-q:v", "3", jpg,
                }, TimeSpan.FromSeconds(30));
            }

            var m = Regex.Match(result.StdErr, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            double? seconds = null;
            if (m.Success)
            {
                seconds = int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60
                          + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                await File.WriteAllTextAsync(len, seconds.Value.ToString("F2", CultureInfo.InvariantCulture));
            }
            return new Info(File.Exists(jpg) ? jpg : null, seconds);
        }
        catch
        {
            return new Info(null, null);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static void Delete(string clip)
    {
        var folder = CacheFolder(Path.GetDirectoryName(clip)!);
        var name = Path.GetFileNameWithoutExtension(clip);
        foreach (var ext in new[] { ".jpg", ".len" })
        {
            try { File.Delete(Path.Combine(folder, name + ext)); } catch { /* gone */ }
        }
    }

    private static double? ReadSeconds(string path) =>
        double.TryParse(File.ReadAllText(path), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
}

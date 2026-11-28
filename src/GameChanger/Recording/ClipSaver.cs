using System.Globalization;
using System.Text;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Recording;

/// <summary>
/// Saves the last N seconds of the running session as an MP4 by joining segment files
/// with stream copy (no video re-encode). Track 1 of the clip is a stereo mix of all
/// tracks so it plays correctly in Drive/Discord; the separate tracks follow it.
/// </summary>
public static class ClipSaver
{
    public static async Task<string?> SaveAsync(AppConfig config, string ffmpeg, SessionRecorder session, int seconds, string label = "")
    {
        var now = session.CurrentTimeSeconds;
        if (now < 1)
        {
            Log.Warn("Nothing recorded yet; clip skipped.");
            return null;
        }

        var segments = SegmentList.Load(session.Folder);
        if (segments.Count == 0)
        {
            Log.Warn("No segment files found yet; clip skipped.");
            return null;
        }

        var windowStart = Math.Max(0, now - seconds);
        var length = now - windowStart;
        var picked = segments.Where(s => (s.End ?? double.MaxValue) > windowStart).ToList();
        if (picked.Count == 0) picked.Add(segments[^1]);

        Directory.CreateDirectory(config.ClipsFolder);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var name = string.IsNullOrWhiteSpace(label) ? $"{(int)Math.Round(length)}s" : Glob.SafeFileName(label);
        var output = Path.Combine(config.ClipsFolder, $"{stamp}_{Glob.SafeFileName(session.GameName)}_{name}.mp4");
        var listFile = Path.Combine(Path.GetTempPath(), $"gamechanger_clip_{Guid.NewGuid():N}.ffconcat");

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("ffconcat version 1.0\n");
        for (int i = 0; i < picked.Count; i++)
        {
            sb.Append("file '").Append(Escape(picked[i].Path)).Append("'\n");
            if (i == 0)
            {
                var inpoint = windowStart - picked[0].Start;
                if (inpoint > 0.05) sb.Append("inpoint ").Append(inpoint.ToString("F3", inv)).Append('\n');
            }
        }
        await File.WriteAllTextAsync(listFile, sb.ToString());

        var n = session.TrackNames.Count;
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-fflags", "+genpts+discardcorrupt",
            "-f", "concat", "-safe", "0", "-i", listFile,
            "-t", length.ToString("F3", inv),
        };

        if (n >= 2)
        {
            var inputs = string.Concat(Enumerable.Range(0, n).Select(i => $"[0:a:{i}]"));
            args.AddRange(new[]
            {
                "-filter_complex", $"{inputs}amix=inputs={n}:normalize=0:duration=longest[mix]",
                "-map", "0:v:0", "-map", "[mix]", "-map", "0:a",
                "-c:v", "copy", "-c:a", "copy", "-c:a:0", "aac", "-b:a:0", "192k",
                "-metadata:s:a:0", "title=Mix", "-disposition:a:0", "default",
            });
            for (int i = 0; i < n; i++)
            {
                args.AddRange(new[]
                {
                    $"-metadata:s:a:{i + 1}", $"title={session.TrackNames[i]}",
                    $"-disposition:a:{i + 1}", "0",
                });
            }
        }
        else if (n == 1)
        {
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a:0", "-c", "copy" });
        }
        else
        {
            args.AddRange(new[] { "-map", "0:v:0", "-c", "copy" });
        }

        args.AddRange(new[] { "-movflags", "+faststart", output });

        try
        {
            var result = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(5));
            if (result.ExitCode != 0 || !File.Exists(output))
            {
                Log.Error($"Clip failed (code {result.ExitCode}): {result.StdErr.Trim()}");
                return null;
            }
            if (!string.IsNullOrWhiteSpace(result.StdErr))
                Log.Warn($"Clip saved with FFmpeg warnings: {result.StdErr.Trim()}");

            try
            {
                new ClipInfo
                {
                    Game = session.GameName,
                    StartedAtUtc = session.StartedAtUtc.AddSeconds(windowStart),
                    LengthSeconds = length,
                    Scenes = SceneLog.Slice(SceneLog.Load(session.Folder), windowStart, length),
                }.Save(output);
            }
            catch (Exception ex) { Log.Warn($"Couldn't write clip info: {ex.Message}"); }

            var mb = new FileInfo(output).Length / 1024.0 / 1024.0;
            Log.Ok($"Clip saved: {Path.GetFileName(output)} ({length:F0}s, {mb:F0} MB)");
            return output;
        }
        finally
        {
            try { File.Delete(listFile); } catch { /* temp file */ }
        }
    }

    private static string Escape(string path) => path.Replace('\\', '/').Replace("'", @"'\''");
}

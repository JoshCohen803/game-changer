using System.Globalization;
using System.Text;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Recording;

/// <summary>What ClipSaver needs to know about a session (running or finished).</summary>
public sealed record SessionRef(string Folder, string Game, IReadOnlyList<string> Tracks, DateTime StartedAtUtc);

/// <summary>
/// Saves part of a session as an MP4 by joining segment files with stream copy (no video re-encode).
/// Track 1 of the clip is a stereo mix of the tracks so it plays correctly in Drive/Discord;
/// the separate tracks follow it. Also trims existing clips.
/// </summary>
public static class ClipSaver
{
    /// <summary>Hotkey clip: the last N seconds of the running session.</summary>
    public static Task<string?> SaveAsync(AppConfig config, string ffmpeg, SessionRecorder session, int seconds, string label = "")
    {
        var now = session.CurrentTimeSeconds;
        if (now < 1)
        {
            Log.Warn("Nothing recorded yet; clip skipped.");
            return Task.FromResult<string?>(null);
        }
        var start = Math.Max(0, now - seconds);
        var s = new SessionRef(session.Folder, session.GameName, session.TrackNames, session.StartedAtUtc);
        return SaveRangeAsync(config, ffmpeg, s, start, now, label, excludeFromMix: null);
    }

    /// <summary>Saves [start, end] (seconds into the session) as a clip.</summary>
    /// <param name="excludeFromMix">Track indexes left out of the mixed track (they're still kept as separate tracks).</param>
    public static async Task<string?> SaveRangeAsync(AppConfig config, string ffmpeg, SessionRef session, double start, double end,
        string label, ISet<int>? excludeFromMix)
    {
        var segments = SegmentList.Load(session.Folder);
        if (segments.Count == 0)
        {
            Log.Warn("No segment files found; clip skipped.");
            return null;
        }
        start = Math.Max(0, start);
        var length = end - start;
        if (length < 0.5)
        {
            Log.Warn("Clip is too short.");
            return null;
        }

        var picked = segments.Where(s => (s.End ?? double.MaxValue) > start && s.Start < end).ToList();
        if (picked.Count == 0) picked.Add(segments[^1]);

        Directory.CreateDirectory(config.ClipsFolder);
        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var name = string.IsNullOrWhiteSpace(label) ? $"{(int)Math.Round(length)}s" : Glob.SafeFileName(label);
        var output = UniquePath(Path.Combine(config.ClipsFolder, $"{stamp}_{Glob.SafeFileName(session.Game)}_{name}.mp4"));
        var listFile = Path.Combine(Path.GetTempPath(), $"gamechanger_clip_{Guid.NewGuid():N}.ffconcat");

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("ffconcat version 1.0\n");
        for (int i = 0; i < picked.Count; i++)
        {
            sb.Append("file '").Append(Escape(picked[i].Path)).Append("'\n");
            if (i == 0)
            {
                var inpoint = start - picked[0].Start;
                if (inpoint > 0.05) sb.Append("inpoint ").Append(inpoint.ToString("F3", inv)).Append('\n');
            }
        }
        await File.WriteAllTextAsync(listFile, sb.ToString());

        var n = session.Tracks.Count;
        var included = Enumerable.Range(0, n).Where(i => excludeFromMix?.Contains(i) != true).ToList();
        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-fflags", "+genpts+discardcorrupt",
            "-f", "concat", "-safe", "0", "-i", listFile,
            "-t", length.ToString("F3", inv),
        };

        if (n >= 2 && included.Count >= 1)
        {
            var mix = included.Count == 1
                ? $"[0:a:{included[0]}]anull[mix]"
                : $"{string.Concat(included.Select(i => $"[0:a:{i}]"))}amix=inputs={included.Count}:normalize=0:duration=longest[mix]";
            args.AddRange(new[]
            {
                "-filter_complex", mix,
                "-map", "0:v:0", "-map", "[mix]", "-map", "0:a",
                "-c:v", "copy", "-c:a", "copy", "-c:a:0", "aac", "-b:a:0", "192k",
                "-metadata:s:a:0", "title=Mix", "-metadata:s:a:0", "handler_name=Mix", "-disposition:a:0", "default",
            });
            for (int i = 0; i < n; i++)
            {
                args.AddRange(new[]
                {
                    $"-metadata:s:a:{i + 1}", $"title={session.Tracks[i]}",
                    $"-metadata:s:a:{i + 1}", $"handler_name={session.Tracks[i]}",
                    $"-disposition:a:{i + 1}", "0",
                });
            }
        }
        else if (n >= 1)
        {
            args.AddRange(new[] { "-map", "0:v:0", "-map", "0:a", "-c", "copy" });
        }
        else
        {
            args.AddRange(new[] { "-map", "0:v:0", "-c", "copy" });
        }

        args.AddRange(new[] { "-movflags", "+faststart", output });

        try
        {
            var result = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(10));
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
                    Game = session.Game,
                    StartedAtUtc = session.StartedAtUtc.AddSeconds(start),
                    LengthSeconds = length,
                    Scenes = SceneLog.Slice(SceneLog.Load(session.Folder), start, length),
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

    /// <summary>
    /// Saves part of an existing clip as a new clip. Video is copied (the start lands on the keyframe
    /// just before). When tracks are left out, the clip's mix is rebuilt from the remaining tracks;
    /// all separate tracks are still kept.
    /// </summary>
    /// <param name="trackNames">All of the clip's audio tracks, mix first.</param>
    /// <param name="excludeFromMix">Indexes (1 and up) of tracks to leave out of the new mix.</param>
    public static async Task<string?> TrimClipAsync(string ffmpeg, string clip, double start, double end,
        IReadOnlyList<string>? trackNames = null, ISet<int>? excludeFromMix = null, string label = "")
    {
        var inv = CultureInfo.InvariantCulture;
        var length = end - start;
        if (length < 0.5)
        {
            Log.Warn("Clip is too short.");
            return null;
        }
        var suffix = string.IsNullOrWhiteSpace(label) ? "trim" : Glob.SafeFileName(label);
        var output = UniquePath(Path.Combine(Path.GetDirectoryName(clip)!, $"{Path.GetFileNameWithoutExtension(clip)}_{suffix}.mp4"));

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", start.ToString("F3", inv), "-i", clip, "-t", length.ToString("F3", inv),
        };

        var n = trackNames?.Count ?? 0;
        var separate = Enumerable.Range(1, Math.Max(0, n - 1)).ToList();
        var remixing = excludeFromMix is { Count: > 0 } && separate.Count >= 1;
        if (remixing)
        {
            var included = separate.Where(i => !excludeFromMix!.Contains(i)).ToList();
            if (included.Count == 0)
            {
                Log.Warn("Every audio track is muted; turn at least one back on.");
                return null;
            }
            var mix = included.Count == 1
                ? $"[0:a:{included[0]}]anull[mix]"
                : $"{string.Concat(included.Select(i => $"[0:a:{i}]"))}amix=inputs={included.Count}:normalize=0:duration=longest[mix]";
            args.AddRange(new[] { "-filter_complex", mix, "-map", "0:v:0", "-map", "[mix]" });
            foreach (var i in separate) args.AddRange(new[] { "-map", $"0:a:{i}" });
            args.AddRange(new[]
            {
                "-c:v", "copy", "-c:a", "copy", "-c:a:0", "aac", "-b:a:0", "192k",
                "-metadata:s:a:0", "title=Mix", "-metadata:s:a:0", "handler_name=Mix", "-disposition:a:0", "default",
            });
            for (int k = 0; k < separate.Count; k++)
            {
                var name = trackNames![separate[k]];
                args.AddRange(new[]
                {
                    $"-metadata:s:a:{k + 1}", $"title={name}", $"-metadata:s:a:{k + 1}", $"handler_name={name}",
                    $"-disposition:a:{k + 1}", "0",
                });
            }
        }
        else
        {
            args.AddRange(new[] { "-map", "0", "-c", "copy" });
        }
        args.AddRange(new[] { "-movflags", "+faststart", output });

        var result = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromMinutes(10));
        if (result.ExitCode != 0 || !File.Exists(output))
        {
            Log.Error($"Trim failed: {result.StdErr.Trim()}");
            return null;
        }

        var info = ClipInfo.Load(clip);
        if (info != null)
        {
            new ClipInfo
            {
                Game = info.Game,
                StartedAtUtc = info.StartedAtUtc.AddSeconds(start),
                LengthSeconds = length,
                Scenes = SceneLog.Slice(info.Scenes, start, length),
            }.Save(output);
        }
        Log.Ok($"Clip saved: {Path.GetFileName(output)} ({length:F0}s)");
        return output;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name}-{i}.mp4");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    private static string Escape(string path) => path.Replace('\\', '/').Replace("'", @"'\''");
}

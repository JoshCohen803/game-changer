using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameChanger.Config;
using GameChanger.Recording;
using GameChanger.Util;

namespace GameChanger.Overlay;

/// <summary>
/// Makes "&lt;clip&gt;_overlay.mp4": the clip with its scene's image and HTML sources on top.
/// The raw clip is untouched. Scene switches logged while playing are honoured unless a single
/// scene is chosen. HTML pages are rendered with their clock replayed at the recording's real time.
/// Must be called on the UI thread (HTML rendering uses WebView2).
/// </summary>
public static class OverlayExporter
{
    public sealed record Progress(double Fraction, string Text);

    private sealed class Placement
    {
        public required SourceConfig Source { get; init; }
        public List<(double Start, double End)> Ranges { get; } = new();
        public int X, Y, W, H;
        public string? ConcatList; // HTML: rendered frames
    }

    public static string OutputPathFor(string clip) =>
        Path.Combine(Path.GetDirectoryName(clip)!, Path.GetFileNameWithoutExtension(clip) + "_overlay.mp4");

    /// <param name="sceneOverride">Use this one scene for the whole clip instead of the logged switches.</param>
    /// <param name="encoderOverride">Video encoder to use instead of the configured one (tests use libx264).</param>
    public static async Task<string?> ExportAsync(AppConfig config, string ffmpeg, string clip, string? sceneOverride,
        IProgress<Progress>? progress = null, string? encoderOverride = null, CancellationToken ct = default)
    {
        void Report(double f, string t) => progress?.Report(new Progress(Math.Clamp(f, 0, 1), t));

        // ----- what's in the clip -----
        Report(0, "Reading clip...");
        var probe = await Ffmpeg.RunAsync(ffmpeg, new[] { "-hide_banner", "-i", clip }, TimeSpan.FromSeconds(30));
        var dm = Regex.Match(probe.StdErr, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
        var rm = Regex.Match(probe.StdErr, @"Video:.*?(\d{2,5})x(\d{2,5})");
        if (!dm.Success || !rm.Success) throw new InvalidOperationException("Couldn't read the clip's length or size.");
        var duration = int.Parse(dm.Groups[1].Value) * 3600 + int.Parse(dm.Groups[2].Value) * 60
                       + double.Parse(dm.Groups[3].Value, CultureInfo.InvariantCulture);
        int videoW = int.Parse(rm.Groups[1].Value), videoH = int.Parse(rm.Groups[2].Value);

        var info = ClipInfo.Load(clip) ?? new ClipInfo
        {
            // Older clips have no info file: assume the file was finished right when the clip ended.
            StartedAtUtc = File.GetLastWriteTimeUtc(clip).AddSeconds(-duration),
            LengthSeconds = duration,
        };

        // ----- which scene when -----
        var segments = new List<(double Start, double End, string Scene)>();
        if (!string.IsNullOrWhiteSpace(sceneOverride))
        {
            segments.Add((0, duration, sceneOverride));
        }
        else if (info.Scenes.Count > 0)
        {
            for (int i = 0; i < info.Scenes.Count; i++)
            {
                var end = i + 1 < info.Scenes.Count ? info.Scenes[i + 1].At : duration;
                if (end > info.Scenes[i].At) segments.Add((info.Scenes[i].At, Math.Min(end, duration), info.Scenes[i].Scene));
            }
        }
        else if (!string.IsNullOrWhiteSpace(config.ActiveScene))
        {
            segments.Add((0, duration, config.ActiveScene));
        }

        // ----- where each source goes, and when -----
        var placements = new List<Placement>();
        var byKey = new Dictionary<string, Placement>();
        foreach (var (start, end, sceneName) in segments)
        {
            var scene = config.Scenes.FirstOrDefault(s => s.Name.Equals(sceneName, StringComparison.OrdinalIgnoreCase));
            if (scene is null)
            {
                Log.Warn($"Export: scene \"{sceneName}\" no longer exists; skipped for {start:F0}-{end:F0}s.");
                continue;
            }
            foreach (var src in scene.Sources.Where(s => s.Visible))
            {
                if (!File.Exists(src.Path))
                {
                    Log.Warn($"Export: {src.Name} - file not found: {src.Path}");
                    continue;
                }
                var key = scene.Name + "/" + src.Id;
                if (!byKey.TryGetValue(key, out var p))
                {
                    p = new Placement
                    {
                        Source = src,
                        X = (int)Math.Round(src.X * videoW),
                        Y = (int)Math.Round(src.Y * videoH),
                        W = Even(src.Width * videoW),
                        H = Even(src.Height * videoH),
                    };
                    byKey[key] = p;
                    placements.Add(p);
                }
                p.Ranges.Add((start, end));
            }
        }
        if (placements.Count == 0)
            throw new InvalidOperationException("There's nothing to overlay: the clip's scene has no visible sources. Add sources on the Scenes page.");

        // ----- render HTML sources -----
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"gamechanger_export_{Guid.NewGuid():N}")).FullName;
        try
        {
            var htmls = placements.Where(p => p.Source.IsHtml).ToList();
            for (int i = 0; i < htmls.Count; i++)
            {
                var p = htmls[i];
                var label = htmls.Count > 1 ? $"Rendering {p.Source.Name} ({i + 1} of {htmls.Count})" : $"Rendering {p.Source.Name}";
                p.ConcatList = await RenderHtmlAsync(p, info.StartedAtUtc, duration, Path.Combine(temp, $"html{i}"),
                    f => Report(0.05 + 0.75 * (i + f) / htmls.Count, $"{label}... {f:P0}"), ct);
            }

            // ----- composite -----
            Report(0.8, "Encoding...");
            var output = OutputPathFor(clip);
            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-y", "-i", clip };
            var filter = new StringBuilder();
            var prev = "[0:v]";
            var inv = CultureInfo.InvariantCulture;

            for (int j = 0; j < placements.Count; j++)
            {
                var p = placements[j];
                if (p.ConcatList != null) args.AddRange(new[] { "-f", "concat", "-safe", "0", "-i", p.ConcatList });
                else args.AddRange(new[] { "-loop", "1", "-i", p.Source.Path });

                var opacity = p.Source.Opacity < 0.999
                    ? $",colorchannelmixer=aa={Math.Clamp(p.Source.Opacity, 0, 1).ToString("F2", inv)}"
                    : "";
                var enable = string.Join("+", p.Ranges.Select(r =>
                    $"between(t,{r.Start.ToString("F3", inv)},{r.End.ToString("F3", inv)})"));
                filter.Append($"[{j + 1}:v]scale={p.W}:{p.H},format=rgba{opacity}[o{j}];");
                filter.Append($"{prev}[o{j}]overlay={p.X}:{p.Y}:eof_action=repeat:enable='{enable}'[v{j}];");
                prev = $"[v{j}]";
            }
            filter.Append($"{prev}format=yuv420p[vout]");

            var encoder = encoderOverride ?? config.Video.Encoder;
            args.AddRange(new[] { "-filter_complex", filter.ToString(), "-map", "[vout]", "-map", "0:a?" });
            args.AddRange(new[] { "-c:v", encoder });
            if (encoder.Contains("nvenc")) args.AddRange(new[] { "-preset", "p5" });
            else if (encoder.StartsWith("libx26")) args.AddRange(new[] { "-preset", "veryfast" });
            args.AddRange(new[]
            {
                "-b:v", $"{config.Video.BitrateKbps}k", "-c:a", "copy",
                "-t", duration.ToString("F3", inv), "-movflags", "+faststart", output,
            });

            var result = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromHours(2));
            if (result.ExitCode != 0 || !File.Exists(output))
                throw new InvalidOperationException($"FFmpeg couldn't make the export: {result.StdErr.Trim()}");

            Report(1, "Done");
            Log.Ok($"Exported with overlays: {Path.GetFileName(output)}");
            return output;
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { /* temp */ }
        }
    }

    /// <summary>
    /// Renders the page across the clip with its clock replayed, writing only frames that changed,
    /// and returns an FFmpeg concat list that shows each frame for as long as it lasted.
    /// </summary>
    private static async Task<string> RenderHtmlAsync(Placement p, DateTime startUtc, double duration, string folder,
        Action<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var fps = Math.Clamp(p.Source.Fps, 1, 30);
        var step = 1.0 / fps;
        var frames = (int)Math.Ceiling(duration * fps) + 1;
        var entries = new List<(string File, double Duration)>();
        byte[]? last = null;

        using var renderer = await HtmlRenderer.CreateAsync(p.W, p.H, startUtc);
        await renderer.LoadAsync(p.Source.Path);
        await renderer.AdvanceAsync(0);

        for (int i = 0; i < frames; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = i * step;
            if (i > 0) await renderer.AdvanceAsync(step * 1000);

            // The clock always moves; only capture while this source is on screen.
            var visible = p.Ranges.Any(r => t >= r.Start - step && t <= r.End);
            var png = (visible || last is null) ? await renderer.CaptureAsync() : last;

            if (last != null && png.AsSpan().SequenceEqual(last))
            {
                var (f, d) = entries[^1];
                entries[^1] = (f, d + step);
            }
            else
            {
                var file = Path.Combine(folder, $"f{entries.Count:D6}.png");
                await File.WriteAllBytesAsync(file, png, ct);
                entries.Add((file, step));
                last = png;
            }
            if (i % 5 == 0) progress((double)i / frames);
        }

        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder("ffconcat version 1.0\n");
        foreach (var (file, d) in entries)
            sb.Append("file '").Append(file.Replace('\\', '/').Replace("'", @"'\''")).Append("'\nduration ").Append(d.ToString("F4", inv)).Append('\n');
        sb.Append("file '").Append(entries[^1].File.Replace('\\', '/').Replace("'", @"'\''")).Append("'\n");
        var list = Path.Combine(folder, "frames.ffconcat");
        await File.WriteAllTextAsync(list, sb.ToString(), ct);
        progress(1);
        return list;
    }

    private static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
}

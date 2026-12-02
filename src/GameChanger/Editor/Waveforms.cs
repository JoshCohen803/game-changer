using System.Diagnostics;

namespace GameChanger.Editor;

/// <summary>
/// Loudness peaks for one audio track, for drawing its waveform under the timeline.
/// Decoded once at a low sample rate and cached next to the timeline thumbnails.
/// </summary>
public static class Waveforms
{
    private const int SampleRate = 2000;

    /// <summary>Peaks (0..1), one per bucket across the whole duration. About 20 buckets per second.</summary>
    public static async Task<float[]?> PeaksAsync(string ffmpeg, MediaSource source, int track, CancellationToken ct)
    {
        if (source.Duration <= 0) return null;
        var buckets = (int)Math.Clamp(source.Duration * 20, 200, 200_000);
        var cache = Path.Combine(TimelineThumbnails.CacheFolder(source), $"wave_{track}_{buckets}.bin");
        if (File.Exists(cache) && new FileInfo(cache).Length == buckets * sizeof(float))
        {
            var bytes = await File.ReadAllBytesAsync(cache, ct);
            var cached = new float[buckets];
            Buffer.BlockCopy(bytes, 0, cached, 0, bytes.Length);
            return cached;
        }

        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { "-hide_banner", "-loglevel", "error" }) psi.ArgumentList.Add(a);
        foreach (var a in source.InputArgs(0)) psi.ArgumentList.Add(a);
        foreach (var a in new[] { "-map", $"0:a:{track}", "-vn", "-ac", "1", "-ar", SampleRate.ToString(), "-f", "f32le", "pipe:1" })
            psi.ArgumentList.Add(a);

        using var p = Process.Start(psi);
        if (p is null) return null;
        using var reg = ct.Register(() => { try { p.Kill(); } catch { /* gone */ } });

        var peaks = new float[buckets];
        var perBucket = Math.Max(1.0, source.Duration * SampleRate / buckets);
        var buffer = new byte[SampleRate * sizeof(float)];
        long index = 0;
        var stream = p.StandardOutput.BaseStream;
        int carry = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(carry), ct);
            if (read <= 0) break;
            var total = carry + read;
            var samples = total / sizeof(float);
            for (int i = 0; i < samples; i++)
            {
                var v = Math.Abs(BitConverter.ToSingle(buffer, i * sizeof(float)));
                var b = (int)Math.Min(buckets - 1, index / perBucket);
                if (v > peaks[b]) peaks[b] = v;
                index++;
            }
            carry = total - samples * sizeof(float);
            if (carry > 0) Buffer.BlockCopy(buffer, samples * sizeof(float), buffer, 0, carry);
        }
        await p.WaitForExitAsync(ct);
        if (index == 0) return null;

        for (int i = 0; i < buckets; i++) peaks[i] = Math.Min(1f, peaks[i]);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
            var bytes = new byte[buckets * sizeof(float)];
            Buffer.BlockCopy(peaks, 0, bytes, 0, bytes.Length);
            await File.WriteAllBytesAsync(cache, bytes, ct);
        }
        catch { /* cache is optional */ }
        return peaks;
    }
}

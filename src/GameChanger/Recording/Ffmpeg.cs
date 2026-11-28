using System.Diagnostics;
using GameChanger.Config;

namespace GameChanger.Recording;

public static class Ffmpeg
{
    /// <summary>Config path, then tools\ffmpeg.exe or ffmpeg.exe next to the app, then PATH.</summary>
    public static string? Locate(AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.FfmpegPath))
        {
            var p = Environment.ExpandEnvironmentVariables(config.FfmpegPath);
            return File.Exists(p) ? p : null;
        }

        foreach (var candidate in new[]
                 {
                     Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg.exe"),
                     Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"),
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), "ffmpeg.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public sealed record Result(int ExitCode, string StdOut, string StdErr);

    /// <summary>Runs FFmpeg to completion and captures its output.</summary>
    public static async Task<Result> RunAsync(string ffmpeg, IEnumerable<string> args, TimeSpan? timeout = null)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start FFmpeg");
        var stdout = proc.StandardOutput.ReadToEndAsync();
        var stderr = proc.StandardError.ReadToEndAsync();

        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(5));
        try
        {
            await proc.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(true); } catch { /* gone */ }
            return new Result(-1, await stdout, (await stderr) + "\n[timed out]");
        }
        return new Result(proc.ExitCode, await stdout, await stderr);
    }
}

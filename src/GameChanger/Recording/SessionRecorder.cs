using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using GameChanger.Audio;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Recording;

/// <summary>
/// Records one session: FFmpeg captures the game window (gfxcapture) or the monitor with Desktop Duplication (ddagrab),
/// encodes on the GPU, and writes fixed-length MKV segments. Each configured audio
/// device is fed in through its own named pipe and becomes its own audio track.
/// </summary>
public sealed class SessionRecorder : IAsyncDisposable
{
    private readonly Process _ffmpeg;
    private readonly List<AudioTrackSource> _tracks;
    private readonly StreamWriter _ffmpegLog;
    private readonly object _markerGate = new();
    private long _outTimeMicros;
    private bool _stopping;

    public string Folder { get; }
    public string GameName { get; }
    public DateTime StartedAt { get; }
    /// <summary>Real time when FFmpeg started writing (session time 0).</summary>
    public DateTime StartedAtUtc { get; private set; }
    /// <summary>The game window being captured, or zero when capturing the monitor.</summary>
    public IntPtr CaptureWindow { get; private set; }
    public IReadOnlyList<string> TrackNames { get; }

    /// <summary>Live loudness of each recorded track (name, 0..1), for meters.</summary>
    /// <summary>Tracks currently muted by push-to-talk.</summary>
    public IReadOnlyList<string> PttMuted => _tracks.Where(t => t.PttMuted).Select(t => t.Name).ToList();

    public IReadOnlyList<(string Name, float Level)> Levels => _tracks.Select(t => (t.Name, t.Level)).ToList();

    /// <summary>How far into the session FFmpeg has written, in seconds.</summary>
    public double CurrentTimeSeconds => Interlocked.Read(ref _outTimeMicros) / 1_000_000.0;

    public bool HasExited => _ffmpeg.HasExited;

    private SessionRecorder(string folder, string game, Process ffmpeg, List<AudioTrackSource> tracks, StreamWriter ffmpegLog)
    {
        Folder = folder;
        GameName = game;
        StartedAt = DateTime.Now;
        StartedAtUtc = DateTime.UtcNow;
        _ffmpeg = ffmpeg;
        _tracks = tracks;
        _ffmpegLog = ffmpegLog;
        TrackNames = tracks.Select(t => t.Name).ToList();
    }

    public static SessionRecorder Start(AppConfig config, string ffmpegPath, string gameName, IntPtr window = default, Func<bool>? pushToTalkActive = null)
    {
        var folder = Path.Combine(config.SessionsFolder, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{Glob.SafeFileName(gameName)}");
        Directory.CreateDirectory(folder);

        var tracks = new List<AudioTrackSource>();
        var pipePrefix = $"gamechanger_{Environment.ProcessId}_{DateTime.Now:HHmmss}";
        int i = 0;
        foreach (var t in config.EnabledTracks)
        {
            try
            {
                var src = new AudioTrackSource(t, $"{pipePrefix}_{i}", pushToTalkActive);
                i++;
                Log.Info($"Audio track {i}: \"{src.Name}\" <- {src.DeviceName}");
                tracks.Add(src);
            }
            catch (Exception ex)
            {
                // A missing device skips that track instead of stopping the whole recording.
                Log.Warn($"{ex.Message} Recording without this track.");
            }
        }

        var args = BuildArgs(config, folder, tracks, window);
        var psi = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var log = new StreamWriter(Path.Combine(folder, "ffmpeg.log")) { AutoFlush = true };
        log.WriteLine("ffmpeg " + string.Join(' ', args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));

        // Pipes must be listening before FFmpeg tries to open them.
        foreach (var t in tracks) t.Start();

        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var recorder = new SessionRecorder(folder, gameName, proc, tracks, log);

        proc.OutputDataReceived += (_, e) => recorder.OnProgress(e.Data);
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) log.WriteLine(e.Data); };
        proc.Exited += (_, _) =>
        {
            if (recorder._stopping) return;
            if (window != IntPtr.Zero && proc.ExitCode == 0)
                Log.Info("The game window closed, so the recording finished.");
            else
                Log.Error($"FFmpeg exited unexpectedly (code {proc.ExitCode}). See {Path.Combine(folder, "ffmpeg.log")}");
        };

        if (!proc.Start())
        {
            foreach (var t in tracks) t.Dispose();
            throw new InvalidOperationException("Could not start FFmpeg");
        }
        recorder.StartedAtUtc = DateTime.UtcNow;
        recorder.CaptureWindow = window;
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        recorder.WriteSessionInfo(config, ended: null);
        Log.Ok($"Recording \"{gameName}\" -> {folder}");
        return recorder;
    }

    /// <summary>The video input: the game window (Windows.Graphics.Capture) or the whole monitor (Desktop Duplication).</summary>
    public static string VideoSource(VideoConfig v, IntPtr window, int fps) => window != IntPtr.Zero
        ? $"gfxcapture=hwnd={(ulong)window}:max_framerate={fps}:capture_cursor={(v.DrawMouse ? 1 : 0)}" +
          ":width=-2:height=-2:resize_mode=scale_aspect"
        : $"ddagrab=output_idx={v.MonitorIndex}:framerate={fps}:draw_mouse={(v.DrawMouse ? 1 : 0)}";

    private static List<string> BuildArgs(AppConfig config, string folder, List<AudioTrackSource> tracks, IntPtr window)
    {
        var v = config.Video;
        var inv = CultureInfo.InvariantCulture;
        var gop = Math.Max(1, (int)Math.Round(v.Framerate * v.KeyframeSeconds));

        var a = new List<string>
        {
            "-hide_banner", "-loglevel", "warning", "-nostats", "-progress", "pipe:1", "-y",
            "-f", "lavfi", "-i", VideoSource(v, window, v.Framerate),
        };

        foreach (var t in tracks)
        {
            a.AddRange(new[]
            {
                "-thread_queue_size", "4096",
                "-f", "f32le", "-ar", AudioTrackSource.SampleRate.ToString(inv),
                "-ac", AudioTrackSource.Channels.ToString(inv),
                "-i", t.PipePath,
            });
        }

        a.AddRange(new[] { "-map", "0:v" });
        for (int i = 0; i < tracks.Count; i++) a.AddRange(new[] { "-map", $"{i + 1}:a" });

        // Window capture delivers frames whenever the game draws; fps makes the rate steady.
        var filters = new List<string>();
        if (window != IntPtr.Zero) filters.Add($"fps={v.Framerate}");
        if (!string.IsNullOrWhiteSpace(v.ExtraFilter)) filters.Add(v.ExtraFilter);
        if (filters.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", filters) });

        a.AddRange(new[] { "-c:v", v.Encoder });
        if (!string.IsNullOrWhiteSpace(v.Preset)) a.AddRange(new[] { "-preset", v.Preset });
        a.AddRange(new[]
        {
            "-b:v", $"{v.BitrateKbps}k",
            "-maxrate", $"{v.BitrateKbps * 3 / 2}k",
            "-bufsize", $"{v.BitrateKbps * 2}k",
            "-g", gop.ToString(inv),
            "-force_key_frames", $"expr:gte(t,n_forced*{v.KeyframeSeconds.ToString(inv)})",
        });

        if (tracks.Count > 0)
        {
            a.AddRange(new[] { "-c:a", "aac", "-b:a", "192k" });
            for (int i = 0; i < tracks.Count; i++)
                a.AddRange(new[] { $"-metadata:s:a:{i}", $"title={tracks[i].Name}" });
        }

        a.AddRange(new[]
        {
            "-f", "segment",
            "-segment_time", config.SegmentSeconds.ToString(inv),
            "-segment_format", "matroska",
            "-reset_timestamps", "1",
            "-segment_list", Path.Combine(folder, SegmentList.CsvName),
            "-segment_list_type", "csv",
            Path.Combine(folder, "seg_%05d.mkv"),
        });
        return a;
    }

    private void OnProgress(string? line)
    {
        if (line is null || !line.StartsWith("out_time_us=", StringComparison.Ordinal)) return;
        if (long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us > 0)
            Interlocked.Exchange(ref _outTimeMicros, us);
    }

    public void AddMarker(string label)
    {
        var t = CurrentTimeSeconds;
        lock (_markerGate)
        {
            File.AppendAllText(Path.Combine(Folder, "markers.csv"),
                $"{t.ToString("F3", CultureInfo.InvariantCulture)},{label.Replace(',', ' ')}{Environment.NewLine}");
        }
    }

    /// <summary>Records a scene switch on the session timeline.</summary>
    public void LogScene(string scene)
    {
        if (string.IsNullOrWhiteSpace(scene)) return;
        lock (_markerGate) SceneLog.Append(Folder, CurrentTimeSeconds, scene);
    }

    private void WriteSessionInfo(AppConfig config, DateTime? ended)
    {
        var info = new
        {
            game = GameName,
            startedAt = StartedAt,
            startedAtUtc = StartedAtUtc,
            endedAt = ended,
            segmentSeconds = config.SegmentSeconds,
            video = config.Video,
            audioTracks = TrackNames,
        };
        File.WriteAllText(Path.Combine(Folder, "session.json"), JsonSerializer.Serialize(info, AppConfig.JsonOptions));
    }

    public async Task StopAsync(AppConfig config)
    {
        if (_stopping) return;
        _stopping = true;

        try
        {
            if (!_ffmpeg.HasExited)
            {
                await _ffmpeg.StandardInput.WriteLineAsync("q");
                await _ffmpeg.StandardInput.FlushAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await _ffmpeg.WaitForExitAsync(cts.Token); }
                catch (OperationCanceledException)
                {
                    Log.Warn("FFmpeg did not stop in time; killing it.");
                    _ffmpeg.Kill(true);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Stopping FFmpeg: {ex.Message}");
        }

        foreach (var t in _tracks) t.Stop();
        WriteSessionInfo(config, DateTime.Now);
        Log.Ok($"Session saved ({TimeSpan.FromSeconds(CurrentTimeSeconds):hh\\:mm\\:ss}): {Folder}");
    }

    public ValueTask DisposeAsync()
    {
        foreach (var t in _tracks) t.Dispose();
        _ffmpeg.Dispose();
        lock (_ffmpegLog) _ffmpegLog.Dispose();
        return ValueTask.CompletedTask;
    }
}

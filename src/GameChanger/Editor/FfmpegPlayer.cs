using System.Diagnostics;
using System.Globalization;
using GameChanger.Util;
using NAudio.Wave;

namespace GameChanger.Editor;

/// <summary>
/// Plays a <see cref="MediaSource"/> using the bundled FFmpeg: one process decodes video to small raw
/// frames, another decodes the audio mix, and NAudio plays the audio. Video frames are shown in step
/// with the audio clock. Works with multi-file sessions, HEVC and multi-track audio.
/// </summary>
public sealed class FfmpegPlayer : IDisposable
{
    public const int Fps = 30;
    private const int SampleRate = 48000;
    private const int BytesPerSecond = SampleRate * 2 * sizeof(float);

    private readonly string _ffmpeg;
    private readonly MediaSource _source;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Process? _video, _audio;
    private WaveOutEvent? _out;
    private BufferedWaveProvider? _buffer;
    private Stopwatch? _fallbackClock;
    private double _startAt, _pausedAt;
    private int _stillRequest;

    public int FrameWidth { get; }
    public int FrameHeight { get; }
    public int FrameBytes => FrameWidth * FrameHeight * 4;
    public bool IsPlaying { get; private set; }
    public double Duration => _source.Duration;

    /// <summary>Track indexes left out of what you hear (sessions only; clips play their mix track).</summary>
    public HashSet<int> MutedTracks { get; } = new();

    /// <summary>A decoded frame (BGRA, FrameWidth x FrameHeight). Raised on a background thread; copy it before returning.</summary>
    public event Action<byte[]>? FrameReady;
    /// <summary>Playback reached the end.</summary>
    public event Action? Ended;

    public FfmpegPlayer(string ffmpeg, MediaSource source, int maxWidth = 960)
    {
        _ffmpeg = ffmpeg;
        _source = source;
        FrameWidth = Math.Min(maxWidth, source.Width) / 2 * 2;
        FrameHeight = Math.Max(2, (int)Math.Round(FrameWidth * (double)source.Height / source.Width / 2) * 2);
    }

    /// <summary>Where playback is, in seconds from the start.</summary>
    public double Position
    {
        get
        {
            lock (_gate)
            {
                if (!IsPlaying) return _pausedAt;
                return Math.Min(_source.Duration, _startAt + ClockSeconds());
            }
        }
    }

    private double ClockSeconds()
    {
        if (_out != null && _out.PlaybackState != PlaybackState.Stopped)
            return _out.GetPosition() / (double)BytesPerSecond;
        return _fallbackClock?.Elapsed.TotalSeconds ?? 0;
    }

    public void Play()
    {
        lock (_gate)
        {
            if (IsPlaying) return;
            if (_pausedAt >= _source.Duration - 0.05) _pausedAt = 0;
            StartLocked(_pausedAt);
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (!IsPlaying) return;
            _pausedAt = Math.Min(_source.Duration, _startAt + ClockSeconds());
            StopLocked();
        }
    }

    public void TogglePlay()
    {
        if (IsPlaying) Pause(); else Play();
    }

    /// <summary>Jumps to a time. While paused, shows that frame.</summary>
    public void Seek(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, Math.Max(0, _source.Duration - 0.04));
        lock (_gate)
        {
            if (IsPlaying)
            {
                StopLocked();
                StartLocked(seconds);
                return;
            }
            _pausedAt = seconds;
        }
        _ = ShowStillAsync(seconds);
    }

    /// <summary>Re-applies muted tracks by restarting audio at the current spot.</summary>
    public void RefreshAudio()
    {
        if (!IsPlaying) return;
        var pos = Position;
        lock (_gate)
        {
            StopLocked();
            StartLocked(pos);
        }
    }

    // ---------- still frames (paused / scrubbing) ----------

    private async Task ShowStillAsync(double seconds)
    {
        var request = Interlocked.Increment(ref _stillRequest);
        await Task.Delay(15); // let fast scrubbing settle on the latest position
        if (request != Volatile.Read(ref _stillRequest)) return;

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-hwaccel", "auto" };
        args.AddRange(_source.InputArgs(seconds));
        args.AddRange(new[] { "-an", "-frames:v", "1", "-vf", $"scale={FrameWidth}:{FrameHeight},format=bgra", "-f", "rawvideo", "pipe:1" });

        var psi = NewStartInfo(args);
        using var p = Process.Start(psi);
        if (p is null) return;
        var buffer = new byte[FrameBytes];
        var read = await ReadFullyAsync(p.StandardOutput.BaseStream, buffer);
        try { p.Kill(); } catch { /* exited */ }
        if (read == buffer.Length && request == Volatile.Read(ref _stillRequest) && !IsPlaying)
            FrameReady?.Invoke(buffer);
    }

    // ---------- playback ----------

    private void StartLocked(double at)
    {
        _startAt = at;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        IsPlaying = true;

        // Video
        var vargs = new List<string> { "-hide_banner", "-loglevel", "error", "-hwaccel", "auto" };
        vargs.AddRange(_source.InputArgs(at));
        vargs.AddRange(new[]
        {
            "-an", "-vf", $"scale={FrameWidth}:{FrameHeight}:flags=fast_bilinear,fps={Fps},format=bgra",
            "-f", "rawvideo", "pipe:1",
        });
        _video = Process.Start(NewStartInfo(vargs));

        // Audio
        _fallbackClock = null;
        _out = null;
        var aargs = AudioArgs(at);
        if (aargs != null)
        {
            try
            {
                _buffer = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 2))
                {
                    BufferDuration = TimeSpan.FromSeconds(4),
                    DiscardOnBufferOverflow = false,
                    ReadFully = true,
                };
                _out = new WaveOutEvent { DesiredLatency = 120 };
                _out.Init(_buffer);
                _audio = Process.Start(NewStartInfo(aargs));
                var audio = _audio!;
                var output = _out;
                var buf = _buffer;
                Task.Run(() => PumpAudio(audio, buf, output, ct));
            }
            catch (Exception ex)
            {
                Log.Warn($"Editor audio unavailable ({ex.Message}); playing without sound.");
                _out?.Dispose();
                _out = null;
            }
        }
        if (_out is null) _fallbackClock = new Stopwatch();

        var video = _video!;
        new Thread(() => PumpVideo(video, ct)) { IsBackground = true, Name = "Editor video" }.Start();
    }

    private List<string>? AudioArgs(double at)
    {
        var n = _source.Tracks.Count;
        if (n == 0) return null;
        var args = new List<string> { "-hide_banner", "-loglevel", "error" };
        args.AddRange(_source.InputArgs(at));
        args.Add("-vn");

        if (_source.HasMixTrack)
        {
            args.AddRange(new[] { "-map", "0:a:0" });
        }
        else
        {
            var included = Enumerable.Range(0, n).Where(i => !MutedTracks.Contains(i)).ToList();
            if (included.Count == 0) return null;
            if (included.Count == 1) args.AddRange(new[] { "-map", $"0:a:{included[0]}" });
            else
            {
                var inputs = string.Concat(included.Select(i => $"[0:a:{i}]"));
                args.AddRange(new[] { "-filter_complex", $"{inputs}amix=inputs={included.Count}:normalize=0[a]", "-map", "[a]" });
            }
        }
        args.AddRange(new[] { "-ac", "2", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "pipe:1" });
        return args;
    }

    private static void PumpAudio(Process p, BufferedWaveProvider buffer, WaveOutEvent output, CancellationToken ct)
    {
        var chunk = new byte[BytesPerSecond / 10];
        var started = false;
        try
        {
            var stream = p.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var read = stream.Read(chunk, 0, chunk.Length);
                if (read <= 0) break;
                while (buffer.BufferedDuration > TimeSpan.FromSeconds(1.5) && !ct.IsCancellationRequested) Thread.Sleep(10);
                buffer.AddSamples(chunk, 0, read);
                if (!started && buffer.BufferedDuration >= TimeSpan.FromMilliseconds(150))
                {
                    started = true;
                    output.Play(); // the clock starts with the sound
                }
            }
            if (!started && !ct.IsCancellationRequested) output.Play();
        }
        catch { /* stopped */ }
    }

    private void PumpVideo(Process p, CancellationToken ct)
    {
        var buffers = new[] { new byte[FrameBytes], new byte[FrameBytes] };
        long index = 0;
        try
        {
            var stream = p.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested)
            {
                var frame = buffers[index % 2];
                if (ReadFully(stream, frame) < frame.Length) break;

                if (index == 0) _fallbackClock?.Start();
                var due = index / (double)Fps;
                while (!ct.IsCancellationRequested && ClockSeconds() < due - 0.004) Thread.Sleep(2);
                if (ct.IsCancellationRequested) break;

                // Far behind (slow decode): drop this frame to catch up.
                if (ClockSeconds() - due < 0.12) FrameReady?.Invoke(frame);
                index++;
            }
        }
        catch { /* stopped */ }

        if (!ct.IsCancellationRequested)
        {
            lock (_gate)
            {
                if (_cts?.Token == ct)
                {
                    _pausedAt = _source.Duration;
                    StopLocked();
                }
            }
            Ended?.Invoke();
        }
    }

    private void StopLocked()
    {
        IsPlaying = false;
        _cts?.Cancel();
        foreach (var p in new[] { _video, _audio })
        {
            try { if (p is { HasExited: false }) p.Kill(); } catch { /* gone */ }
            p?.Dispose();
        }
        _video = _audio = null;
        try { _out?.Stop(); } catch { /* device gone */ }
        _out?.Dispose();
        _out = null;
        _buffer = null;
        _fallbackClock = null;
    }

    private ProcessStartInfo NewStartInfo(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(_ffmpeg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    private static int ReadFully(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            var n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static async Task<int> ReadFullyAsync(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            var n = await s.ReadAsync(buffer.AsMemory(total));
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    public void Dispose()
    {
        lock (_gate) StopLocked();
    }
}

using System.Diagnostics;
using System.IO.Pipes;
using GameChanger.Config;
using GameChanger.Input;
using GameChanger.Util;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace GameChanger.Audio;

/// <summary>
/// Captures one audio device with WASAPI and streams it to FFmpeg through a named pipe
/// as 48 kHz stereo float. Writes at a steady real-time pace and fills gaps with silence,
/// because WASAPI loopback sends nothing while the device is silent.
/// </summary>
public sealed class AudioTrackSource : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;

    private static readonly TimeSpan MaxBacklog = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan TargetBacklog = TimeSpan.FromMilliseconds(50);

    private readonly IWaveIn _capture;
    private readonly BufferedWaveProvider _buffered;
    private readonly ISampleProvider _chain;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _cts = new();
    private readonly string _pipeName;
    private Task? _pump;

    private float _level;

    // Push-to-talk: the track is silent unless the key is held, with a short tail so word endings aren't cut.
    private static readonly TimeSpan PttHang = TimeSpan.FromMilliseconds(300);
    private readonly KeyState? _ptt;
    private readonly Func<bool> _pttActive;
    private float _gain = 1;
    private long _pttLastDownTicks;

    /// <summary>True while push-to-talk is muting this track.</summary>
    public bool PttMuted { get; private set; }

    public string Name { get; }

    /// <summary>Current loudness (0..1, peak with a short release) of what's being recorded, for meters.</summary>
    public float Level => Volatile.Read(ref _level);
    public string DeviceName { get; }
    public string PipePath => $@"\\.\pipe\{_pipeName}";

    public AudioTrackSource(AudioTrackConfig config, string pipeName, Func<bool>? pushToTalkActive = null)
    {
        Name = config.Name;
        _ptt = KeyState.Parse(config.PushToTalk);
        if (_ptt is null && !string.IsNullOrWhiteSpace(config.PushToTalk))
            Log.Warn($"Audio \"{Name}\": push-to-talk keys \"{config.PushToTalk}\" aren't recognized, so it records all the time.");
        _pttActive = pushToTalkActive ?? (() => true);
        _pipeName = pipeName;

        var device = AudioDevices.Resolve(config);
        DeviceName = device.FriendlyName;
        _capture = config.IsInput ? new WasapiCapture(device) : new WasapiLoopbackCapture(device);

        _buffered = new BufferedWaveProvider(_capture.WaveFormat)
        {
            BufferDuration = TimeSpan.FromSeconds(5),
            DiscardOnBufferOverflow = true,
            ReadFully = true, // returns silence when empty
        };
        _capture.DataAvailable += (_, e) => _buffered.AddSamples(e.Buffer, 0, e.BytesRecorded);
        _capture.RecordingStopped += (_, e) =>
        {
            if (e.Exception != null) Log.Warn($"Audio \"{Name}\" stopped: {e.Exception.Message}");
        };

        ISampleProvider sp = _buffered.ToSampleProvider();
        if (sp.WaveFormat.Channels == 1) sp = new MonoToStereoSampleProvider(sp);
        else if (sp.WaveFormat.Channels > 2) sp = new FirstTwoChannelsProvider(sp);
        if (sp.WaveFormat.SampleRate != SampleRate) sp = new WdlResamplingSampleProvider(sp, SampleRate);
        _chain = sp;

        _pipe = new NamedPipeServerStream(_pipeName, PipeDirection.Out, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 1 << 20);
    }

    public void Start()
    {
        _capture.StartRecording();
        _pump = Task.Run(() => PumpAsync(_cts.Token));
    }

    private async Task PumpAsync(CancellationToken ct)
    {
        try
        {
            await _pipe.WaitForConnectionAsync(ct);
            _buffered.ClearBuffer();

            var clock = Stopwatch.StartNew();
            long framesWritten = 0;
            var floats = new float[SampleRate * Channels];
            var bytes = new byte[floats.Length * sizeof(float)];

            while (!ct.IsCancellationRequested)
            {
                TrimBacklog();

                long due = (long)(clock.Elapsed.TotalSeconds * SampleRate) - framesWritten;
                if (due > 0)
                {
                    int frames = (int)Math.Min(due, SampleRate);
                    int samples = frames * Channels;
                    int read = _chain.Read(floats, 0, samples);
                    if (read < samples) Array.Clear(floats, read, samples - read);
                    ApplyPushToTalk(floats, samples);

                    float peak = 0;
                    for (int k = 0; k < samples; k++)
                    {
                        var v = Math.Abs(floats[k]);
                        if (v > peak) peak = v;
                    }
                    // Meter ballistics: jump up instantly, fall back over about a quarter second.
                    var decay = (float)Math.Pow(0.5, frames / (SampleRate * 0.08));
                    Volatile.Write(ref _level, Math.Max(peak, Volatile.Read(ref _level) * decay));

                    Buffer.BlockCopy(floats, 0, bytes, 0, samples * sizeof(float));
                    await _pipe.WriteAsync(bytes.AsMemory(0, samples * sizeof(float)), ct);
                    framesWritten += frames;
                }

                await Task.Delay(10, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* FFmpeg closed the pipe */ }
        catch (Exception ex)
        {
            Log.Warn($"Audio \"{Name}\" pump error: {ex.Message}");
        }
    }

    private void ApplyPushToTalk(float[] buf, int samples)
    {
        bool open = true;
        if (_ptt != null && _pttActive())
        {
            var now = Stopwatch.GetTimestamp();
            if (_ptt.IsDown) _pttLastDownTicks = now;
            open = _pttLastDownTicks != 0 && Stopwatch.GetElapsedTime(_pttLastDownTicks, now) < PttHang;
        }
        PttMuted = !open;

        float target = open ? 1f : 0f;
        if (_gain == target && target == 1f) return;
        if (_gain == target) { Array.Clear(buf, 0, samples); return; }

        // Fade over ~5 ms so the gate doesn't click.
        float step = 1f / (SampleRate * 0.005f);
        for (int i = 0; i < samples; i += Channels)
        {
            _gain = target > _gain ? Math.Min(target, _gain + step) : Math.Max(target, _gain - step);
            for (int c = 0; c < Channels; c++) buf[i + c] *= _gain;
        }
    }

    /// <summary>
    /// Keeps capture latency bounded. Device and system clocks drift apart slowly;
    /// dropping a little backlog keeps audio from sliding behind the video.
    /// </summary>
    private void TrimBacklog()
    {
        if (_buffered.BufferedDuration <= MaxBacklog) return;

        var fmt = _buffered.WaveFormat;
        int keep = (int)(fmt.AverageBytesPerSecond * TargetBacklog.TotalSeconds);
        int drop = _buffered.BufferedBytes - keep;
        drop -= drop % fmt.BlockAlign;
        if (drop <= 0) return;

        var scratch = new byte[drop];
        _buffered.Read(scratch, 0, drop);
    }

    public void Stop()
    {
        _cts.Cancel();
        try { _capture.StopRecording(); } catch { /* already stopped */ }
        try { _pump?.Wait(TimeSpan.FromSeconds(2)); } catch { /* cancelled */ }
    }

    public void Dispose()
    {
        Stop();
        _capture.Dispose();
        _pipe.Dispose();
        _cts.Dispose();
    }

    /// <summary>Takes the first two channels of a multichannel stream.</summary>
    private sealed class FirstTwoChannelsProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _srcChannels;
        private float[] _temp = Array.Empty<float>();

        public FirstTwoChannelsProvider(ISampleProvider source)
        {
            _source = source;
            _srcChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int needed = frames * _srcChannels;
            if (_temp.Length < needed) _temp = new float[needed];
            int read = _source.Read(_temp, 0, needed);
            int got = read / _srcChannels;
            for (int i = 0; i < got; i++)
            {
                buffer[offset + i * 2] = _temp[i * _srcChannels];
                buffer[offset + i * 2 + 1] = _temp[i * _srcChannels + 1];
            }
            return got * 2;
        }
    }
}

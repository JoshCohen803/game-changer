using GameChanger.Util;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace GameChanger.Audio;

/// <summary>Plays a sound file (or part of one) on a chosen output device. Used by the Stream Deck pit timer alarm.</summary>
public static class SoundPlayer
{
    private static readonly MMDeviceEnumerator Enumerator = new();
    private static readonly List<IDisposable> Playing = new();

    public static IReadOnlyList<(string Id, string Name)> OutputDevices()
    {
        var list = new List<(string, string)>();
        foreach (var d in Enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            list.Add((d.ID, d.FriendlyName));
        return list.OrderBy(d => d.Item2, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Finds the device by ID, then name; empty means the Windows default output.</summary>
    private static MMDevice Device(string? wanted)
    {
        if (!string.IsNullOrWhiteSpace(wanted))
        {
            var devices = Enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).ToList();
            var match = devices.FirstOrDefault(d => d.ID.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                        ?? devices.FirstOrDefault(d => d.FriendlyName.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                        ?? devices.FirstOrDefault(d => d.FriendlyName.Contains(wanted, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
            Log.Warn($"Sound output \"{wanted}\" isn't connected; using the default output.");
        }
        return Enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
    }

    /// <summary>Starts playing and returns right away. Volume 0..1; start/end in seconds (end 0 = to the end).</summary>
    public static void Play(string file, string? device, double volume, double start, double end)
    {
        if (!File.Exists(file)) throw new FileNotFoundException($"Sound file not found: {file}");
        var reader = new AudioFileReader(file);
        ISampleProvider source = reader;
        var skip = TimeSpan.FromSeconds(Math.Max(0, start));
        var offset = new OffsetSampleProvider(source) { SkipOver = skip };
        if (end > start) offset.Take = TimeSpan.FromSeconds(end - start);
        var vol = new VolumeSampleProvider(offset) { Volume = (float)Math.Clamp(volume, 0, 2) };

        var output = new WasapiOut(Device(device), AudioClientShareMode.Shared, true, 60);
        output.Init(vol);
        lock (Playing) Playing.Add(output);
        output.PlaybackStopped += (_, _) =>
        {
            lock (Playing) Playing.Remove(output);
            output.Dispose();
            reader.Dispose();
        };
        output.Play();
    }
}

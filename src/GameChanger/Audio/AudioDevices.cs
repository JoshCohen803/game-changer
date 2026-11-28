using GameChanger.Config;
using NAudio.CoreAudioApi;

namespace GameChanger.Audio;

public static class AudioDevices
{
    // Kept alive for the app's lifetime; MMDevice objects reference it.
    private static readonly MMDeviceEnumerator Enumerator = new();

    public static void PrintAll()
    {
        Console.WriteLine();
        Console.WriteLine("Output devices (use mode \"loopback\"):");
        foreach (var d in Enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            Console.WriteLine($"  {d.FriendlyName}\n      id: {d.ID}");

        Console.WriteLine();
        Console.WriteLine("Input devices (use mode \"input\"):");
        foreach (var d in Enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            Console.WriteLine($"  {d.FriendlyName}\n      id: {d.ID}");
        Console.WriteLine();
    }

    /// <summary>Finds a device by ID, exact name, then partial name.</summary>
    public static MMDevice Resolve(AudioTrackConfig track)
    {
        var flow = track.IsInput ? DataFlow.Capture : DataFlow.Render;
        var devices = Enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active).ToList();
        var wanted = track.Device.Trim();

        var match = devices.FirstOrDefault(d => d.ID.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    ?? devices.FirstOrDefault(d => d.FriendlyName.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                    ?? devices.FirstOrDefault(d => d.FriendlyName.Contains(wanted, StringComparison.OrdinalIgnoreCase));

        if (match is null)
        {
            var kind = track.IsInput ? "input" : "output";
            throw new InvalidOperationException(
                $"Audio track \"{track.Name}\": no active {kind} device matches \"{wanted}\". Run \"GameChanger devices\" to see names.");
        }
        return match;
    }
}

using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using GameChanger.Audio;
using GameChanger.Util;

namespace GameChanger.Core;

/// <summary>
/// Local control channel for the Stream Deck plugin and scripts: named pipe \\.\pipe\GameChanger.Control.
/// Send one line, get one JSON line back. Commands:
///   status | clip [seconds] | marker [label] | record start|stop|toggle | scene &lt;name&gt;|next
///   ptt on|off|toggle | devices | play {"file","device","volume","start","end"} | browse [title]
/// </summary>
public sealed class ControlServer : IDisposable
{
    public const string PipeName = "GameChanger.Control";
    private readonly Engine _engine;
    private readonly CancellationTokenSource _cts = new();

    public ControlServer(Engine engine)
    {
        _engine = engine;
        for (int i = 0; i < 2; i++) _ = Task.Run(() => ListenAsync(_cts.Token));
    }

    private async Task ListenAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 8,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                var readTask = reader.ReadLineAsync(ct).AsTask();
                if (await Task.WhenAny(readTask, Task.Delay(3000, ct)) != readTask) continue;
                var line = await readTask;
                var reply = await HandleAsync(line?.Trim() ?? "");
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(reply) + "\n");
                await pipe.WriteAsync(bytes, ct);
                await pipe.FlushAsync(ct);
                try { pipe.WaitForPipeDrain(); } catch { /* client gone */ }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Log.Warn($"Control pipe: {ex.Message}");
                try { await Task.Delay(1000, ct); } catch { break; }
            }
        }
    }

    private async Task<object> HandleAsync(string line)
    {
        var parts = line.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var cmd = parts.Length > 0 ? parts[0].ToLowerInvariant() : "status";
        var arg = parts.Length > 1 ? parts[1] : "";
        var config = _engine.Config;

        switch (cmd)
        {
            case "status":
                return Status();

            case "clip":
                if (!_engine.IsRecording) return Fail("Not recording");
                int seconds = int.TryParse(arg, out var s) && s is >= 5 and <= 3600
                    ? s
                    : config.Hotkeys.FirstOrDefault(h => h.Action == "clip")?.Seconds ?? 30;
                _engine.SaveClip(seconds, "streamdeck");
                return Ok($"Clip {seconds}s");

            case "marker":
                if (!_engine.IsRecording) return Fail("Not recording");
                _engine.AddMarker(string.IsNullOrWhiteSpace(arg) ? "marker" : arg);
                return Ok("Marker");

            case "record":
                var want = arg.ToLowerInvariant() switch { "start" => true, "stop" => false, _ => !_engine.IsRecording };
                if (want && !_engine.IsRecording) await _engine.StartManualAsync("Desktop");
                else if (!want && _engine.IsRecording) await _engine.StopManualAsync();
                return Status();

            case "scene":
                if (config.Scenes.Count == 0) return Fail("No scenes");
                string target = arg;
                if (arg.Equals("next", StringComparison.OrdinalIgnoreCase) || arg.Length == 0)
                {
                    int i = config.Scenes.FindIndex(x => x.Name == config.ActiveScene);
                    target = config.Scenes[(i + 1) % config.Scenes.Count].Name;
                }
                if (!config.Scenes.Any(x => x.Name.Equals(target, StringComparison.OrdinalIgnoreCase))) return Fail($"No scene \"{target}\"");
                _engine.SwitchScene(target);
                return Status();

            case "ptt":
                var on = arg.ToLowerInvariant() switch { "on" => true, "off" => false, _ => !config.PushToTalkEnabled };
                _engine.SetPushToTalk(on);
                return Status();

            case "devices":
                return new { ok = true, devices = SoundPlayer.OutputDevices().Select(d => new { id = d.Id, name = d.Name }).ToArray() };

            case "play":
                try
                {
                    var p = JsonSerializer.Deserialize<PlayRequest>(arg, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                            ?? throw new ArgumentException("Nothing to play");
                    if (string.IsNullOrWhiteSpace(p.File)) return Fail("Pick a sound file");
                    SoundPlayer.Play(p.File, p.Device, p.Volume ?? 1, p.Start ?? 0, p.End ?? 0);
                    return Ok("Playing");
                }
                catch (Exception ex)
                {
                    Log.Warn($"Stream Deck sound: {ex.Message}");
                    return Fail(ex.Message);
                }

            case "browse":
                if (_engine.PickFile is null) return Fail("Open the GameChanger window app to pick a file");
                var file = _engine.PickFile(string.IsNullOrWhiteSpace(arg) ? "Choose a sound" : arg);
                return new { ok = true, file };

            default:
                return Fail($"Unknown command \"{cmd}\"");
        }
    }

    private sealed record PlayRequest(string? File, string? Device, double? Volume, double? Start, double? End);

    private object Status() => new
    {
        ok = true,
        recording = _engine.IsRecording,
        name = _engine.RecordingName,
        seconds = (int)_engine.RecordingTime.TotalSeconds,
        scene = _engine.ActiveScene,
        scenes = _engine.Config.Scenes.Select(x => x.Name).ToArray(),
        ptt = _engine.Config.PushToTalkEnabled,
        pttTracks = _engine.Config.AudioTracks.Where(t => t.Enabled && !string.IsNullOrWhiteSpace(t.PushToTalk)).Select(t => t.Name).ToArray(),
        pttMuted = _engine.PttMutedTracks,
        clips = _engine.Config.Hotkeys.Where(h => h.Action == "clip").Select(h => h.Seconds).Distinct().ToArray(),
    };

    private static object Ok(string message) => new { ok = true, message };
    private static object Fail(string error) => new { ok = false, error };

    public void Dispose() => _cts.Cancel();
}

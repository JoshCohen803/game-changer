using System.Diagnostics;
using System.Text.RegularExpressions;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Watch;

/// <summary>Polls running processes and reports when a configured game starts or exits.</summary>
public sealed class GameWatcher
{
    private readonly List<(GameConfig Game, Regex Pattern)> _games;
    private readonly TimeSpan _grace;
    private readonly TimeSpan _interval = TimeSpan.FromSeconds(2);

    public event Func<GameConfig, Task>? GameStarted;
    public event Func<GameConfig, Task>? GameStopped;

    public GameWatcher(IEnumerable<GameConfig> games, int graceSeconds)
    {
        _games = games.Where(g => g.Enabled && !string.IsNullOrWhiteSpace(g.Process))
                      .Select(g => (g, Glob.ToRegex(g.Process)))
                      .ToList();
        _grace = TimeSpan.FromSeconds(Math.Max(0, graceSeconds));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        if (_games.Count == 0)
        {
            Log.Warn("No games are configured; nothing will start automatically.");
            return;
        }
        Log.Info($"Watching for: {string.Join(", ", _games.Select(g => $"{g.Game.Name} ({g.Game.Process})"))}");

        GameConfig? active = null;
        Regex? activePattern = null;
        DateTime? missingSince = null;

        while (!ct.IsCancellationRequested)
        {
            var names = RunningProcessNames();

            if (active is null)
            {
                foreach (var (game, pattern) in _games)
                {
                    if (!names.Any(pattern.IsMatch)) continue;
                    active = game;
                    activePattern = pattern;
                    missingSince = null;
                    Log.Info($"{game.Name} detected.");
                    if (GameStarted != null) await GameStarted(game);
                    break;
                }
            }
            else if (!names.Any(activePattern!.IsMatch))
            {
                missingSince ??= DateTime.UtcNow;
                if (DateTime.UtcNow - missingSince >= _grace)
                {
                    Log.Info($"{active.Name} closed.");
                    var ended = active;
                    active = null;
                    activePattern = null;
                    missingSince = null;
                    if (GameStopped != null) await GameStopped(ended);
                }
            }
            else
            {
                missingSince = null;
            }

            try { await Task.Delay(_interval, ct); }
            catch (OperationCanceledException) { break; }
        }
    }

    private static List<string> RunningProcessNames()
    {
        var names = new List<string>();
        foreach (var p in Process.GetProcesses())
        {
            try { names.Add(p.ProcessName); }
            catch { /* process exited */ }
            finally { p.Dispose(); }
        }
        return names;
    }
}

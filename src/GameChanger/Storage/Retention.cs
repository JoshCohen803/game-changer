using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Storage;

/// <summary>
/// Deletes session footage older than RetentionDays. Clips are separate files and are never touched.
/// Put an empty file named "keep" in a session folder to protect it.
/// </summary>
public static class Retention
{
    public static void Run(AppConfig config, string? activeFolder = null)
    {
        if (config.RetentionDays <= 0 || !Directory.Exists(config.SessionsFolder)) return;

        var cutoff = DateTime.UtcNow.AddDays(-config.RetentionDays);
        long freed = 0;
        int removed = 0;

        foreach (var dir in Directory.GetDirectories(config.SessionsFolder))
        {
            if (activeFolder != null && Path.GetFullPath(dir).Equals(Path.GetFullPath(activeFolder), StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.Exists(Path.Combine(dir, "keep"))) continue;

            var lastWrite = Directory.GetFiles(dir).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(dir)).Max();
            if (lastWrite >= cutoff) continue;

            try
            {
                freed += Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                Directory.Delete(dir, recursive: true);
                removed++;
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't delete old session {Path.GetFileName(dir)}: {ex.Message}");
            }
        }

        if (removed > 0)
            Log.Info($"Retention: deleted {removed} session(s) older than {config.RetentionDays} days, freed {freed / 1024.0 / 1024 / 1024:F1} GB.");
    }
}

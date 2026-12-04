using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Storage;

/// <summary>
/// Deletes session footage older than RetentionDays, and the oldest sessions when the drive has less than
/// MinFreeGb free. Clips are separate files and are never touched.
/// Put an empty file named "keep" in a session folder to protect it.
/// </summary>
public static class Retention
{
    public static void Run(AppConfig config, string? activeFolder = null)
    {
        lock (Gate)
        {
            DeleteOld(config, activeFolder);
            FreeSpace(config, activeFolder);
        }
    }

    private static readonly object Gate = new();

    private static bool Skip(string dir, string? activeFolder) =>
        (activeFolder != null && Path.GetFullPath(dir).Equals(Path.GetFullPath(activeFolder), StringComparison.OrdinalIgnoreCase))
        || File.Exists(Path.Combine(dir, "keep"));

    private static DateTime LastWrite(string dir) =>
        Directory.GetFiles(dir).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(Directory.GetLastWriteTimeUtc(dir)).Max();

    private static long FolderSize(string dir) =>
        Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    /// <summary>Free bytes on the drive that holds the folder, or null if it can't be read.</summary>
    public static long? FreeBytes(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(folder));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    private static void FreeSpace(AppConfig config, string? activeFolder)
    {
        if (config.MinFreeGb <= 0 || !Directory.Exists(config.SessionsFolder)) return;
        long want = config.MinFreeGb * 1024L * 1024 * 1024;
        var free = FreeBytes(config.SessionsFolder);
        if (free is null || free >= want) return;

        long freed = 0;
        int removed = 0;
        foreach (var dir in Directory.GetDirectories(config.SessionsFolder).Where(d => !Skip(d, activeFolder)).OrderBy(LastWrite))
        {
            if (FreeBytes(config.SessionsFolder) >= want) break;
            try
            {
                var size = FolderSize(dir);
                Directory.Delete(dir, recursive: true);
                freed += size;
                removed++;
            }
            catch (Exception ex)
            {
                Log.Warn($"Couldn't delete old session {Path.GetFileName(dir)}: {ex.Message}");
            }
        }
        if (removed > 0)
            Log.Info($"Low disk space: deleted the {removed} oldest session(s), freed {freed / 1024.0 / 1024 / 1024:F1} GB.");
        if (FreeBytes(config.SessionsFolder) < want)
            Log.Warn($"Less than {config.MinFreeGb} GB free on the recordings drive, and there are no more unprotected sessions to delete.");
    }

    private static void DeleteOld(AppConfig config, string? activeFolder)
    {
        if (config.RetentionDays <= 0 || !Directory.Exists(config.SessionsFolder)) return;

        var cutoff = DateTime.UtcNow.AddDays(-config.RetentionDays);
        long freed = 0;
        int removed = 0;

        foreach (var dir in Directory.GetDirectories(config.SessionsFolder))
        {
            if (Skip(dir, activeFolder) || LastWrite(dir) >= cutoff) continue;

            try
            {
                freed += FolderSize(dir);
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

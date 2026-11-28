using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using GameChanger.Config;
using GameChanger.Util;

namespace GameChanger.Update;

public sealed record ReleaseInfo(
    string Tag,
    Version Version,
    string Name,
    bool Prerelease,
    string Notes,
    DateTime? Published,
    string? AssetName,
    string? AssetApiUrl,
    string? AssetSha256);

/// <summary>
/// Updates from GitHub Releases. Each release needs a "GameChanger-win-x64.zip" asset
/// (the GitHub Actions workflow builds it when a v* tag is pushed).
///
/// Install: the running exe is renamed into versions\ (Windows allows renaming a running exe)
/// and the new exe takes its place. Revert swaps a saved version back in.
/// config.json and recordings are never touched.
/// </summary>
public sealed class Updater : IDisposable
{
    public const string AssetSuffix = "win-x64.zip";
    private const string ExeName = "GameChanger.exe";

    private readonly UpdateConfig _config;
    private readonly HttpClient _http;

    public Updater(UpdateConfig config)
    {
        _config = config;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GameChanger", CurrentVersion.ToString()));
        _http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");

        var token = Environment.GetEnvironmentVariable("GAMECHANGER_GITHUB_TOKEN");
        if (string.IsNullOrWhiteSpace(token)) token = config.GitHubToken;
        if (!string.IsNullOrWhiteSpace(token))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    public static Version CurrentVersion
    {
        get
        {
            var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return ParseVersion(info) ?? Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
        }
    }

    private static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, ExeName);
    private static string AppFolder => Path.GetDirectoryName(ExePath)!;
    private static string VersionsFolder => Path.Combine(AppFolder, "versions");

    /// <summary>"v1.2.3", "1.2.3-beta+abc" -> 1.2.3</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        var cut = t.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    // ---------- GitHub ----------

    public async Task<List<ReleaseInfo>> GetReleasesAsync(CancellationToken ct = default)
    {
        var url = $"https://api.github.com/repos/{_config.Repository}/releases?per_page=30";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var resp = await _http.SendAsync(req, ct);

        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException(
                $"GitHub repo \"{_config.Repository}\" not found. If it's private, set updates.gitHubToken in config.json or the GAMECHANGER_GITHUB_TOKEN environment variable.");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync(ct));
        var list = new List<ReleaseInfo>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.GetProperty("draft").GetBoolean()) continue;
            var pre = r.GetProperty("prerelease").GetBoolean();
            if (pre && !_config.IncludePrereleases) continue;

            var tag = r.GetProperty("tag_name").GetString() ?? "";
            var version = ParseVersion(tag);
            if (version is null) continue;

            string? assetName = null, assetUrl = null, sha = null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (!name.EndsWith(AssetSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                assetName = name;
                assetUrl = a.GetProperty("url").GetString();
                if (a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String)
                {
                    var digest = d.GetString() ?? "";
                    if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) sha = digest[7..];
                }
                break;
            }

            DateTime? published = r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String
                ? p.GetDateTime() : null;

            list.Add(new ReleaseInfo(tag, version, r.GetProperty("name").GetString() ?? tag, pre,
                r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", published, assetName, assetUrl, sha));
        }
        return list.OrderByDescending(x => x.Version).ToList();
    }

    public async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default) =>
        (await GetReleasesAsync(ct)).FirstOrDefault(r => r.AssetApiUrl != null);

    /// <summary>Quiet startup check; logs one line if a newer version exists.</summary>
    public async Task CheckInBackgroundAsync()
    {
        try
        {
            var latest = await GetLatestAsync();
            if (latest != null && latest.Version > CurrentVersion)
                Log.Info($"Update available: v{latest.Version} (you have v{CurrentVersion}). Run \"GameChanger update install\".");
        }
        catch (Exception ex)
        {
            Log.Warn($"Update check failed: {ex.Message}");
        }
    }

    // ---------- Install ----------

    public async Task<bool> InstallAsync(ReleaseInfo release, bool force)
    {
        if (release.AssetApiUrl is null)
        {
            Log.Error($"Release {release.Tag} has no {AssetSuffix} file attached.");
            return false;
        }
        if (!force && OtherInstancesRunning()) return false;

        var temp = Path.Combine(Path.GetTempPath(), $"gamechanger_update_{Guid.NewGuid():N}");
        Directory.CreateDirectory(temp);
        try
        {
            var zip = Path.Combine(temp, release.AssetName!);
            Log.Info($"Downloading {release.AssetName} ({release.Tag})...");
            using (var req = new HttpRequestMessage(HttpMethod.Get, release.AssetApiUrl))
            {
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                resp.EnsureSuccessStatusCode();
                await using var fs = File.Create(zip);
                await resp.Content.CopyToAsync(fs);
            }

            if (release.AssetSha256 != null)
            {
                await using var fs = File.OpenRead(zip);
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs));
                if (!hash.Equals(release.AssetSha256, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Error("Download failed its checksum check; nothing was changed.");
                    return false;
                }
                Log.Ok("Checksum verified.");
            }

            var staging = Path.Combine(temp, "staging");
            ZipFile.ExtractToDirectory(zip, staging);
            var newExe = Directory.GetFiles(staging, ExeName, SearchOption.AllDirectories).FirstOrDefault();
            if (newExe is null)
            {
                Log.Error($"{ExeName} wasn't found inside {release.AssetName}; nothing was changed.");
                return false;
            }

            SwapIn(newExe, backupVersion: CurrentVersion.ToString());

            // Ship-along files (tools\ffmpeg.exe, config.example.json, README, ...). config.json is never overwritten.
            var stagingRoot = Path.GetDirectoryName(newExe)!;
            foreach (var file in Directory.GetFiles(stagingRoot, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(stagingRoot, file);
                if (rel.Equals(ExeName, StringComparison.OrdinalIgnoreCase)
                    || rel.Equals("config.json", StringComparison.OrdinalIgnoreCase)
                    || rel.StartsWith("versions" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                var dest = Path.Combine(AppFolder, rel);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.Copy(file, dest, overwrite: true);
                }
                catch (Exception ex) { Log.Warn($"Couldn't update {rel}: {ex.Message}"); }
            }

            PruneBackups();
            Log.Ok($"Updated v{CurrentVersion} -> v{release.Version}. Restart GameChanger to use it. (Undo with \"GameChanger update revert\")");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Update failed: {ex.Message}");
            return false;
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { /* temp */ }
        }
    }

    // ---------- Revert ----------

    public sealed record Backup(string Path, string Version, DateTime SavedAt);

    public static List<Backup> LocalBackups()
    {
        if (!Directory.Exists(VersionsFolder)) return new();
        return Directory.GetFiles(VersionsFolder, "GameChanger-*.exe")
            .Select(f => new Backup(f, Path.GetFileNameWithoutExtension(f)["GameChanger-".Length..], File.GetLastWriteTimeUtc(f)))
            .OrderByDescending(b => b.SavedAt)
            .ToList();
    }

    /// <summary>Restores a saved version (default: the one replaced most recently). The current version is saved too, so a revert can be undone.</summary>
    public bool Revert(string? version, bool force)
    {
        var backups = LocalBackups();
        if (backups.Count == 0)
        {
            Log.Error("No saved versions to revert to.");
            return false;
        }

        var target = version is null
            ? backups[0]
            : backups.FirstOrDefault(b => b.Version.Equals(version.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            Log.Error($"Version {version} isn't saved. Saved: {string.Join(", ", backups.Select(b => "v" + b.Version))}");
            return false;
        }
        if (!force && OtherInstancesRunning()) return false;

        try
        {
            // Move the chosen backup aside first so SwapIn can save the current exe under its own name.
            var staged = Path.Combine(VersionsFolder, $"restore_{Guid.NewGuid():N}.tmp");
            File.Move(target.Path, staged);
            try
            {
                SwapIn(staged, backupVersion: CurrentVersion.ToString(), move: true);
            }
            catch
            {
                if (File.Exists(staged)) File.Move(staged, target.Path);
                throw;
            }
            Log.Ok($"Reverted v{CurrentVersion} -> v{target.Version}. Restart GameChanger to use it.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Revert failed: {ex.Message}");
            return false;
        }
    }

    // ---------- Helpers ----------

    /// <summary>Saves the running exe into versions\ and puts newExe in its place. Rolls back on failure.</summary>
    private static void SwapIn(string newExe, string backupVersion, bool move = false)
    {
        Directory.CreateDirectory(VersionsFolder);
        var exe = ExePath;
        var backup = Path.Combine(VersionsFolder, $"GameChanger-{backupVersion}.exe");
        if (File.Exists(backup)) File.Delete(backup);

        File.Move(exe, backup); // renaming a running exe is allowed on Windows
        File.SetLastWriteTimeUtc(backup, DateTime.UtcNow);
        try
        {
            if (move) File.Move(newExe, exe);
            else File.Copy(newExe, exe);
        }
        catch
        {
            if (!File.Exists(exe)) File.Move(backup, exe);
            throw;
        }
    }

    private void PruneBackups()
    {
        foreach (var old in LocalBackups().Skip(Math.Max(1, _config.KeepVersions)))
        {
            try { File.Delete(old.Path); } catch { /* in use */ }
        }
    }

    private static bool OtherInstancesRunning()
    {
        var me = Environment.ProcessId;
        var others = Process.GetProcessesByName("GameChanger").Where(p => p.Id != me).ToList();
        foreach (var p in others) p.Dispose();
        if (others.Count == 0) return false;
        Log.Error("GameChanger is still running in another window. Close it first (or add --force).");
        return true;
    }

    public void Dispose() => _http.Dispose();
}

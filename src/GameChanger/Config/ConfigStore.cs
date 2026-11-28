using System.Text.Json;

namespace GameChanger.Config;

public static class ConfigStore
{
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "config.json");

    /// <summary>Loads config.json, creating it from config.example.json (or defaults) the first time.</summary>
    public static AppConfig LoadOrCreate(string path, out bool created)
    {
        created = false;
        if (!File.Exists(path))
        {
            var example = Path.Combine(AppContext.BaseDirectory, "config.example.json");
            if (File.Exists(example)) File.Copy(example, path);
            else File.WriteAllText(path, JsonSerializer.Serialize(new AppConfig(), AppConfig.JsonOptions));
            created = true;
        }
        return AppConfig.Load(path);
    }

    /// <summary>Writes the config atomically (temp file, then replace).</summary>
    public static void Save(AppConfig config, string path)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, AppConfig.JsonOptions));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Deep copy, so a settings window can edit without touching the live config until Save.</summary>
    public static AppConfig Clone(AppConfig config) =>
        JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(config, AppConfig.JsonOptions), AppConfig.JsonOptions)!;
}

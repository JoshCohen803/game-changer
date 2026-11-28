using System.Text.Json;

namespace GameChanger.Config;

public sealed class AppConfig
{
    public string RecordingsFolder { get; set; } = @"%USERPROFILE%\Videos\GameChanger";
    /// <summary>Full path to ffmpeg.exe. Empty = tools\ffmpeg.exe next to the app, then PATH.</summary>
    public string FfmpegPath { get; set; } = "";
    public VideoConfig Video { get; set; } = new();
    public int SegmentSeconds { get; set; } = 30;
    public List<AudioTrackConfig> AudioTracks { get; set; } = new();
    public List<GameConfig> Games { get; set; } = new();
    public List<HotkeyConfig> Hotkeys { get; set; } = new();
    /// <summary>Session footage older than this is deleted (clips are kept). 0 = never.</summary>
    public int RetentionDays { get; set; } = 7;
    public bool BeepOnClip { get; set; } = true;
    /// <summary>How long the game must be gone before the session stops.</summary>
    public int GameExitGraceSeconds { get; set; } = 5;
    public UpdateConfig Updates { get; set; } = new();

    public string ResolvedRecordingsFolder => Environment.ExpandEnvironmentVariables(RecordingsFolder);
    public string SessionsFolder => Path.Combine(ResolvedRecordingsFolder, "sessions");
    public string ClipsFolder => Path.Combine(ResolvedRecordingsFolder, "clips");
    public IEnumerable<AudioTrackConfig> EnabledTracks => AudioTracks.Where(t => t.Enabled);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

    public static AppConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions)
               ?? throw new InvalidDataException($"Could not read config: {path}");
    }
}

public sealed class VideoConfig
{
    /// <summary>Which monitor to capture (0 = primary output of the first GPU).</summary>
    public int MonitorIndex { get; set; } = 0;
    public int Framerate { get; set; } = 60;
    /// <summary>hevc_nvenc, h264_nvenc, av1_nvenc, ...</summary>
    public string Encoder { get; set; } = "hevc_nvenc";
    /// <summary>Encoder preset (NVENC: p1 fastest .. p7 best). Empty = encoder default.</summary>
    public string Preset { get; set; } = "p4";
    public int BitrateKbps { get; set; } = 20000;
    /// <summary>Keyframe interval. Clips can start within this many seconds of the requested time without re-encoding.</summary>
    public double KeyframeSeconds { get; set; } = 1;
    public bool DrawMouse { get; set; } = false;
    /// <summary>Optional FFmpeg video filter applied before encoding, e.g. "scale_d3d11=1920:1080".</summary>
    public string ExtraFilter { get; set; } = "";
}

public sealed class AudioTrackConfig
{
    public string Name { get; set; } = "";
    /// <summary>Device name (exact, or part of it) or device ID. Run "GameChanger devices" to list them.</summary>
    public string Device { get; set; } = "";
    /// <summary>"loopback" = record what plays on an output device. "input" = record a microphone/input.</summary>
    public string Mode { get; set; } = "loopback";
    public bool Enabled { get; set; } = true;

    public bool IsInput => Mode.Equals("input", StringComparison.OrdinalIgnoreCase);
}

public sealed class GameConfig
{
    public string Name { get; set; } = "";
    /// <summary>Process name without .exe. Wildcards * and ? are allowed.</summary>
    public string Process { get; set; } = "";
    public bool Enabled { get; set; } = true;
}

public sealed class HotkeyConfig : System.ComponentModel.INotifyPropertyChanged
{
    private string _keys = "";
    private string _action = "clip";

    /// <summary>e.g. "Ctrl+Alt+F9"</summary>
    public string Keys
    {
        get => _keys;
        set { _keys = value; PropertyChanged?.Invoke(this, new(nameof(Keys))); }
    }

    /// <summary>"clip" or "marker"</summary>
    public string Action
    {
        get => _action;
        set { _action = value; PropertyChanged?.Invoke(this, new(nameof(Action))); }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    /// <summary>Clip length for the "clip" action.</summary>
    public int Seconds { get; set; } = 30;
    public string Label { get; set; } = "";
}

public sealed class UpdateConfig
{
    /// <summary>Check GitHub for a newer release when the app starts.</summary>
    public bool CheckOnStartup { get; set; } = true;
    /// <summary>owner/repo that publishes releases.</summary>
    public string Repository { get; set; } = "JoshCohen803/game-changer";
    public bool IncludePrereleases { get; set; } = false;
    /// <summary>Only needed if the repo is private. Can also be set with the GAMECHANGER_GITHUB_TOKEN environment variable.</summary>
    public string GitHubToken { get; set; } = "";
    /// <summary>How many previous versions to keep for reverting.</summary>
    public int KeepVersions { get; set; } = 3;
}

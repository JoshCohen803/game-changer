namespace GameChanger.Util;

public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    /// <summary>Raised for every line (level, message, full line) so the UI can show a live log.</summary>
    public static event Action<string, string, string>? Written;

    public static void Init(string folder)
    {
        if (_file != null) return;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "gamechanger.log");
        _file = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
    }

    public static void Info(string msg) => Write("INFO", msg, ConsoleColor.Gray);
    public static void Ok(string msg) => Write(" OK ", msg, ConsoleColor.Green);
    public static void Warn(string msg) => Write("WARN", msg, ConsoleColor.Yellow);
    public static void Error(string msg) => Write("FAIL", msg, ConsoleColor.Red);

    private static void Write(string level, string msg, ConsoleColor color)
    {
        var line = $"{DateTime.Now:HH:mm:ss} [{level}] {msg}";
        lock (Gate)
        {
            try
            {
                var old = Console.ForegroundColor;
                Console.ForegroundColor = color;
                Console.WriteLine(line);
                Console.ForegroundColor = old;
            }
            catch { /* no console (tray app) */ }
            _file?.WriteLine($"{DateTime.Now:yyyy-MM-dd} {line}");
        }
        RecentLog.Add(level.Trim(), msg, line);
        try { Written?.Invoke(level.Trim(), msg, line); } catch { /* UI handler */ }
    }
}

/// <summary>The last few hundred log lines, so a window opened later can show what already happened.</summary>
public static class RecentLog
{
    private static readonly Queue<(string Level, string Message, string Line)> Buffer = new();
    private static readonly object Gate = new();

    public static void Add(string level, string message, string line)
    {
        lock (Gate)
        {
            Buffer.Enqueue((level, message, line));
            while (Buffer.Count > 300) Buffer.Dequeue();
        }
    }

    public static List<(string Level, string Message, string Line)> Lines
    {
        get { lock (Gate) return Buffer.ToList(); }
    }
}

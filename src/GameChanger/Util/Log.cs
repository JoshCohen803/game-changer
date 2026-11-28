namespace GameChanger.Util;

public static class Log
{
    private static readonly object Gate = new();
    private static StreamWriter? _file;

    public static void Init(string folder)
    {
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
            var old = Console.ForegroundColor;
            Console.ForegroundColor = color;
            Console.WriteLine(line);
            Console.ForegroundColor = old;
            _file?.WriteLine($"{DateTime.Now:yyyy-MM-dd} {line}");
        }
    }
}

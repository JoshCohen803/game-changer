using System.Runtime.InteropServices;

namespace GameChanger;

/// <summary>
/// GameChanger is a windowed app, so command-line use (check, update, devices, ...)
/// attaches to the terminal it was started from, or opens a console window.
/// </summary>
internal static class ConsoleHost
{
    private const int ATTACH_PARENT_PROCESS = -1;
    private static bool _allocated;

    public static void Attach()
    {
        if (AttachConsole(ATTACH_PARENT_PROCESS))
        {
            Console.WriteLine(); // the terminal prompt has already been printed
            return;
        }
        _allocated = AllocConsole();
    }

    public static void Detach()
    {
        if (_allocated)
        {
            Console.WriteLine();
            Console.WriteLine("Press Enter to close.");
            try { Console.ReadLine(); } catch { /* closed */ }
        }
        FreeConsole();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeConsole();
}

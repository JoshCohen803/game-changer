using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using GameChanger.Config;

namespace GameChanger.Ui;

public sealed class RunningApp
{
    public string Name { get; init; } = "";
    public string Title { get; init; } = "";
    public string Process { get; init; } = "";
}

public partial class AppPickerWindow : Window
{
    private List<RunningApp> _all = new();

    public GameConfig? Result { get; private set; }

    public AppPickerWindow()
    {
        InitializeComponent();
        Load();
        FilterBox.Focus();
    }

    private void Load()
    {
        var me = Environment.ProcessId;
        var showAll = ShowAllBox.IsChecked == true;
        var apps = new Dictionary<string, RunningApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            try
            {
                if (p.Id == me || p.SessionId == 0) continue;
                var title = p.MainWindowTitle;
                var hasWindow = p.MainWindowHandle != IntPtr.Zero && !string.IsNullOrWhiteSpace(title);
                if (!hasWindow && !showAll) continue;
                if (apps.ContainsKey(p.ProcessName)) continue;

                apps[p.ProcessName] = new RunningApp
                {
                    Name = FriendlyName(p),
                    Title = title,
                    Process = p.ProcessName,
                };
            }
            catch { /* exited or access denied */ }
            finally { p.Dispose(); }
        }

        _all = apps.Values
            .Where(a => !IsSystemApp(a.Process))
            .OrderBy(a => string.IsNullOrEmpty(a.Title))
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        ApplyFilter();
    }

    private static string FriendlyName(System.Diagnostics.Process p)
    {
        try
        {
            var info = p.MainModule?.FileVersionInfo;
            if (!string.IsNullOrWhiteSpace(info?.FileDescription)) return info!.FileDescription!.Trim();
            if (!string.IsNullOrWhiteSpace(info?.ProductName)) return info!.ProductName!.Trim();
        }
        catch { /* protected process (anti-cheat etc.) */ }
        return p.ProcessName;
    }

    private static readonly HashSet<string> SystemApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ApplicationFrameHost", "TextInputHost", "SystemSettings", "ShellExperienceHost",
        "StartMenuExperienceHost", "SearchHost", "LockApp", "dwm", "csrss", "svchost", "RuntimeBroker",
    };

    private static bool IsSystemApp(string process) => SystemApps.Contains(process);

    private void ApplyFilter()
    {
        var f = FilterBox.Text.Trim();
        AppsGrid.ItemsSource = string.IsNullOrEmpty(f)
            ? _all
            : _all.Where(a => a.Name.Contains(f, StringComparison.OrdinalIgnoreCase)
                              || a.Title.Contains(f, StringComparison.OrdinalIgnoreCase)
                              || a.Process.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void Refresh_Click(object sender, RoutedEventArgs e) => Load();

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (AppsGrid.SelectedItem is not RunningApp app)
        {
            MessageBox.Show(this, "Pick a game or app from the list.", "Add");
            return;
        }
        Result = new GameConfig
        {
            Name = app.Name,
            Process = ToPattern(app.Process),
            Enabled = true,
        };
        DialogResult = true;
    }

    /// <summary>
    /// Some games put a changing build number in the process name (FiveM_b3258_GTAProcess).
    /// Replace that part with * so the entry still matches after the game updates.
    /// </summary>
    public static string ToPattern(string process) =>
        Regex.Replace(process, @"_b\d+_", "_*", RegexOptions.IgnoreCase);
}

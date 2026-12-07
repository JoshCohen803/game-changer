using System.Windows;
using System.Windows.Controls;
using GameChanger.Watch;

namespace GameChanger.Ui;

/// <summary>Settings > What to record: the running game's window, a window you pick, or the whole monitor.</summary>
public partial class MainWindow
{
    private void CaptureBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        WindowPickRow.Visibility = CaptureBox.SelectedValue as string == "window" ? Visibility.Visible : Visibility.Collapsed;
        if (WindowPickRow.Visibility == Visibility.Visible && WindowBox.Items.Count == 0) LoadWindows(WindowBox.SelectedValue as string);
    }

    private void RefreshWindows_Click(object sender, RoutedEventArgs e) => LoadWindows(WindowBox.SelectedValue as string);

    /// <summary>Lists open app windows by process; keeps the saved choice even if it isn't open now.</summary>
    private void LoadWindows(string? selected)
    {
        WindowBox.Items.Clear();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var windows = _sampleMode
            ? new List<(string, string)> { ("FiveM_b3258_GTAProcess", "FiveM® by Cfx.re"), ("Discord", "Discord"), ("chrome", "Twitch - Google Chrome") }
            : GameWindow.OpenWindows();
        foreach (var (process, title) in windows)
        {
            if (!seen.Add(process)) continue;
            WindowBox.Items.Add(new ComboBoxItem { Tag = process, Content = $"{title}  ({process}.exe)", ToolTip = $"{title}\n{process}.exe" });
        }
        if (!string.IsNullOrWhiteSpace(selected) && !seen.Contains(selected))
            WindowBox.Items.Insert(0, new ComboBoxItem { Tag = selected, Content = $"{selected}.exe (not open right now)" });
        WindowBox.SelectedValue = selected;
        WindowPickRow.Visibility = CaptureBox.SelectedValue as string == "window" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadSampleCapture()
    {
        CaptureBox.SelectedValue = "window";
        LoadWindows("FiveM_b3258_GTAProcess");
    }
}

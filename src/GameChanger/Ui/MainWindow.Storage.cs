using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using GameChanger.Storage;
using GameChanger.Util;

namespace GameChanger.Ui;

/// <summary>Settings > Storage: how much the recordings take and how much room the drive has left.</summary>
public partial class MainWindow
{
    private sealed record StorageInfo(string Drive, long Total, long Free, long Sessions, int SessionCount, long Clips, int ClipCount);

    private bool _storageBusy;

    private void StorageRefresh_Click(object sender, RoutedEventArgs e) => RefreshStorage();

    private void StorageOpen_Click(object sender, RoutedEventArgs e)
    {
        var folder = _engine.Config.ResolvedRecordingsFolder;
        try { Directory.CreateDirectory(folder); Shell.Open(folder); }
        catch (Exception ex) { Log.Warn($"Couldn't open {folder}: {ex.Message}"); }
    }

    private async void RefreshStorage()
    {
        if (_sampleMode || _storageBusy) return;
        _storageBusy = true;
        try
        {
            var config = _engine.Config;
            var info = await Task.Run(() => ReadStorage(config.ResolvedRecordingsFolder, config.SessionsFolder, config.ClipsFolder));
            ShowStorage(info);
        }
        catch (Exception ex)
        {
            StorageDrive.Text = "Couldn't read the recordings drive";
            StorageNote.Text = ex.Message;
        }
        finally { _storageBusy = false; }
    }

    private static StorageInfo ReadStorage(string root, string sessions, string clips)
    {
        var drive = new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(root))!);
        string label;
        try { label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : $"{drive.VolumeLabel} ({drive.Name.TrimEnd('\\')})"; }
        catch { label = drive.Name.TrimEnd('\\'); }

        static (long Bytes, int Count) Sum(string folder, bool dirs)
        {
            if (!Directory.Exists(folder)) return (0, 0);
            long bytes = 0;
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; } catch { /* in use or gone */ }
            }
            int count = dirs
                ? Directory.GetDirectories(folder).Length
                : Directory.EnumerateFiles(folder).Count(f => f.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase));
            return (bytes, count);
        }

        var s = Sum(sessions, dirs: true);
        var c = Sum(clips, dirs: false);
        return new StorageInfo(label, drive.TotalSize, drive.AvailableFreeSpace, s.Bytes, s.Count, c.Bytes, c.Count);
    }

    private void ShowStorage(StorageInfo info)
    {
        long other = Math.Max(0, info.Total - info.Free - info.Sessions - info.Clips);
        double total = Math.Max(1, info.Total);
        StorageDrive.Text = info.Drive;
        StorageFree.Text = $"{Gb(info.Free)} free of {Gb(info.Total)}";

        var cols = StorageBar.ColumnDefinitions;
        cols[0].Width = new GridLength(info.Sessions / total, GridUnitType.Star);
        cols[1].Width = new GridLength(info.Clips / total, GridUnitType.Star);
        cols[2].Width = new GridLength(other / total, GridUnitType.Star);
        cols[3].Width = new GridLength(info.Free / total, GridUnitType.Star);

        StorageLegend.Children.Clear();
        AddLegend((Brush)FindResource("AccentFillColorDefaultBrush"), "Full sessions", $"{Gb(info.Sessions)} · {info.SessionCount}");
        AddLegend(new SolidColorBrush(Color.FromRgb(0x6C, 0xCB, 0x5F)), "Clips", $"{Gb(info.Clips)} · {info.ClipCount}");
        AddLegend(new SolidColorBrush(Color.FromRgb(0x5B, 0x60, 0x6B)), "Other files", Gb(other));
        AddLegend(new SolidColorBrush(Color.FromRgb(0x2C, 0x2F, 0x36)), "Free", Gb(info.Free));

        var config = _engine.Config;
        double bytesPerHour = config.Video.BitrateKbps * 1000.0 / 8 * 3600 * 1.04; // video + audio tracks
        long usable = Math.Max(0, info.Free - config.MinFreeGb * 1024L * 1024 * 1024);
        var hours = usable / bytesPerHour;
        var note = $"Room for about {(hours >= 10 ? hours.ToString("F0", CultureInfo.InvariantCulture) : hours.ToString("F1", CultureInfo.InvariantCulture))} more hours of recording at {config.Video.BitrateKbps / 1000.0:0.#} Mbps";
        note += config.MinFreeGb > 0 ? $", keeping {config.MinFreeGb} GB free." : ".";
        if (config.RetentionDays > 0) note += $" Full sessions are deleted after {config.RetentionDays} days.";
        note += $"\n{config.ResolvedRecordingsFolder}";
        StorageNote.Text = note;
        StorageFree.Foreground = config.MinFreeGb > 0 && info.Free < config.MinFreeGb * 1024L * 1024 * 1024 * 1.5
            ? (Brush)FindResource("RecordBrush")
            : (Brush)FindResource("TextFillColorSecondaryBrush");
    }

    private void AddLegend(Brush color, string name, string value)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0) };
        row.Children.Add(new Rectangle { Width = 10, Height = 10, RadiusX = 2, RadiusY = 2, Fill = color, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(new TextBlock { Text = name, Foreground = (Brush)FindResource("TextFillColorPrimaryBrush"), Margin = new Thickness(0, 0, 6, 0) });
        row.Children.Add(new TextBlock { Text = value, Foreground = (Brush)FindResource("TextFillColorSecondaryBrush") });
        StorageLegend.Children.Add(row);
    }

    private static string Gb(long bytes)
    {
        double gb = bytes / 1024.0 / 1024 / 1024;
        return gb >= 1000 ? $"{gb / 1024:F2} TB" : gb >= 10 ? $"{gb:F0} GB" : $"{gb:F1} GB";
    }

    private void LoadSampleStorage() =>
        ShowStorage(new StorageInfo("Games (D:)", 2000L * 1024 * 1024 * 1024, 612L * 1024 * 1024 * 1024,
            187L * 1024 * 1024 * 1024, 14, 23L * 1024 * 1024 * 1024, 86));
}

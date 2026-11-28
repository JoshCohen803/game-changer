using System.Windows;
using System.Windows.Controls;
using GameChanger.Config;
using GameChanger.Overlay;
using GameChanger.Recording;
using GameChanger.Util;

namespace GameChanger.Ui;

public partial class ExportWindow : Window
{
    private readonly AppConfig _config;
    private readonly string _ffmpeg;
    private readonly string _clip;
    private CancellationTokenSource? _cts;
    private string? _output;

    public ExportWindow(AppConfig config, string ffmpeg, string clip)
    {
        InitializeComponent();
        _config = config;
        _ffmpeg = ffmpeg;
        _clip = clip;
        ClipName.Text = Path.GetFileName(clip);

        foreach (var s in config.Scenes) SceneBox.Items.Add(s.Name);
        SceneBox.SelectedItem = config.ActiveScene;

        var info = ClipInfo.Load(clip);
        var names = info?.Scenes.Select(m => m.Scene).Distinct().ToList() ?? new List<string>();
        AsRecordedHint.Text = names.Count switch
        {
            0 => $"No scene was logged for this clip; uses \"{config.ActiveScene}\".",
            1 => $"\"{names[0]}\" the whole time.",
            _ => $"Switches between {string.Join(", ", names.Select(n => $"\"{n}\""))} as you did while playing.",
        };
        if (config.Scenes.Count == 0)
        {
            AsRecordedHint.Text = "You have no scenes yet. Add one on the Scenes page.";
            ExportButton.IsEnabled = false;
        }
    }

    private void SceneBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) OneSceneOption.IsChecked = true;
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var scene = OneSceneOption.IsChecked == true ? SceneBox.SelectedItem as string : null;
        OptionsPanel.IsEnabled = false;
        ExportButton.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        _cts = new CancellationTokenSource();

        var progress = new Progress<OverlayExporter.Progress>(p =>
        {
            Bar.Value = p.Fraction;
            StatusText.Text = p.Text;
        });

        try
        {
            _output = await OverlayExporter.ExportAsync(_config, _ffmpeg, _clip, scene, progress, ct: _cts.Token);
            StatusText.Text = $"Saved {Path.GetFileName(_output)}";
            Bar.Value = 1;
            ShowButton.Visibility = Visibility.Visible;
            CloseButton.Content = "Close";
            ExportButton.Content = "Play";
            ExportButton.IsEnabled = true;
            ExportButton.Click -= Export_Click;
            ExportButton.Click += (_, _) => { if (_output != null) Shell.Open(_output); };
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cancelled.";
            Close();
        }
        catch (Exception ex)
        {
            Log.Error($"Export failed: {ex.Message}");
            StatusText.Text = ex.Message;
            OptionsPanel.IsEnabled = true;
            ExportButton.IsEnabled = true;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
        }
    }

    private void Show_Click(object sender, RoutedEventArgs e)
    {
        if (_output != null) Shell.ShowInFolder(_output);
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_cts != null) _cts.Cancel();
        else Close();
    }
}

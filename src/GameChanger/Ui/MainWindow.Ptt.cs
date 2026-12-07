using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GameChanger.Config;

namespace GameChanger.Ui;

/// <summary>Audio page: push-to-talk keys per track, and the switches that apply right away.</summary>
public partial class MainWindow
{
    private const string PttListening = "Press a key...";

    private void LoadPttSwitches()
    {
        PttEnabledBox.IsChecked = _engine.Config.PushToTalkEnabled;
        PttEnabledBox.Content = _engine.Config.PushToTalkEnabled ? "On" : "Off";
        PttGamesBox.IsChecked = _engine.Config.PushToTalkOnlyInGames;
        PttGamesBox.IsEnabled = _engine.Config.PushToTalkEnabled;
    }

    private void PttSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (_sampleMode) { LoadPttSwitches(); return; }
        _engine.SetPushToTalk(PttEnabledBox.IsChecked == true, PttGamesBox.IsChecked == true);
        _draft.PushToTalkEnabled = _engine.Config.PushToTalkEnabled;
        _draft.PushToTalkOnlyInGames = _engine.Config.PushToTalkOnlyInGames;
        LoadPttSwitches();
    }

    private static void SaveKey(TextBox box, string value)
    {
        if (box.DataContext is AudioTrackConfig t) t.PushToTalk = value;
    }

    private static void SetPtt(TextBox box, string value)
    {
        SaveKey(box, value);
        box.Tag = null;
        box.Text = value;
        Keyboard.ClearFocus();
    }

    private void PttBox_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Tag = box.Text; // what to restore if nothing is pressed
        box.Text = PttListening;
    }

    private void PttBox_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.Tag is string previous) { box.Tag = null; box.Text = previous; }
    }

    private void PttBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var box = (TextBox)sender;
        if (box.Tag is null) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Escape: Keyboard.ClearFocus(); return;
            case Key.Back or Key.Delete when Keyboard.Modifiers == ModifierKeys.None: SetPtt(box, ""); return;
        }

        var vk = KeyInterop.VirtualKeyFromKey(key);
        var name = Input.KeyState.Name(vk);
        bool isModifier = name is "Ctrl" or "Alt" or "Shift" or "Win";
        var parts = new List<string>();
        if (!isModifier)
        {
            var m = Keyboard.Modifiers;
            if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        }
        parts.Add(name);
        var combo = string.Join("+", parts);
        if (isModifier)
        {
            // A modifier on its own is a common push-to-talk key (e.g. Alt); keep listening in case a combo follows.
            SaveKey(box, combo);
            box.Text = combo;
            box.Tag = combo;
            return;
        }
        SetPtt(box, combo);
    }

    private void PttBox_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var box = (TextBox)sender;
        if (!box.IsKeyboardFocusWithin || box.Tag is null) return;
        var name = e.ChangedButton switch
        {
            MouseButton.XButton1 => "Mouse4",
            MouseButton.XButton2 => "Mouse5",
            MouseButton.Middle => "Mouse3",
            _ => null,
        };
        if (name is null) return;
        e.Handled = true;
        SetPtt(box, name);
    }

    private void PttClear_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AudioTrackConfig t)
        {
            t.PushToTalk = "";
            AudioList.Items.Refresh();
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GameChanger.Config;

namespace GameChanger.Ui;

/// <summary>Audio page: push-to-talk keys per track, and the switches that apply right away.</summary>
public partial class MainWindow
{
    private const string PttListening = "Press a key to add...";
    private (TextBox Box, string Key)? _pendingModifier;

    private void PttBox_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_pendingModifier is { } p && ReferenceEquals(p.Box, sender))
        {
            _pendingModifier = null;
            e.Handled = true;
            AddPtt(p.Box, p.Key);
        }
    }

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

    /// <summary>Adds a key to the track's list (or just shows it again if it's already there).</summary>
    private static void AddPtt(TextBox box, string key)
    {
        var current = box.Tag as string ?? (box.DataContext as AudioTrackConfig)?.PushToTalk ?? "";
        var keys = Input.KeyState.Split(current);
        if (!keys.Contains(key, StringComparer.OrdinalIgnoreCase)) keys.Add(key);
        SetPtt(box, string.Join(", ", keys));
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
        box.Tag = (box.DataContext as AudioTrackConfig)?.PushToTalk ?? ""; // what to restore if nothing is pressed
        box.Text = box.Tag is string { Length: > 0 } k ? $"{k}, {PttListening}" : PttListening;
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
            case Key.Back or Key.Delete when Keyboard.Modifiers == ModifierKeys.None:
                // Remove the last key in the list.
                var keys = Input.KeyState.Split(box.Tag as string);
                if (keys.Count > 0) keys.RemoveAt(keys.Count - 1);
                SetPtt(box, string.Join(", ", keys));
                return;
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
            // A modifier on its own is a common push-to-talk key (e.g. Alt), but a combo may follow:
            // wait for the key to be let go before adding it.
            box.Text = combo + "...";
            _pendingModifier = (box, combo);
            return;
        }
        _pendingModifier = null;
        AddPtt(box, combo);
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
        AddPtt(box, name);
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

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameChanger.Ui;

/// <summary>One labelled meter per audio source being recorded. Rebuilds itself when the sources change.</summary>
internal sealed class MeterPanel : Grid
{
    private readonly bool _compact;
    private readonly List<LevelMeter> _meters = new();
    private readonly List<TextBlock> _dbLabels = new();
    private string _names = "";
    private readonly TextBlock _empty;

    public MeterPanel(bool compact)
    {
        _compact = compact;
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 64 : 90) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (!compact) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        _empty = new TextBlock { Text = "Audio meters show while recording.", FontSize = compact ? 11 : 12 };
        _empty.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumnSpan(_empty, ColumnDefinitions.Count);
        Children.Add(_empty);
    }

    public void Update(IReadOnlyList<(string Name, float Level)> levels)
    {
        var names = string.Join("|", levels.Select(l => l.Name));
        if (names != _names) Rebuild(levels.Select(l => l.Name).ToList(), names);
        for (int i = 0; i < levels.Count && i < _meters.Count; i++)
        {
            _meters[i].Level = levels[i].Level;
            if (i < _dbLabels.Count)
            {
                var db = levels[i].Level > 0.00001 ? 20 * Math.Log10(levels[i].Level) : double.NegativeInfinity;
                _dbLabels[i].Text = db > -60 ? $"{db:F0} dB" : "-inf";
            }
        }
    }

    private void Rebuild(List<string> names, string key)
    {
        _names = key;
        Children.Clear();
        RowDefinitions.Clear();
        _meters.Clear();
        _dbLabels.Clear();
        if (names.Count == 0)
        {
            Children.Add(_empty);
            return;
        }
        for (int i = 0; i < names.Count; i++)
        {
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(_compact ? 20 : 26) });
            var label = new TextBlock
            {
                Text = names[i],
                FontSize = _compact ? 11 : 13,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
            Grid.SetRow(label, i);
            Children.Add(label);

            var meter = new LevelMeter { Height = _compact ? 6 : 8, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(meter, i);
            Grid.SetColumn(meter, 1);
            Children.Add(meter);
            _meters.Add(meter);

            if (!_compact)
            {
                var db = new TextBlock
                {
                    FontSize = 11,
                    FontFamily = new FontFamily("Cascadia Mono, Consolas"),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Right,
                };
                db.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                Grid.SetRow(db, i);
                Grid.SetColumn(db, 2);
                Children.Add(db);
                _dbLabels.Add(db);
            }
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StatForge.Core.Output;

namespace StatForge.App.Output;

/// <summary>Renders a <see cref="PivotTable"/> like an SPSS output table: title, nested headers, row labels, footnotes.</summary>
public static class TableView
{
    private static readonly Brush Line = new SolidColorBrush(Color.FromRgb(0xA0, 0xA0, 0xA0));
    private static readonly Brush LabelBg = new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xF9));
    private static readonly Brush HeaderFg = new SolidColorBrush(Color.FromRgb(0x26, 0x40, 0x78));

    public static FrameworkElement Create(PivotTable t)
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 14) };
        panel.Children.Add(new TextBlock
        {
            Text = t.Title, FontWeight = FontWeights.Bold, FontSize = 13, Margin = new Thickness(0, 0, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
        });

        int labelCols = System.Math.Max(t.RowLabelLevels, 1);
        int dataCols = t.DataColumnCount;
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, SnapsToDevicePixels = true };
        for (int c = 0; c < labelCols + dataCols; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        int row = 0;
        for (int h = 0; h < t.ColumnHeaders.Count; h++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool last = h == t.ColumnHeaders.Count - 1;
            for (int c = 0; c < labelCols; c++)
            {
                string text = last && c < t.CornerLabels.Count ? t.CornerLabels[c] : "";
                Add(grid, row, c, 1, text, TextAlignment.Left, header: true, top: h == 0, bottom: last, bg: LabelBg);
            }
            int col = labelCols;
            foreach (var hc in t.ColumnHeaders[h])
            {
                Add(grid, row, col, hc.Span, hc.Text, TextAlignment.Center, header: true, top: h == 0, bottom: last || hc.Span > 1);
                col += hc.Span;
            }
            row++;
        }

        bool firstData = true;
        foreach (var r in t.Rows)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            bool top = r.GroupStart || (firstData && t.ColumnHeaders.Count == 0);
            for (int c = 0; c < labelCols; c++)
            {
                string text = c < r.Labels.Count ? r.Labels[c] : "";
                // Inner-level labels get a thin line when they start a sub-group (SPSS nested rows).
                bool lineHere = top || (c > 0 && text != "" && !firstData);
                Add(grid, row, c, 1, text, TextAlignment.Left, header: false, top: lineHere, bottom: false, bg: LabelBg);
            }
            for (int c = 0; c < dataCols; c++)
            {
                string text = c < r.Cells.Count ? r.Cells[c].Display() : "";
                Add(grid, row, labelCols + c, 1, text, r.Cells.Count > c && r.Cells[c].Value == null && r.Cells[c].Text != null && !LooksNumeric(text) ? TextAlignment.Left : TextAlignment.Right,
                    header: false, top: top, bottom: false);
            }
            firstData = false;
            row++;
        }
        // Bottom rule.
        var bottomRule = new Border { BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0) };
        Grid.SetRow(bottomRule, System.Math.Max(row - 1, 0));
        Grid.SetColumnSpan(bottomRule, labelCols + dataCols);
        bottomRule.VerticalAlignment = VerticalAlignment.Bottom;
        bottomRule.Height = 1;
        bottomRule.BorderThickness = new Thickness(0, 0, 0, 1);
        grid.Children.Add(bottomRule);

        panel.Children.Add(grid);
        foreach (var f in t.Footnotes)
            panel.Children.Add(new TextBlock { Text = f, FontSize = 11, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left });
        return panel;
    }

    private static bool LooksNumeric(string s) => s.Length > 0 && (char.IsDigit(s[0]) || s[0] is '.' or '-' or '<');

    private static void Add(Grid g, int row, int col, int span, string text, TextAlignment align, bool header, bool top, bool bottom, Brush? bg = null)
    {
        var tb = new TextBlock
        {
            Text = text,
            TextAlignment = align,
            Padding = new Thickness(6, 2, 6, 2),
            TextWrapping = header ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxWidth = header ? 140 : double.PositiveInfinity,
            Foreground = header ? HeaderFg : Brushes.Black,
            VerticalAlignment = header ? VerticalAlignment.Bottom : VerticalAlignment.Center,
        };
        var b = new Border
        {
            Child = tb,
            Background = bg ?? Brushes.White,
            BorderBrush = Line,
            BorderThickness = new Thickness(0, top ? 1 : 0, 0, bottom ? 1 : 0),
        };
        Grid.SetRow(b, row);
        Grid.SetColumn(b, col);
        Grid.SetColumnSpan(b, span);
        g.Children.Add(b);
    }
}

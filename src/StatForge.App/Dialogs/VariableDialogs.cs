using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using StatForge.App.Shell;
using StatForge.Core.Data;

namespace StatForge.App.Dialogs;

/// <summary>Variable Type, Value Labels and Missing Values dialogs opened from Variable View.</summary>
public static class VariableDialogs
{
    private static Window NewDialog(Window owner, string title) => new()
    {
        Owner = owner, Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = SystemColors.ControlBrush,
    };

    private static StackPanel Buttons(Window w, Func<bool> onOk)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        Button B(string t) => new() { Content = t, MinWidth = 76, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(8, 3, 8, 3) };
        var ok = B(Loc.Ok); ok.IsDefault = true;
        ok.Click += (_, _) => { if (onOk()) w.DialogResult = true; };
        var cancel = B(Loc.Cancel); cancel.IsCancel = true;
        var help = B(Loc.Help);
        help.Click += (_, _) => MessageBox.Show(w, w.Title, Loc.Help);
        sp.Children.Add(ok); sp.Children.Add(cancel); sp.Children.Add(help);
        return sp;
    }

    private static TextBox Box(string text, double width = 70) => new() { Text = text, Width = width, Margin = new Thickness(4, 2, 0, 2) };

    private static StackPanel Row(string label, FrameworkElement control)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 2) };
        sp.Children.Add(new TextBlock { Text = label, Width = 110, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(control);
        return sp;
    }

    private static void Error(Window w, string en, string tr) => MessageBox.Show(w, Loc.T(en, tr), w.Title, MessageBoxButton.OK, MessageBoxImage.Warning);

    private static bool TryNum(string s, out double d) =>
        double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    // ---- Variable Type --------------------------------------------------------------------------

    public static void EditType(Window owner, DataEditor editor, Variable v)
    {
        var w = NewDialog(owner, Loc.T("Variable Type", "Değişken Türü"));
        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var radios = new StackPanel();
        var types = Enum.GetValues<VariableType>();
        var buttons = new Dictionary<VariableType, RadioButton>();
        foreach (var t in types)
        {
            var rb = new RadioButton { Content = Names.Of(t), Margin = new Thickness(0, 3, 0, 3), IsChecked = v.Type == t };
            buttons[t] = rb;
            radios.Children.Add(rb);
        }
        grid.Children.Add(radios);
        var right = new StackPanel { Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        var width = Box(v.Width.ToString());
        var decimals = Box(v.Decimals.ToString());
        var decRow = Row(Loc.T("Decimal Places:", "Ondalık Basamak:"), decimals);
        right.Children.Add(Row(Loc.T("Width:", "Genişlik:"), width));
        right.Children.Add(decRow);
        void Sync()
        {
            bool str = buttons[VariableType.String].IsChecked == true;
            decRow.Visibility = str ? Visibility.Hidden : Visibility.Visible;
        }
        foreach (var rb in buttons.Values) rb.Checked += (_, _) =>
        {
            Sync();
            if (buttons[VariableType.String].IsChecked == true && !v.IsString) width.Text = "8";
            if (buttons[VariableType.Date].IsChecked == true) { width.Text = "11"; decimals.Text = "0"; }
        };
        Sync();
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        var root = new StackPanel { Margin = new Thickness(4) };
        root.Children.Add(grid);
        root.Children.Add(Buttons(w, () =>
        {
            var type = buttons.First(b => b.Value.IsChecked == true).Key;
            if (!int.TryParse(width.Text, out int wd) || wd < 1 || wd > (type == VariableType.String ? 32767 : 40))
            {
                Error(w, "Width is out of range.", "Genişlik aralık dışında.");
                return false;
            }
            int dec = 0;
            if (type != VariableType.String && (!int.TryParse(decimals.Text, out dec) || dec < 0 || dec > 16 || dec >= wd))
            {
                Error(w, "Decimal places must be smaller than the width (0-16).", "Ondalık basamak sayısı genişlikten küçük olmalıdır (0-16).");
                return false;
            }
            editor.ChangeType(v, type, wd, dec);
            return true;
        }));
        w.Content = root;
        w.ShowDialog();
    }

    // ---- Value Labels ---------------------------------------------------------------------------

    public static void EditValueLabels(Window owner, DataEditor editor, Variable v)
    {
        var w = NewDialog(owner, Loc.T("Value Labels", "Değer Etiketleri"));
        var labels = v.ValueLabels.Clone();
        var value = Box("", 120);
        var label = Box("", 240);
        var list = new ListBox { Height = 160, Width = 360, Margin = new Thickness(0, 6, 0, 0) };
        string Key(object k) => k is double d ? Dataset.FormatNumber(d, v) : k.ToString()!;
        void Refill()
        {
            list.Items.Clear();
            foreach (var (k, l) in labels.Numeric) list.Items.Add(new ListBoxItem { Content = $"{Key(k)} = \"{l}\"", Tag = k });
            foreach (var (k, l) in labels.Strings) list.Items.Add(new ListBoxItem { Content = $"\"{k}\" = \"{l}\"", Tag = k });
        }
        Refill();
        var add = new Button { Content = Loc.T("_Add", "_Ekle"), MinWidth = 70, Margin = new Thickness(0, 0, 0, 4) };
        var change = new Button { Content = Loc.T("_Change", "_Değiştir"), MinWidth = 70, Margin = new Thickness(0, 0, 0, 4) };
        var remove = new Button { Content = Loc.T("_Remove", "_Kaldır"), MinWidth = 70 };
        bool Put()
        {
            if (label.Text.Length == 0 || value.Text.Length == 0) return false;
            if (v.IsString) labels.Set(value.Text, label.Text);
            else if (TryNum(value.Text, out double d)) { labels.Set(d, label.Text); }
            else { Error(w, "The value must be numeric for a numeric variable.", "Sayısal değişken için değer sayısal olmalıdır."); return false; }
            value.Text = label.Text = "";
            Refill();
            value.Focus();
            return true;
        }
        add.Click += (_, _) => Put();
        change.Click += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: var k }) { if (k is double d) labels.Remove(d); else labels.Remove((string)k); } Put(); };
        remove.Click += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: var k }) { if (k is double d) labels.Remove(d); else labels.Remove((string)k); Refill(); } };
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not ListBoxItem { Tag: var k }) return;
            value.Text = k is double d ? Key(d) : (string)k;
            label.Text = k is double dd ? labels.Get(dd) ?? "" : labels.Get((string)k) ?? "";
        };
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(Row(Loc.T("Value:", "Değer:"), value));
        root.Children.Add(Row(Loc.T("Label:", "Etiket:"), label));
        var mid = new StackPanel { Orientation = Orientation.Horizontal };
        var btns = new StackPanel { Margin = new Thickness(0, 6, 10, 0), Width = 100 };
        btns.Children.Add(add); btns.Children.Add(change); btns.Children.Add(remove);
        mid.Children.Add(btns);
        mid.Children.Add(list);
        root.Children.Add(mid);
        root.Children.Add(Buttons(w, () =>
        {
            if (value.Text.Length > 0 && label.Text.Length > 0) Put(); // SPSS asks; adding the pending pair is friendlier
            editor.SetValueLabels(v, labels);
            return true;
        }));
        w.Content = root;
        w.Loaded += (_, _) => value.Focus();
        w.ShowDialog();
    }

    // ---- Missing Values -------------------------------------------------------------------------

    public static void EditMissing(Window owner, DataEditor editor, Variable v)
    {
        var w = NewDialog(owner, Loc.T("Missing Values", "Eksik Değerler"));
        var m = v.Missing;
        var none = new RadioButton { Content = Loc.T("No missing values", "Eksik değer yok"), Margin = new Thickness(0, 3, 0, 3) };
        var discrete = new RadioButton { Content = Loc.T("Discrete missing values", "Ayrık eksik değerler"), Margin = new Thickness(0, 3, 0, 3) };
        var range = new RadioButton { Content = Loc.T("Range plus one optional discrete missing value", "Aralık artı isteğe bağlı bir ayrık eksik değer"), Margin = new Thickness(0, 3, 0, 3), IsEnabled = !v.IsString };
        string F(double d) => d.ToString("0.##########", CultureInfo.InvariantCulture);
        var d1 = Box(""); var d2 = Box(""); var d3 = Box("");
        var low = Box(""); var high = Box(""); var extra = Box("");
        var discretes = v.IsString ? m.DiscreteStrings.ToList() : m.DiscreteNumbers.Select(F).ToList();
        if (m.HasRange)
        {
            range.IsChecked = true;
            low.Text = F(m.RangeLow!.Value); high.Text = F(m.RangeHigh!.Value);
            if (discretes.Count > 0) extra.Text = discretes[0];
        }
        else if (discretes.Count > 0)
        {
            discrete.IsChecked = true;
            var boxes = new[] { d1, d2, d3 };
            for (int i = 0; i < discretes.Count && i < 3; i++) boxes[i].Text = discretes[i];
        }
        else none.IsChecked = true;

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(none);
        root.Children.Add(discrete);
        var dRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(20, 0, 0, 4) };
        dRow.Children.Add(d1); dRow.Children.Add(d2); dRow.Children.Add(d3);
        root.Children.Add(dRow);
        root.Children.Add(range);
        var rRow = new StackPanel { Margin = new Thickness(20, 0, 0, 0) };
        rRow.Children.Add(Row(Loc.T("Low:", "Alt:"), low));
        rRow.Children.Add(Row(Loc.T("High:", "Üst:"), high));
        rRow.Children.Add(Row(Loc.T("Discrete value:", "Ayrık değer:"), extra));
        root.Children.Add(rRow);
        void Sync()
        {
            dRow.IsEnabled = discrete.IsChecked == true;
            rRow.IsEnabled = range.IsChecked == true;
        }
        none.Checked += (_, _) => Sync(); discrete.Checked += (_, _) => Sync(); range.Checked += (_, _) => Sync();
        Sync();
        root.Children.Add(Buttons(w, () =>
        {
            MissingSpec spec;
            if (none.IsChecked == true) spec = MissingSpec.None;
            else if (discrete.IsChecked == true)
            {
                var texts = new[] { d1.Text, d2.Text, d3.Text }.Where(t => t.Trim().Length > 0).ToList();
                if (v.IsString) spec = texts.Count == 0 ? MissingSpec.None : MissingSpec.Discrete(texts.ToArray());
                else
                {
                    var nums = new List<double>();
                    foreach (var t in texts)
                    {
                        if (!TryNum(t, out double d)) { Error(w, $"'{t}' is not a number.", $"'{t}' bir sayı değil."); return false; }
                        nums.Add(d);
                    }
                    spec = nums.Count == 0 ? MissingSpec.None : MissingSpec.Discrete(nums.ToArray());
                }
            }
            else
            {
                if (!TryNum(low.Text, out double lo) || !TryNum(high.Text, out double hi) || lo > hi)
                {
                    Error(w, "Enter a valid range (Low ≤ High).", "Geçerli bir aralık girin (Alt ≤ Üst).");
                    return false;
                }
                double? ex = null;
                if (extra.Text.Trim().Length > 0)
                {
                    if (!TryNum(extra.Text, out double e)) { Error(w, "The discrete value must be a number.", "Ayrık değer bir sayı olmalıdır."); return false; }
                    ex = e;
                }
                spec = MissingSpec.Range(lo, hi, ex);
            }
            editor.SetProperty(v, "Missing Values", x => x.Missing, (x, val) => x.Missing = val, spec);
            return true;
        }));
        w.Content = root;
        w.ShowDialog();
    }
}

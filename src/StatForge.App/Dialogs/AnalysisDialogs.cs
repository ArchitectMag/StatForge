using System.Windows;
using System.Windows.Controls;
using StatForge.App.Shell;
using StatForge.Core.Data;

namespace StatForge.App.Dialogs;

/// <summary>Opens SPSS-style dialogs by menu command id; remembers their last settings and the recall list.</summary>
public static class AnalysisDialogs
{
    private static readonly Dictionary<string, Values> Memory = [];
    private static readonly List<string> Recent = [];
    private static Dictionary<string, DialogDef>? _defs;

    private static Dictionary<string, DialogDef> Defs => _defs ??= DialogDefinitions.All().ToDictionary(d => d.Command);

    public static bool TryOpen(string command, Window owner)
    {
        if (command == Cmd.UtilitiesVariables) { VariableInfo.ShowAll(owner); return true; }
        if (!Defs.TryGetValue(command, out var def)) return false;
        if (AppState.Current.Dataset.VariableCount == 0 && def.Items.OfType<VarBox>().Any())
        {
            MessageBox.Show(owner, Loc.T("There are no variables in the active dataset.", "Etkin veri kümesinde değişken yok."), def.Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }
        if (!Memory.TryGetValue(command, out var values)) Memory[command] = values = Defaults(def);
        new AnalysisDialog(owner, def, values, () => Defaults(def)).ShowDialog();
        return true;
    }

    public static Values Defaults(DialogDef def)
    {
        var v = new Values(AppState.Current.Dataset);
        void Walk(IEnumerable<Ctl> items)
        {
            foreach (var c in items)
            {
                switch (c)
                {
                    case Check ch: v.Set(ch.Id, ch.Default); break;
                    case Radio r: v.Set(r.Id, r.Default); break;
                    case Field f: v.Set(f.Id, f.Default); break;
                    case Group g: Walk(g.Items); break;
                    case Sub s: Walk(s.Items); break;
                }
            }
        }
        Walk(def.Items);
        return v;
    }

    /// <summary>Generates the syntax a dialog would paste with the given values (used by tests and Recall).</summary>
    public static string SyntaxFor(string command, Action<Values> configure)
    {
        var def = Defs[command];
        var v = Defaults(def);
        configure(v);
        return def.Syntax(v);
    }

    internal static void Remember(DialogDef def)
    {
        Recent.Remove(def.Command);
        Recent.Insert(0, def.Command);
        if (Recent.Count > 12) Recent.RemoveAt(Recent.Count - 1);
    }

    /// <summary>Toolbar "Recall recently used dialogs".</summary>
    public static void ShowRecall(Window owner)
    {
        var cm = new ContextMenu { PlacementTarget = owner, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        if (Recent.Count == 0)
            cm.Items.Add(new MenuItem { Header = Loc.T("(no recently used dialogs)", "(son kullanılan iletişim kutusu yok)"), IsEnabled = false });
        foreach (var id in Recent)
        {
            var mi = new MenuItem { Header = Defs[id].Title };
            string cmd = id;
            mi.Click += (_, _) => TryOpen(cmd, owner);
            cm.Items.Add(mi);
        }
        cm.IsOpen = true;
    }
}

/// <summary>Variable information (Utilities &gt; Variables, and right-click in dialogs).</summary>
public static class VariableInfo
{
    public static void Show(Window owner, Variable v) =>
        MessageBox.Show(owner, Describe(v), Loc.T("Variable Information", "Değişken Bilgisi"), MessageBoxButton.OK, MessageBoxImage.Information);

    private static string Describe(Variable v)
    {
        var lines = new List<string>
        {
            $"{Loc.T("Name", "Ad")}: {v.Name}",
            $"{Loc.T("Label", "Etiket")}: {v.Label}",
            $"{Loc.T("Type", "Tür")}: {Names.Of(v.Type)} {v.Width}{(v.IsString ? "" : "." + v.Decimals)}",
            $"{Loc.T("Missing Values", "Eksik Değerler")}: {(v.Missing.IsEmpty ? Loc.T("None", "Yok") : v.Missing.ToString())}",
            $"{Loc.T("Measurement Level", "Ölçüm Düzeyi")}: {Names.Of(v.Measure)}",
            $"{Loc.T("Value Labels", "Değer Etiketleri")}:",
        };
        foreach (var (k, l) in v.ValueLabels.Numeric) lines.Add($"   {Dataset.FormatNumber(k, v)}  {l}");
        foreach (var (k, l) in v.ValueLabels.Strings) lines.Add($"   {k}  {l}");
        return string.Join("\n", lines);
    }

    public static void ShowAll(Window owner)
    {
        var ds = AppState.Current.Dataset;
        var w = new Window
        {
            Owner = owner, Title = Loc.T("Variables", "Değişkenler"), Width = 620, Height = 420, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false, Background = SystemColors.ControlBrush,
        };
        var grid = new Grid { Margin = new Thickness(10) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var list = new ListBox();
        foreach (var v in ds.Variables)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(AnalysisDialog.MeasureIcon(v));
            sp.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(v.Label) ? v.Name : $"{v.Label} [{v.Name}]", Margin = new Thickness(4, 0, 0, 0) });
            list.Items.Add(new ListBoxItem { Content = sp, Tag = v });
        }
        var info = new TextBox { IsReadOnly = true, Margin = new Thickness(10, 0, 0, 0), FontFamily = new System.Windows.Media.FontFamily("Consolas"), TextWrapping = TextWrapping.Wrap };
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: Variable v }) info.Text = Describe(v); };
        grid.Children.Add(list);
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        w.Content = grid;
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        w.ShowDialog();
    }
}

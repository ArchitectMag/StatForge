using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using StatForge.App.Shell;
using StatForge.App.Syntax;
using StatForge.Core.Data;

namespace StatForge.App.Dialogs;

/// <summary>
/// The SPSS dialog layout: source variable list on the left, arrow buttons and target boxes in the middle,
/// sub-dialog buttons on the right edge, OK / Paste / Reset / Cancel / Help at the bottom.
/// </summary>
public sealed class AnalysisDialog : Window
{
    /// <summary>Global source-list display options (right-click menu), shared by all dialogs like in SPSS.</summary>
    public static bool ShowNames { get; set; }
    public static bool SortAlphabetically { get; set; }

    private readonly DialogDef _def;
    private readonly Values _values;
    private readonly Func<Values> _defaults;
    private readonly ListBox _source = new() { SelectionMode = SelectionMode.Extended, MinHeight = 240 };
    private readonly Dictionary<string, ListBox> _targets = [];
    private readonly Dictionary<string, Button> _arrows = [];
    private readonly Dictionary<string, Func<string>> _readers = [];
    private readonly Dictionary<string, Action<string>> _writers = [];
    private readonly List<VarBox> _boxes;
    private Button _ok = null!, _paste = null!;
    private TextBox? _varField;

    private Dataset Ds => AppState.Current.Dataset;

    public AnalysisDialog(Window owner, DialogDef def, Values values, Func<Values> defaults)
    {
        Owner = owner;
        _def = def;
        _values = values;
        _defaults = defaults;
        _boxes = def.Items.OfType<VarBox>().ToList();
        Title = def.Title;
        Width = def.Width;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.CanResizeWithGrip;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Background = Shell.Theme.Panel;
        Build();
        Load();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
    }

    // ---- layout ---------------------------------------------------------------------------------

    private void Build()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        // Bottom buttons, SPSS order.
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        _ok = Btn(Loc.Ok, (_, _) => Run(false));
        _ok.IsDefault = true;
        _paste = Btn(Loc.Paste, (_, _) => Run(true));
        var reset = Btn(Loc.Reset, (_, _) => { _values.CopyFrom(_defaults()); Load(); });
        var cancel = Btn(Loc.Cancel, (_, _) => Close());
        cancel.IsCancel = true;
        var help = Btn(Loc.Help, (_, _) => ShowHelp());
        foreach (var b in new[] { _ok, _paste, reset, cancel, help }) buttons.Children.Add(b);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);

        // Right edge: sub-dialog buttons.
        var subs = _def.Items.OfType<Sub>().ToList();
        if (subs.Count > 0)
        {
            var right = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            foreach (var s in subs)
            {
                var b = new Button { Content = Loc.T(s.En, s.Tr), Margin = new Thickness(0, 0, 0, 6), Padding = new Thickness(8, 3, 8, 3), MinWidth = 110 };
                b.Click += (_, _) => OpenSub(s);
                right.Children.Add(b);
            }
            DockPanel.SetDock(right, Dock.Right);
            root.Children.Add(right);
        }

        var main = new Grid();
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 180 });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        main.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        bool hasVars = _boxes.Count > 0 || _def.Items.Any(i => i is Field { AcceptsVars: true } || i is Group g && g.Items.Any(x => x is Field { AcceptsVars: true }));
        if (hasVars)
        {
            _source.ItemTemplate = null;
            _source.MouseDoubleClick += (_, _) => MoveFromSource(null);
            _source.SelectionChanged += (_, _) => { if (_source.SelectedItems.Count > 0) { foreach (var t in _targets.Values) t.UnselectAll(); } UpdateArrows(); };
            _source.ContextMenu = SourceMenu();
            var srcPanel = new DockPanel();
            var srcLabel = new TextBlock { Text = "", Margin = new Thickness(0, 0, 0, 2) };
            DockPanel.SetDock(srcLabel, Dock.Top);
            srcPanel.Children.Add(srcLabel);
            srcPanel.Children.Add(_source);
            Grid.SetRowSpan(srcPanel, 2);
            main.Children.Add(srcPanel);
        }

        // Targets column (arrow + box), then non-variable controls under them.
        var targets = new StackPanel();
        foreach (var vb in _boxes)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var arrow = new Button { Content = "➡", Width = 30, Height = 26, Padding = new Thickness(0), Margin = new Thickness(8, 16, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            arrow.Click += (_, _) => ArrowClick(vb);
            _arrows[vb.Id] = arrow;
            row.Children.Add(arrow);
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = Loc.T(vb.En, vb.Tr) + ":", Margin = new Thickness(0, 0, 0, 2) });
            var list = new ListBox { SelectionMode = SelectionMode.Extended, Height = vb.Multi ? 96 : 24 };
            if (!vb.Multi) ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.MouseDoubleClick += (_, _) => MoveToSource(vb);
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItems.Count > 0)
                {
                    _source.UnselectAll();
                    foreach (var other in _targets.Values.Where(o => o != list)) other.UnselectAll();
                }
                UpdateArrows();
            };
            _targets[vb.Id] = list;
            panel.Children.Add(list);
            Grid.SetColumn(panel, 1);
            row.Children.Add(panel);
            targets.Children.Add(row);
        }
        foreach (var item in _def.Items.Where(i => i is not VarBox and not Sub))
            targets.Children.Add(BuildControl(item));
        Grid.SetColumn(targets, hasVars ? 1 : 0);
        Grid.SetColumnSpan(targets, hasVars ? 2 : 3);
        main.Children.Add(targets);
        root.Children.Add(main);
        Content = root;
    }

    private static Button Btn(string text, RoutedEventHandler click)
    {
        var b = new Button { Content = text, MinWidth = 76, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(8, 3, 8, 3) };
        b.Click += click;
        return b;
    }

    /// <summary>Builds a non-variable control. Used for the main dialog and sub-dialogs.</summary>
    private FrameworkElement BuildControl(Ctl c, Dictionary<string, Func<string>>? readers = null, Dictionary<string, Action<string>>? writers = null)
    {
        readers ??= _readers;
        writers ??= _writers;
        switch (c)
        {
            case Check ch:
            {
                var cb = new CheckBox { Content = Loc.T(ch.En, ch.Tr), Margin = new Thickness(0, 3, 12, 3) };
                cb.Checked += (_, _) => Changed();
                cb.Unchecked += (_, _) => Changed();
                readers[ch.Id] = () => cb.IsChecked == true ? "1" : "0";
                writers[ch.Id] = v => cb.IsChecked = v == "1";
                return cb;
            }
            case Radio r:
            {
                var sp = new StackPanel { Margin = new Thickness(0, 3, 12, 3) };
                if (!string.IsNullOrEmpty(r.En)) sp.Children.Add(new TextBlock { Text = Loc.T(r.En, r.Tr), Margin = new Thickness(0, 0, 0, 2) });
                string group = Guid.NewGuid().ToString();
                var buttons = new List<(RadioButton B, string V)>();
                foreach (var o in r.Options)
                {
                    var rb = new RadioButton { Content = Loc.T(o.En, o.Tr), GroupName = group, Margin = new Thickness(6, 1, 0, 1) };
                    rb.Checked += (_, _) => Changed();
                    buttons.Add((rb, o.Value));
                    sp.Children.Add(rb);
                }
                readers[r.Id] = () => buttons.FirstOrDefault(b => b.B.IsChecked == true).V ?? r.Default;
                writers[r.Id] = v => { foreach (var (b, val) in buttons) b.IsChecked = val == v; };
                return sp;
            }
            case Field f:
            {
                var sp = new DockPanel { Margin = new Thickness(0, 3, 12, 3) };
                var lbl = new TextBlock { Text = Loc.T(f.En, f.Tr) + ":", VerticalAlignment = f.MultiLine ? VerticalAlignment.Top : VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
                var tb = new TextBox { MinWidth = f.MultiLine ? 0 : 60, AcceptsReturn = f.MultiLine, TextWrapping = f.MultiLine ? TextWrapping.Wrap : TextWrapping.NoWrap };
                if (f.MultiLine) { tb.Height = f.Formula || !f.AcceptsVars ? 80 : 44; tb.FontFamily = new FontFamily("Consolas"); DockPanel.SetDock(lbl, Dock.Top); }
                else tb.Width = f.Width;
                tb.TextChanged += (_, _) => Changed();
                if (f.AcceptsVars) { _varField ??= tb; tb.GotFocus += (_, _) => _varField = tb; }
                readers[f.Id] = () => tb.Text;
                writers[f.Id] = v => tb.Text = v;
                sp.Children.Add(lbl);
                if (!f.MultiLine) { tb.HorizontalAlignment = HorizontalAlignment.Left; }
                sp.Children.Add(tb);
                if (!f.Formula) return sp;
                var withPad = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                sp.Margin = new Thickness(0, 3, 0, 3);
                withPad.Children.Add(sp);
                withPad.Children.Add(FormulaPad.Build(tb));
                return withPad;
            }
            case Group g:
            {
                var box = new GroupBox { Header = Loc.T(g.En, g.Tr), Margin = new Thickness(0, 4, 0, 4), Padding = new Thickness(6, 4, 6, 4) };
                Panel inner = g.Horizontal ? new WrapPanel() : new StackPanel();
                foreach (var i in g.Items) inner.Children.Add(BuildControl(i, readers, writers));
                box.Content = inner;
                return box;
            }
            case Note n:
                return new TextBlock { Text = Loc.T(n.En, n.Tr), TextWrapping = TextWrapping.Wrap, Foreground = Shell.Theme.MutedText, Margin = new Thickness(0, 3, 0, 3) };
            default:
                return new TextBlock();
        }
    }

    // ---- values <-> controls --------------------------------------------------------------------

    private bool _loading;

    private void Load()
    {
        _loading = true;
        _values.Dataset = Ds;
        _values.Prune();
        foreach (var vb in _boxes)
        {
            var list = _targets[vb.Id];
            list.Items.Clear();
            foreach (var name in _values.Vars(vb.Id)) if (Ds.Find(name) is { } v) list.Items.Add(Item(v));
        }
        foreach (var (id, write) in _writers) write(_values.S(id));
        _loading = false;
        RefreshSource();
        Changed();
    }

    private void Store()
    {
        foreach (var vb in _boxes)
            _values.VarLists[vb.Id] = _targets[vb.Id].Items.Cast<ListBoxItem>().Select(i => ((Variable)i.Tag).Name).ToList();
        foreach (var (id, read) in _readers) _values.Fields[id] = read();
    }

    private void Changed()
    {
        if (_loading || _ok == null) return;
        Store();
        bool ok = _boxes.All(b => _values.Vars(b.Id).Count >= b.Min)
                  && AllFields(_def.Items).OfType<Field>().Where(f => f.Required).All(f => _values.S(f.Id).Trim().Length > 0);
        _ok.IsEnabled = _paste.IsEnabled = ok;
        UpdateArrows();
    }

    private static IEnumerable<Ctl> AllFields(IEnumerable<Ctl> items) =>
        items.SelectMany(i => i switch { Group g => AllFields(g.Items), Sub s => AllFields(s.Items), _ => [i] });

    // ---- variable lists -------------------------------------------------------------------------

    private ListBoxItem Item(Variable v)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(MeasureIcon(v));
        string text = ShowNames || string.IsNullOrEmpty(v.Label) ? v.Name : $"{v.Label} [{v.Name}]";
        sp.Children.Add(new TextBlock { Text = text, Margin = new Thickness(4, 0, 0, 0) });
        return new ListBoxItem { Content = sp, Tag = v, ToolTip = string.IsNullOrEmpty(v.Label) ? v.Name : $"{v.Label} [{v.Name}]" };
    }

    /// <summary>Small measurement-level icon: ruler (scale), bars (ordinal), circles (nominal), "a" (string).</summary>
    internal static FrameworkElement MeasureIcon(Variable v)
    {
        var c = new Canvas { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
        if (v.IsString)
        {
            c.Children.Add(new TextBlock { Text = "a", FontWeight = FontWeights.Bold, Foreground = Brushes.SaddleBrown, Margin = new Thickness(3, -2, 0, 0) });
            return c;
        }
        switch (v.Measure)
        {
            case MeasureLevel.Nominal:
                AddEllipse(c, 1, 7, Brushes.SteelBlue); AddEllipse(c, 7, 7, Brushes.IndianRed); AddEllipse(c, 4, 1, Brushes.SeaGreen);
                break;
            case MeasureLevel.Ordinal:
                for (int i = 0; i < 3; i++) AddRect(c, 1 + i * 4.5, 12 - (i + 1) * 3.5, 3.5, (i + 1) * 3.5, Brushes.SeaGreen);
                break;
            default:
                var ruler = new System.Windows.Shapes.Rectangle { Width = 13, Height = 5, Fill = Brushes.Goldenrod, Stroke = Brushes.DarkGoldenrod, StrokeThickness = 0.8 };
                Canvas.SetTop(ruler, 5);
                c.Children.Add(ruler);
                break;
        }
        return c;
    }

    private static void AddEllipse(Canvas c, double x, double y, Brush b)
    {
        var e = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = b };
        Canvas.SetLeft(e, x); Canvas.SetTop(e, y);
        c.Children.Add(e);
    }

    private static void AddRect(Canvas c, double x, double y, double w, double h, Brush b)
    {
        var r = new System.Windows.Shapes.Rectangle { Width = w, Height = h, Fill = b };
        Canvas.SetLeft(r, x); Canvas.SetTop(r, y);
        c.Children.Add(r);
    }

    private bool AllNumericOnly => _boxes.Count > 0 && _boxes.All(b => b.NumericOnly);

    private void RefreshSource()
    {
        var used = _targets.Values.SelectMany(l => l.Items.Cast<ListBoxItem>()).Select(i => (Variable)i.Tag).ToHashSet();
        IEnumerable<Variable> vars = Ds.Variables.Where(v => !used.Contains(v) && !(AllNumericOnly && v.IsString));
        if (SortAlphabetically) vars = vars.OrderBy(v => ShowNames || string.IsNullOrEmpty(v.Label) ? v.Name : v.Label, StringComparer.CurrentCultureIgnoreCase);
        _source.Items.Clear();
        foreach (var v in vars) _source.Items.Add(Item(v));
    }

    private ContextMenu SourceMenu()
    {
        var cm = new ContextMenu();
        MenuItem M(string en, string tr, Action a, bool check)
        {
            var mi = new MenuItem { Header = Loc.T(en, tr), IsCheckable = true, IsChecked = check };
            mi.Click += (_, _) => { a(); _source.ContextMenu = SourceMenu(); Load(); };
            return mi;
        }
        cm.Items.Add(M("Display Variable Names", "Değişken Adlarını Göster", () => ShowNames = true, ShowNames));
        cm.Items.Add(M("Display Variable Labels", "Değişken Etiketlerini Göster", () => ShowNames = false, !ShowNames));
        cm.Items.Add(new Separator());
        cm.Items.Add(M("Sort Alphabetically", "Alfabetik Sırala", () => SortAlphabetically = true, SortAlphabetically));
        cm.Items.Add(M("Sort by File Order", "Dosya Sırasına Göre Sırala", () => SortAlphabetically = false, !SortAlphabetically));
        cm.Items.Add(new Separator());
        var info = new MenuItem { Header = Loc.T("Variable Information...", "Değişken Bilgisi...") };
        info.Click += (_, _) =>
        {
            if (_source.SelectedItem is ListBoxItem { Tag: Variable v }) VariableInfo.Show(this, v);
        };
        cm.Items.Add(info);
        return cm;
    }

    private void UpdateArrows()
    {
        foreach (var vb in _boxes)
        {
            bool back = _targets[vb.Id].SelectedItems.Count > 0;
            _arrows[vb.Id].Content = back ? "⬅" : "➡";
            _arrows[vb.Id].IsEnabled = back || _source.SelectedItems.Count > 0;
        }
    }

    private void ArrowClick(VarBox vb)
    {
        if (_targets[vb.Id].SelectedItems.Count > 0) MoveToSource(vb);
        else MoveFromSource(vb);
    }

    /// <summary>Moves the selected source variables to <paramref name="vb"/> (or the first box that accepts them).</summary>
    private void MoveFromSource(VarBox? vb)
    {
        var selected = _source.SelectedItems.Cast<ListBoxItem>().Select(i => (Variable)i.Tag).ToList();
        if (selected.Count == 0) return;
        if (vb == null && _boxes.Count == 0 && _varField != null)
        {
            InsertIntoField(selected[0].Name);
            return;
        }
        vb ??= _boxes.FirstOrDefault(b => b.Multi || _targets[b.Id].Items.Count == 0) ?? _boxes.FirstOrDefault();
        if (vb == null) return;
        var list = _targets[vb.Id];
        foreach (var v in selected)
        {
            if (vb.NumericOnly && v.IsString)
            {
                MessageBox.Show(this, Loc.T($"{v.Name} is a string variable. This box accepts numeric variables only.",
                    $"{v.Name} bir dizgi değişkenidir. Bu kutu yalnızca sayısal değişken kabul eder."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                continue;
            }
            if (!vb.Multi) list.Items.Clear(); // single box: the new variable replaces the old one
            list.Items.Add(Item(v));
            if (!vb.Multi) break;
        }
        RefreshSource();
        Changed();
    }

    private void MoveToSource(VarBox vb)
    {
        var list = _targets[vb.Id];
        foreach (var item in list.SelectedItems.Cast<ListBoxItem>().ToList()) list.Items.Remove(item);
        RefreshSource();
        Changed();
    }

    private void InsertIntoField(string name)
    {
        if (_varField == null) return;
        int pos = _varField.CaretIndex;
        string ins = (pos > 0 && !char.IsWhiteSpace(_varField.Text[pos - 1]) && _varField.Text[pos - 1] != '(' ? " " : "") + name;
        _varField.Text = _varField.Text.Insert(pos, ins);
        _varField.CaretIndex = pos + ins.Length;
        _varField.Focus();
    }

    // ---- sub-dialogs ----------------------------------------------------------------------------

    private void OpenSub(Sub s)
    {
        Store();
        var backup = _values.Clone();
        var readers = new Dictionary<string, Func<string>>();
        var writers = new Dictionary<string, Action<string>>();
        var w = new Window
        {
            Owner = this, Title = $"{_def.Title}: {Loc.T(s.En, s.Tr).TrimEnd('.', '…')}", SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Background = Shell.Theme.Panel, MinWidth = 300,
        };
        var root = new StackPanel { Margin = new Thickness(12) };
        foreach (var c in s.Items) root.Children.Add(BuildControl(c, readers, writers));
        foreach (var (id, write) in writers) write(_values.S(id));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var cont = Btn(Loc.Continue, (_, _) => { foreach (var (id, read) in readers) _values.Fields[id] = read(); w.DialogResult = true; });
        cont.IsDefault = true;
        var cancel = Btn(Loc.Cancel, (_, _) => w.DialogResult = false);
        cancel.IsCancel = true;
        var help = Btn(Loc.Help, (_, _) => ShowHelp());
        buttons.Children.Add(cont); buttons.Children.Add(cancel); buttons.Children.Add(help);
        root.Children.Add(buttons);
        w.Content = root;
        if (w.ShowDialog() != true) _values.CopyFrom(backup);
        Changed();
    }

    // ---- OK / Paste -----------------------------------------------------------------------------

    private void Run(bool paste)
    {
        Store();
        if (_def.Validate?.Invoke(_values) is { } error)
        {
            MessageBox.Show(this, error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string syntax = _def.Syntax(_values);
        AnalysisDialogs.Remember(_def);
        Close();
        if (paste) SyntaxWindow.PasteSyntax(syntax);
        else SyntaxRunner.Run(syntax, Owner);
    }

    private void ShowHelp()
    {
        string cmd = _def.Syntax(_values).Split(new[] { ' ', '\n', '.' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        MessageBox.Show(this,
            Loc.T($"This dialog creates {cmd} command syntax.\n\nOK runs it; Paste writes it to the Syntax Editor, where it can be edited, saved as .sps and run later with Ctrl+R.\nReset restores the defaults. The dialog remembers your last selections.",
                  $"Bu iletişim kutusu {cmd} komut sözdizimini oluşturur.\n\nTamam komutu çalıştırır; Yapıştır komutu Sözdizimi Düzenleyicisine yazar, orada düzenlenip .sps olarak kaydedilebilir ve Ctrl+R ile çalıştırılabilir.\nSıfırla varsayılanlara döner. İletişim kutusu son seçimlerinizi hatırlar."),
            Loc.Help, MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

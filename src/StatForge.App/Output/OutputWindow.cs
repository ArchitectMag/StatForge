using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ScottPlot.WPF;
using StatForge.App.Shell;
using StatForge.App.Syntax;
using StatForge.Core.Output;

namespace StatForge.App.Output;

/// <summary>The Output Viewer: outline pane on the left, contents pane on the right (SPSS layout).</summary>
public sealed class OutputWindow : Window
{
    private static OutputWindow? _instance;
    private static AppState State => AppState.Current;

    private readonly TreeView _outline = new() { BorderThickness = new Thickness(0) };
    private readonly StackPanel _content = new() { Margin = new Thickness(16, 10, 16, 40) };
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _status = new() { Margin = new Thickness(6, 1, 6, 1) };
    private readonly TreeViewItem _root = new() { IsExpanded = true };
    private readonly Dictionary<OutputItem, FrameworkElement> _elements = [];
    private readonly Dictionary<FrameworkElement, TreeViewItem> _nodes = [];
    private FrameworkElement? _selected;

    public static new void Show()
    {
        _instance ??= new OutputWindow();
        if (!_instance.IsVisible) ((Window)_instance).Show();
        if (_instance.WindowState == WindowState.Minimized) _instance.WindowState = WindowState.Normal;
        _instance.Activate();
    }

    public static bool IsOpen => _instance?.IsVisible == true;

    private OutputWindow()
    {
        Width = 1100; Height = 760;
        Background = Shell.Theme.Surface;
        _scroll = new ScrollViewer { Content = _content, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

        var menu = new Menu();
        var dock = new DockPanel();
        DockPanel.SetDock(menu, Dock.Top);
        dock.Children.Add(menu);
        var status = new StatusBar();
        status.Items.Add(_status);
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(status);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var outlineHost = new Border { Child = _outline, Background = Shell.Theme.Sidebar };
        split.Children.Add(outlineHost);
        var splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Shell.Theme.Splitter };
        Grid.SetColumn(splitter, 1);
        split.Children.Add(splitter);
        Grid.SetColumn(_scroll, 2);
        split.Children.Add(_scroll);
        dock.Children.Add(split);
        Content = dock;

        _outline.Items.Add(_root);
        _outline.SelectedItemChanged += (_, e) =>
        {
            if (e.NewValue is TreeViewItem { Tag: FrameworkElement fe }) { Select(fe); fe.BringIntoView(); }
        };

        BuildMenu(menu);
        Loc.LanguageChanged += (_, _) => { BuildMenu(menu); ApplyLanguage(); };
        ApplyLanguage();

        foreach (var p in State.Output.Procedures) Append(p);
        State.Output.ProcedureAdded += (_, p) => Dispatcher.Invoke(() =>
        {
            var first = Append(p);
            if (first != null) Dispatcher.BeginInvoke(() => first.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
        });

        State.Output.Reset += (_, _) => Dispatcher.Invoke(() =>
        {
            _content.Children.Clear();
            _root.Items.Clear();
            _elements.Clear();
            _nodes.Clear();
            _selected = null;
            foreach (var p in State.Output.Procedures) Append(p);
            ApplyLanguage();
        });

        RegisterShortcuts();
        Closing += (_, e) => { e.Cancel = true; Hide(); }; // SPSS keeps the Viewer document; closing hides it.
    }

    private void ApplyLanguage()
    {
        Title = $"{State.Output.Name} [{Loc.T("Document1", "Belge1")}] - StatForge {Loc.T("Viewer", "Görüntüleyici")}";
        _root.Header = Loc.T("Output", "Çıktı");
        _status.Text = Loc.ProcessorReady;
    }

    private void BuildMenu(Menu menu)
    {
        menu.Items.Clear();
        MenuItem M(string en, string tr, Action? act = null, string? gesture = null)
        {
            var mi = new MenuItem { Header = Loc.T(en, tr), InputGestureText = gesture ?? "" };
            if (act != null) mi.Click += (_, _) => act();
            return mi;
        }
        var file = M("_File", "_Dosya");
        file.Items.Add(M("Export...", "Dışa Aktar...", ExportHtml));
        file.Items.Add(new Separator());
        file.Items.Add(M("Close", "Kapat", Hide));
        var edit = M("_Edit", "Dü_zenle");
        edit.Items.Add(M("Copy", "Kopyala", CopySelected, "Ctrl+C"));
        edit.Items.Add(M("Delete", "Sil", DeleteSelected, "Del"));
        edit.Items.Add(new Separator());
        edit.Items.Add(M("Select All", "Tümünü Seç", SelectAll, "Ctrl+A"));
        edit.Items.Add(M("Clear Output", "Çıktıyı Temizle", ClearAll));
        var window = M("_Window", "_Pencere");
        window.Items.Add(M("Go to Data Editor", "Veri Düzenleyiciye Git", () => Application.Current.MainWindow?.Activate()));
        window.Items.Add(M("Go to Syntax Editor", "Sözdizimi Düzenleyicisine Git", SyntaxWindow.ShowOrCreate));
        menu.Items.Add(file);
        menu.Items.Add(edit);
        menu.Items.Add(window);
    }

    private void RegisterShortcuts()
    {
        void Bind(Key k, ModifierKeys m, Action a)
        {
            var cmd = new RoutedCommand();
            CommandBindings.Add(new CommandBinding(cmd, (_, _) => a()));
            InputBindings.Add(new KeyBinding(cmd, k, m));
        }
        Bind(Key.A, ModifierKeys.Control, SelectAll);
        Bind(Key.C, ModifierKeys.Control, CopySelected);
        Bind(Key.Delete, ModifierKeys.None, DeleteSelected);
        Bind(Key.N, ModifierKeys.Control, () => ((MainWindow)Application.Current.MainWindow).Execute(Cmd.FileNewData));
        Bind(Key.O, ModifierKeys.Control, () => ((MainWindow)Application.Current.MainWindow).Execute(Cmd.FileOpenData));    }

    // ---- building contents ----------------------------------------------------------------------

    private FrameworkElement? Append(OutputProcedure p)
    {
        var procNode = new TreeViewItem { Header = p.Name, IsExpanded = true };
        _root.Items.Add(procNode);
        FrameworkElement? first = null;

        if (!string.IsNullOrWhiteSpace(p.Syntax))
        {
            var log = Wrap(new TextBlock
            {
                Text = p.Syntax.TrimEnd(), FontFamily = new FontFamily("Consolas"), FontSize = 12,
                Foreground = Shell.Theme.Text, Margin = new Thickness(0, 6, 0, 6),
            }, null);
            first = log;
            procNode.Items.Add(Node("Log", log));
            procNode.Tag = log;
        }
        foreach (var item in p.Items)
        {
            FrameworkElement view = item switch
            {
                OutputTitle t => new TextBlock { Text = t.Title, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) },
                OutputText { Kind: OutputTextKind.Warning } w => Box(w.Text, Shell.Theme.WarningBack, Shell.Theme.WarningBorder, "Warnings"),
                OutputText { Kind: OutputTextKind.Error } er => Box(er.Text, Shell.Theme.ErrorBack, Shell.Theme.ErrorBorder, "Error"),
                OutputText tx => new TextBlock { Text = tx.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8), MaxWidth = 800, HorizontalAlignment = HorizontalAlignment.Left },
                PivotTable pt => TableView.Create(pt),
                ChartItem ch => Chart(ch),
                _ => new TextBlock { Text = item.Title },
            };
            var wrapped = Wrap(view, item);
            first ??= wrapped;
            if (procNode.Tag == null) procNode.Tag = wrapped;
            procNode.Items.Add(Node(item.OutlineLabel, wrapped));
        }
        return first;
    }

    private static FrameworkElement Box(string text, Brush bg, Brush border, string title)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) });
        sp.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        return new Border
        {
            Child = sp, Background = bg, BorderBrush = border, BorderThickness = new Thickness(1),
            Padding = new Thickness(8), Margin = new Thickness(0, 6, 0, 10), MaxWidth = 700, HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    private static FrameworkElement Chart(ChartItem ch)
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 14) };
        var wpf = new WpfPlot { Width = 560, Height = 420 };
        ChartRenderer.Apply(wpf.Plot, ch.Spec);
        wpf.Refresh();
        // Redraw in the new colours when the theme changes while the chart is on screen.
        EventHandler redraw = (_, _) => { ChartRenderer.Apply(wpf.Plot, ch.Spec); wpf.Refresh(); };
        wpf.Loaded += (_, _) => Shell.Theme.Changed += redraw;
        wpf.Unloaded += (_, _) => Shell.Theme.Changed -= redraw;
        sp.Children.Add(wpf);
        return sp;
    }

    private FrameworkElement Wrap(FrameworkElement view, OutputItem? item)
    {
        var b = new Border
        {
            Child = view, BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Padding = new Thickness(4, 0, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Left, Tag = item, Background = Brushes.Transparent,
        };
        b.MouseLeftButtonDown += (_, _) =>
        {
            Select(b);
            if (_nodes.TryGetValue(b, out var node)) { node.IsSelected = true; }
        };
        var cm = new ContextMenu();
        var copy = new MenuItem { Header = Loc.T("Copy", "Kopyala") };
        copy.Click += (_, _) => { Select(b); CopySelected(); };
        cm.Items.Add(copy);
        var delete = new MenuItem { Header = Loc.T("Delete", "Sil"), InputGestureText = "Delete" };
        delete.Click += (_, _) => { Select(b); DeleteSelected(); };
        cm.Items.Add(delete);
        cm.Items.Add(new Separator());
        var export = new MenuItem { Header = Loc.T("Export...", "Dışa Aktar...") };
        export.Click += (_, _) => ExportHtml();
        cm.Items.Add(export);
        // Right-click selects the item first, as in the SPSS Viewer.
        b.PreviewMouseRightButtonDown += (_, _) => { Select(b); if (_nodes.TryGetValue(b, out var n)) n.IsSelected = true; };
        b.ContextMenu = cm;
        _content.Children.Add(b);
        if (item != null) _elements[item] = b;
        return b;
    }

    private TreeViewItem Node(string header, FrameworkElement target)
    {
        var n = new TreeViewItem { Header = header, Tag = target };
        _nodes[target] = n;
        return n;
    }

    private void Select(FrameworkElement fe)
    {
        if (_selected is Border old) old.BorderBrush = Brushes.Transparent;
        _selected = fe;
        if (fe is Border b) b.BorderBrush = Shell.Theme.Selection;
    }

    // ---- commands -------------------------------------------------------------------------------

    private void SelectAll()
    {
        foreach (var child in _content.Children.OfType<Border>()) child.BorderBrush = Shell.Theme.SelectionSoft;
        _selected = null;
    }

    private void CopySelected()
    {
        var items = _selected is Border { Tag: OutputItem one } ? [one] : State.Output.Procedures.SelectMany(p => p.Items).ToList();
        var text = string.Join(Environment.NewLine + Environment.NewLine, items.Select(i => i switch
        {
            PivotTable t => t.ToText(),
            OutputText tx => tx.Text,
            _ => i.Title,
        }));
        if (text.Length > 0) Clipboard.SetText(text);
    }

    private void DeleteSelected()
    {
        if (_selected is not Border { Tag: OutputItem item } b) return;
        foreach (var p in State.Output.Procedures) p.Items.Remove(item);
        _content.Children.Remove(b);
        if (_nodes.TryGetValue(b, out var node) && node.Parent is TreeViewItem parent) parent.Items.Remove(node);
        _selected = null;
    }

    private void ClearAll()
    {
        State.Output.Clear();
        _content.Children.Clear();
        _root.Items.Clear();
        _elements.Clear();
        _nodes.Clear();
        _selected = null;
    }

    private void ExportHtml()
    {
        var dlg = new SaveFileDialog { Filter = "HTML (*.htm, *.html)|*.htm;*.html", FileName = State.Output.Name, Title = Loc.T("Export Output", "Çıktıyı Dışa Aktar") };
        if (dlg.ShowDialog(this) != true) return;
        File.WriteAllText(dlg.FileName, HtmlExporter.Export(State.Output));
    }
}

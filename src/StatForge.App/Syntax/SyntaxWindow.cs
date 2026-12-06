using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using StatForge.App.Output;
using StatForge.App.Shell;
using StatForge.Stats.Syntax;

namespace StatForge.App.Syntax;

/// <summary>The Syntax Editor: edit and run command syntax, with the IBM-documented editing shortcuts.</summary>
public sealed class SyntaxWindow : Window
{
    private static readonly List<SyntaxWindow> Open = [];
    private static SyntaxWindow? _designated;
    private static int _counter;

    private readonly TextBox _editor = new()
    {
        AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Consolas"), FontSize = 13,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        BorderThickness = new Thickness(0), Padding = new Thickness(4),
    };
    private readonly TextBlock _lineNumbers = new()
    {
        FontFamily = new FontFamily("Consolas"), FontSize = 13, Foreground = Shell.Theme.MutedText, Padding = new Thickness(6, 5, 6, 0),
        TextAlignment = TextAlignment.Right, Background = Shell.Theme.Sidebar,
    };
    private readonly TextBlock _status = new() { Margin = new Thickness(6, 1, 6, 1) };
    private readonly TextBlock _position = new() { Margin = new Thickness(6, 1, 6, 1) };
    private readonly Menu _menu = new();
    private string? _path;
    private bool _dirty;
    private readonly string _name;

    public static void OpenNew() => Create().Show();

    public static void ShowOrCreate()
    {
        var w = _designated ?? Open.LastOrDefault() ?? Create();
        w.Show();
        w.Activate();
    }

    public static void OpenFile(Window owner)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Syntax", "Sözdizimi") + " (*.sps)|*.sps|" + Loc.T("All files", "Tüm dosyalar") + " (*.*)|*.*" };
        if (dlg.ShowDialog(owner) != true) return;
        var w = Create();
        w.Load(dlg.FileName);
        w.Show();
    }

    public static void OpenPath(string path)
    {
        var w = Create();
        w.Load(path);
        w.Show();
    }

    /// <summary>Dialog Paste button: appends syntax to the designated Syntax Editor, opening one if needed.</summary>
    public static void PasteSyntax(string syntax)
    {
        var w = _designated ?? Open.LastOrDefault() ?? Create();
        w.Show();
        w.Activate();
        var e = w._editor;
        string text = e.Text;
        if (text.Length > 0 && !text.EndsWith('\n')) text += Environment.NewLine;
        e.Text = text + syntax.Replace("\r\n", "\n").Replace("\n", Environment.NewLine) + Environment.NewLine;
        e.CaretIndex = e.Text.Length;
        e.ScrollToEnd();
        e.Focus();
    }

    private static SyntaxWindow Create()
    {
        var w = new SyntaxWindow();
        Open.Add(w);
        _designated = w;
        return w;
    }

    private SyntaxWindow()
    {
        _name = $"Syntax{++_counter}";
        Width = 900; Height = 640;
        var dock = new DockPanel();
        DockPanel.SetDock(_menu, Dock.Top);
        dock.Children.Add(_menu);
        var toolbar = new ToolBar();
        DockPanel.SetDock(toolbar, Dock.Top);
        dock.Children.Add(toolbar);
        var status = new StatusBar();
        status.Items.Add(_status);
        status.Items.Add(new Separator());
        status.Items.Add(_position);
        DockPanel.SetDock(status, Dock.Bottom);
        dock.Children.Add(status);

        var editorGrid = new Grid();
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var gutter = new ScrollViewer { Content = _lineNumbers, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        editorGrid.Children.Add(gutter);
        Grid.SetColumn(_editor, 1);
        editorGrid.Children.Add(_editor);
        dock.Children.Add(editorGrid);
        Content = dock;

        _editor.TextChanged += (_, _) => { _dirty = true; UpdateLineNumbers(); UpdateTitle(); };
        _editor.SelectionChanged += (_, _) => UpdatePosition();
        _editor.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => gutter.ScrollToVerticalOffset(e.VerticalOffset)));
        Activated += (_, _) => _designated = this;
        Closing += OnClosing;
        _editor.ContextMenu = EditorMenu();
        Closed += (_, _) => { Open.Remove(this); if (_designated == this) _designated = Open.LastOrDefault(); };

        BuildMenu();
        BuildToolbar(toolbar);
        RegisterShortcuts();
        Loc.LanguageChanged += (_, _) => { BuildMenu(); UpdateTitle(); _status.Text = Loc.ProcessorReady; };
        _status.Text = Loc.ProcessorReady;
        _dirty = false;
        UpdateLineNumbers();
        UpdateTitle();
        UpdatePosition();
        Loaded += (_, _) => _editor.Focus();
    }

    // ---- UI -------------------------------------------------------------------------------------

    private void BuildMenu()
    {
        _menu.Items.Clear();
        MenuItem M(string en, string tr, Action? act = null, string? cmd = null)
        {
            var mi = new MenuItem { Header = Loc.T(en, tr) };
            if (cmd != null) mi.InputGestureText = ShortcutMap.GestureFor(cmd, ShortcutScope.Syntax) ?? "";
            if (act != null) mi.Click += (_, _) => act();
            return mi;
        }
        var file = M("_File", "_Dosya");
        file.Items.Add(M("New Syntax", "Yeni Sözdizimi", OpenNew));
        file.Items.Add(M("Open Syntax...", "Sözdizimi Aç...", () => OpenFile(this)));
        file.Items.Add(new Separator());
        file.Items.Add(M("Save", "Kaydet", () => Save(false), Cmd.FileSave));
        file.Items.Add(M("Save As...", "Farklı Kaydet...", () => Save(true)));
        file.Items.Add(new Separator());
        file.Items.Add(M("Close", "Kapat", Close));

        var edit = M("_Edit", "Dü_zenle");
        edit.Items.Add(M("Undo", "Geri Al", () => _editor.Undo(), Cmd.EditUndo));
        edit.Items.Add(M("Redo", "Yinele", () => _editor.Redo(), Cmd.EditRedo));
        edit.Items.Add(new Separator());
        edit.Items.Add(M("Cut", "Kes", _editor.Cut, Cmd.EditCut));
        edit.Items.Add(M("Copy", "Kopyala", _editor.Copy, Cmd.EditCopy));
        edit.Items.Add(M("Paste", "Yapıştır", _editor.Paste, Cmd.EditPaste));
        edit.Items.Add(M("Select All", "Tümünü Seç", _editor.SelectAll));

        var tools = M("_Tools", "_Araçlar");
        tools.Items.Add(M("Join Lines", "Satırları Birleştir", JoinLines, Cmd.SyntaxJoinLines));
        tools.Items.Add(M("Duplicate Line", "Satırı Çoğalt", DuplicateLine, Cmd.SyntaxDuplicateLine));
        tools.Items.Add(M("Delete Line", "Satırı Sil", DeleteLine, Cmd.SyntaxDeleteLine));
        tools.Items.Add(M("Remove Empty Lines", "Boş Satırları Kaldır", RemoveEmptyLines, Cmd.SyntaxRemoveEmptyLines));
        tools.Items.Add(M("Move Line Up", "Satırı Yukarı Taşı", () => MoveLine(-1), Cmd.SyntaxMoveLineUp));
        tools.Items.Add(M("Move Line Down", "Satırı Aşağı Taşı", () => MoveLine(1), Cmd.SyntaxMoveLineDown));
        var trim = M("Trim", "Kırp");
        trim.Items.Add(M("Trim Leading Spaces", "Baştaki Boşlukları Kırp", () => Trim(true, false), Cmd.SyntaxTrimLeading));
        trim.Items.Add(M("Trim Trailing Spaces", "Sondaki Boşlukları Kırp", () => Trim(false, true), Cmd.SyntaxTrimTrailing));
        trim.Items.Add(M("Trim Leading and Trailing", "Baş ve Sondaki Boşlukları Kırp", () => Trim(true, true), Cmd.SyntaxTrimBoth));
        tools.Items.Add(trim);

        var run = M("_Run", "Ç_alıştır");
        run.Items.Add(M("All", "Tümü", RunAll));
        run.Items.Add(M("Selection", "Seçim", RunSelection, Cmd.RunSelection));
        run.Items.Add(M("To End", "Sona Kadar", RunToEnd));

        var window = M("_Window", "_Pencere");
        window.Items.Add(M("Go to Data Editor", "Veri Düzenleyiciye Git", () => Application.Current.MainWindow?.Activate()));
        window.Items.Add(M("Go to Output", "Çıktıya Git", OutputWindow.Show));

        _menu.Items.Add(file);
        _menu.Items.Add(edit);
        _menu.Items.Add(run);
        _menu.Items.Add(tools);
        _menu.Items.Add(window);
    }

    private void BuildToolbar(ToolBar tb)
    {
        Button B(string glyph, string en, string tr, Action a)
        {
            var b = new Button { Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 }, ToolTip = Loc.T(en, tr), Focusable = false, Padding = new Thickness(4, 2, 4, 2) };
            b.Click += (_, _) => a();
            return b;
        }
        tb.Items.Add(B("", "Open", "Aç", () => OpenFile(this)));
        tb.Items.Add(B("", "Save", "Kaydet", () => Save(false)));
        tb.Items.Add(new Separator());
        tb.Items.Add(B("", "Run Selection", "Seçimi Çalıştır", RunSelection));
    }

    private void RegisterShortcuts()
    {
        void Bind(string id, Action a)
        {
            foreach (var s in ShortcutMap.All.Where(x => x.CommandId == id && x.Scope is ShortcutScope.Syntax or ShortcutScope.Global))
            {
                var cmd = new RoutedCommand();
                CommandBindings.Add(new CommandBinding(cmd, (_, e) => { a(); e.Handled = true; }));
                var kb = new KeyBinding(cmd, s.Key, s.Modifiers);
                _editor.InputBindings.Add(kb);
            }
        }
        Bind(Cmd.RunSelection, RunSelection);
        Bind(Cmd.FileSave, () => Save(false));
        Bind(Cmd.FileOpenData, () => ((MainWindow)Application.Current.MainWindow).Execute(Cmd.FileOpenData));
        Bind(Cmd.FileNewData, () => ((MainWindow)Application.Current.MainWindow).Execute(Cmd.FileNewData));
        Bind(Cmd.SyntaxJoinLines, JoinLines);
        Bind(Cmd.SyntaxDuplicateLine, DuplicateLine);
        Bind(Cmd.SyntaxDeleteLine, DeleteLine);
        Bind(Cmd.SyntaxRemoveEmptyLines, RemoveEmptyLines);
        Bind(Cmd.SyntaxTrimLeading, () => Trim(true, false));
        Bind(Cmd.SyntaxTrimTrailing, () => Trim(false, true));
        Bind(Cmd.SyntaxTrimBoth, () => Trim(true, true));
        Bind(Cmd.SyntaxMoveLineUp, () => MoveLine(-1));
        Bind(Cmd.SyntaxMoveLineDown, () => MoveLine(1));
        // Alt+Up/Down arrive as SystemKey; KeyBinding handles Alt+arrow only through PreviewKeyDown.
        _editor.PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System && e.SystemKey is Key.Up or Key.Down)
            {
                MoveLine(e.SystemKey == Key.Up ? -1 : 1);
                e.Handled = true;
            }
        };
    }

    private void UpdateLineNumbers()
    {
        int n = _editor.LineCount < 1 ? 1 : _editor.LineCount;
        var sb = new StringBuilder();
        for (int i = 1; i <= n; i++) sb.Append(i).Append('\n');
        _lineNumbers.Text = sb.ToString();
    }

    private void UpdatePosition()
    {
        int line = _editor.GetLineIndexFromCharacterIndex(_editor.CaretIndex);
        int col = line >= 0 ? _editor.CaretIndex - _editor.GetCharacterIndexFromLineIndex(line) : 0;
        _position.Text = $"Ln {line + 1}, Col {col + 1}";
    }

    private void UpdateTitle() =>
        Title = $"{(_dirty ? "*" : "")}{(_path != null ? Path.GetFileName(_path) : _name)} - StatForge {Loc.T("Syntax Editor", "Sözdizimi Düzenleyicisi")}";

    // ---- running --------------------------------------------------------------------------------

    private void RunAll() => Execute(_editor.Text);

    /// <summary>Right-click menu of the syntax editor: clipboard commands and running syntax, as in SPSS.</summary>
    private ContextMenu EditorMenu()
    {
        var cm = new ContextMenu();
        MenuItem Cmd(string en, string tr, ICommand c, string gesture) =>
            new() { Header = Loc.T(en, tr), Command = c, CommandTarget = _editor, InputGestureText = gesture };
        MenuItem Act(string en, string tr, Action a, string gesture = "")
        {
            var mi = new MenuItem { Header = Loc.T(en, tr), InputGestureText = gesture };
            mi.Click += (_, _) => a();
            return mi;
        }
        _editor.ContextMenuOpening += (_, _) =>
        {
            cm.Items.Clear();
            cm.Items.Add(Cmd("Undo", "Geri Al", ApplicationCommands.Undo, "Ctrl+Z"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Cmd("Cut", "Kes", ApplicationCommands.Cut, "Ctrl+X"));
            cm.Items.Add(Cmd("Copy", "Kopyala", ApplicationCommands.Copy, "Ctrl+C"));
            cm.Items.Add(Cmd("Paste", "Yapıştır", ApplicationCommands.Paste, "Ctrl+V"));
            cm.Items.Add(Cmd("Select All", "Tümünü Seç", ApplicationCommands.SelectAll, "Ctrl+A"));
            cm.Items.Add(new Separator());
            cm.Items.Add(Act("Run Selection", "Seçimi Çalıştır", RunSelection, "Ctrl+R"));
            cm.Items.Add(Act("Run All", "Tümünü Çalıştır", RunAll));
        };
        cm.Items.Add(new MenuItem());   // placeholder; the items are rebuilt in the current language just before opening
        return cm;
    }

    /// <summary>Ctrl+R: runs the selected text, or the command containing the cursor when nothing is selected (SPSS behavior).</summary>
    private void RunSelection()
    {
        if (_editor.SelectionLength > 0) { Execute(_editor.SelectedText); return; }
        var (start, end) = CommandAt(_editor.CaretIndex);
        Execute(_editor.Text[start..end]);
        // SPSS moves the cursor to the next command so repeated Ctrl+R steps through the file.
        _editor.CaretIndex = System.Math.Min(end, _editor.Text.Length);
        int next = _editor.Text.IndexOf('\n', _editor.CaretIndex);
        if (next >= 0) _editor.CaretIndex = next + 1;
    }

    private void RunToEnd()
    {
        var (start, _) = CommandAt(_editor.CaretIndex);
        Execute(_editor.Text[start..]);
    }

    /// <summary>Span of the command around <paramref name="pos"/>: commands end with a period at the end of a line.</summary>
    private (int Start, int End) CommandAt(int pos)
    {
        string t = _editor.Text;
        var ends = new List<int>();
        var lines = t.Split('\n');
        int offset = 0;
        foreach (var line in lines)
        {
            offset += line.Length + 1;
            string trimmed = line.TrimEnd('\r', ' ', '\t');
            if (trimmed.EndsWith('.') && !trimmed.TrimStart().StartsWith('*')) ends.Add(System.Math.Min(offset, t.Length));
            else if (trimmed.TrimStart().StartsWith('*') && trimmed.EndsWith('.')) ends.Add(System.Math.Min(offset, t.Length));
        }
        int startIdx = 0;
        foreach (int e in ends)
        {
            if (pos < e) return (startIdx, e);
            startIdx = e;
        }
        return (startIdx, t.Length);
    }

    private void Execute(string syntax)
    {
        if (string.IsNullOrWhiteSpace(syntax)) return;
        _status.Text = Loc.T("Running...", "Çalışıyor...");
        try { SyntaxRunner.Run(syntax, this); }
        catch (SyntaxException ex) { MessageBox.Show(this, ex.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { _status.Text = Loc.ProcessorReady; }
    }

    // ---- editing tools (IBM: Syntax Editor keyboard shortcuts) ---------------------------------

    private (int First, int Last) SelectedLines()
    {
        int first = _editor.GetLineIndexFromCharacterIndex(_editor.SelectionStart);
        int endChar = _editor.SelectionStart + System.Math.Max(_editor.SelectionLength - 1, 0);
        int last = _editor.GetLineIndexFromCharacterIndex(System.Math.Min(endChar, System.Math.Max(_editor.Text.Length - 1, 0)));
        if (first < 0) first = 0;
        if (last < first) last = first;
        return (first, last);
    }

    private List<string> Lines() => _editor.Text.Replace("\r\n", "\n").Split('\n').ToList();

    private void SetLines(List<string> lines, int caretLine)
    {
        _editor.Text = string.Join(Environment.NewLine, lines);
        caretLine = System.Math.Clamp(caretLine, 0, System.Math.Max(lines.Count - 1, 0));
        _editor.CaretIndex = _editor.GetCharacterIndexFromLineIndex(caretLine) is var ci && ci >= 0 ? ci : _editor.Text.Length;
    }

    private void JoinLines()
    {
        var (first, last) = SelectedLines();
        var lines = Lines();
        if (last == first && first + 1 < lines.Count) last = first + 1;
        string joined = string.Join(" ", lines.Skip(first).Take(last - first + 1).Select((l, i) => i == 0 ? l.TrimEnd() : l.Trim()));
        lines.RemoveRange(first, last - first + 1);
        lines.Insert(first, joined);
        SetLines(lines, first);
    }

    private void DuplicateLine()
    {
        var (first, last) = SelectedLines();
        var lines = Lines();
        var block = lines.Skip(first).Take(last - first + 1).ToList();
        lines.InsertRange(last + 1, block);
        SetLines(lines, last + 1);
    }

    private void DeleteLine()
    {
        var (first, last) = SelectedLines();
        var lines = Lines();
        lines.RemoveRange(first, System.Math.Min(last - first + 1, lines.Count - first));
        if (lines.Count == 0) lines.Add("");
        SetLines(lines, first);
    }

    private void RemoveEmptyLines()
    {
        var (first, last) = _editor.SelectionLength > 0 ? SelectedLines() : (0, int.MaxValue);
        var lines = Lines();
        var result = lines.Where((l, i) => i < first || i > last || l.Trim().Length > 0).ToList();
        if (result.Count == 0) result.Add("");
        SetLines(result, first == 0 ? 0 : first);
    }

    private void Trim(bool leading, bool trailing)
    {
        var (first, last) = _editor.SelectionLength > 0 ? SelectedLines() : (0, int.MaxValue);
        var lines = Lines();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i < first || i > last) continue;
            if (leading) lines[i] = lines[i].TrimStart();
            if (trailing) lines[i] = lines[i].TrimEnd();
        }
        SetLines(lines, first == int.MaxValue ? 0 : System.Math.Min(first, lines.Count - 1));
    }

    private void MoveLine(int dir)
    {
        var (first, last) = SelectedLines();
        var lines = Lines();
        if (dir < 0 && first == 0 || dir > 0 && last >= lines.Count - 1) return;
        var block = lines.Skip(first).Take(last - first + 1).ToList();
        lines.RemoveRange(first, block.Count);
        int insertAt = first + dir;
        lines.InsertRange(insertAt, block);
        SetLines(lines, insertAt);
        if (block.Count > 1)
        {
            int s = _editor.GetCharacterIndexFromLineIndex(insertAt);
            int e = _editor.GetCharacterIndexFromLineIndex(insertAt + block.Count - 1) + block[^1].Length;
            _editor.Select(s, e - s);
        }
    }

    // ---- files ----------------------------------------------------------------------------------

    private void Load(string path)
    {
        _editor.Text = File.ReadAllText(path);
        _path = path;
        _dirty = false;
        UpdateTitle();
    }

    private bool Save(bool saveAs)
    {
        if (saveAs || _path == null)
        {
            var dlg = new SaveFileDialog { Filter = Loc.T("Syntax", "Sözdizimi") + " (*.sps)|*.sps", FileName = _name };
            if (dlg.ShowDialog(this) != true) return false;
            _path = dlg.FileName;
        }
        File.WriteAllText(_path, _editor.Text, new UTF8Encoding(true));
        _dirty = false;
        UpdateTitle();
        return true;
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_dirty || _editor.Text.Length == 0) return;
        var r = MessageBox.Show(this, Loc.T($"Save contents of syntax editor to {(_path != null ? Path.GetFileName(_path) : _name)}?",
            $"Sözdizimi Düzenleyicisinin içeriği {(_path != null ? Path.GetFileName(_path) : _name)} dosyasına kaydedilsin mi?"),
            "StatForge", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) e.Cancel = true;
        else if (r == MessageBoxResult.Yes && !Save(false)) e.Cancel = true;
    }
}

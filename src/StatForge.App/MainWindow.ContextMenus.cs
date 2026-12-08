using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using StatForge.App.Editing;
using StatForge.App.Shell;
using StatForge.App.Syntax;
using StatForge.Core.Data;

namespace StatForge.App;

/// <summary>
/// Right-click menus of the Data Editor as in SPSS, plus Cut / Copy / Paste of Data View cells:
/// cells (Cut, Copy, Paste, Clear, Insert Variable, Insert Cases, Descriptive Statistics),
/// variable column headers (… Sort Ascending/Descending, Variable Information, Descriptive Statistics),
/// case row headers (… Insert Cases) and Variable View rows.
/// </summary>
public partial class MainWindow
{
    private enum DataHit { Cell, ColumnHeader, RowHeader }
    private DataHit _dataHit = DataHit.Cell;
    private int _hitRow = -1, _hitCol = -1;
    /// <summary>True while the Data View selection is whole variable columns (header click, Ctrl+Space).</summary>
    private bool _columnSelection;
    private bool _selectingColumns;

    private void InitContextMenus()
    {
        DataGridView.PreviewMouseRightButtonDown += DataGrid_RightButtonDown;
        DataGridView.ContextMenuOpening += DataGrid_ContextMenuOpening;
        DataGridView.ContextMenu = new ContextMenu();   // a menu must be set for ContextMenuOpening to fire
        DataGridView.SelectedCellsChanged += (_, _) => { if (!_selectingColumns) _columnSelection = false; };
        VariableGridView.PreviewMouseRightButtonDown += VariableGrid_RightButtonDown;
        VariableGridView.ContextMenuOpening += VariableGrid_ContextMenuOpening;
        VariableGridView.ContextMenu = new ContextMenu();
        // Ctrl+C / Ctrl+X / Ctrl+V run the same code as the menu (an in-cell editor handles them itself first).
        DataGridView.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) => { CopyCells(); e.Handled = true; }));
        DataGridView.CommandBindings.Add(new CommandBinding(ApplicationCommands.Cut, (_, e) => { CutCells(); e.Handled = true; }));
        DataGridView.CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste, (_, e) => { PasteCells(); e.Handled = true; }));
    }

    private static T? Ancestor<T>(DependencyObject? d, DependencyObject stop) where T : DependencyObject
    {
        while (d != null && d != stop)
        {
            if (d is T t) return t;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    // ---- Data View ------------------------------------------------------------------------------

    private void DataGrid_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (Ancestor<TextBox>(src, DataGridView) != null) return;   // the in-cell editor has its own menu
        CommitEdits();
        if (Ancestor<DataGridColumnHeader>(src, DataGridView) is { Column: { } column })
        {
            _dataHit = DataHit.ColumnHeader;
            _hitCol = column.DisplayIndex;
            if (!(_columnSelection && SelectedColumns().Contains(_hitCol))) SelectVariableColumn(_hitCol);
        }
        else if (Ancestor<DataGridRowHeader>(src, DataGridView) is { DataContext: CaseRow hr })
        {
            _dataHit = DataHit.RowHeader;
            _hitRow = hr.Index;
            bool selected = DataGridView.SelectedCells.Count(c => c.Item == hr) >= DataGridView.Columns.Count;
            if (!selected) SelectCaseRow(hr.Index);
        }
        else if (Ancestor<DataGridCell>(src, DataGridView) is { DataContext: CaseRow cr } cell)
        {
            _dataHit = DataHit.Cell;
            _hitRow = cr.Index;
            _hitCol = cell.Column.DisplayIndex;
            if (!cell.IsSelected)
            {
                DataGridView.SelectedCells.Clear();
                var info = new DataGridCellInfo(cr, cell.Column);
                DataGridView.CurrentCell = info;
                DataGridView.SelectedCells.Add(info);
            }
            DataGridView.Focus();
        }
    }

    private void SelectCaseRow(int row)
    {
        DataGridView.SelectedCells.Clear();
        foreach (var c in DataGridView.Columns) DataGridView.SelectedCells.Add(new DataGridCellInfo(_rows[row], c));
    }

    /// <summary>Selected cells inside the data (row, column).</summary>
    private List<(int Row, int Col)> SelectedDataCells()
    {
        var ds = State.Dataset;
        return DataGridView.SelectedCells
            .Select(c => (Row: (c.Item as CaseRow)?.Index ?? -1, Col: c.Column?.DisplayIndex ?? -1))
            .Where(x => x.Row >= 0 && x.Col >= 0 && x.Row < ds.CaseCount && x.Col < ds.VariableCount).ToList();
    }

    private List<int> SelectedColumns()
    {
        var cols = DataGridView.SelectedCells.Select(c => c.Column?.DisplayIndex ?? -1)
            .Where(c => c >= 0 && c < State.Dataset.VariableCount).Distinct().Order().ToList();
        if (cols.Count == 0 && _hitCol >= 0 && _hitCol < State.Dataset.VariableCount) cols.Add(_hitCol);
        return cols;
    }

    /// <summary>The menus follow IBM SPSS Statistics item for item (cell, variable header and case header menus).</summary>
    private void DataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var ds = State.Dataset;
        var cm = new ContextMenu { PlacementTarget = DataGridView, Placement = PlacementMode.MousePoint };
        bool any = SelectedDataCells().Count > 0;
        bool canPaste = ClipboardHasText();
        var cols = SelectedColumns();
        bool hasVars = cols.Count > 0;
        bool hasCases = ds.CaseCount > 0;
        void Sep() => cm.Items.Add(new Separator());

        cm.Items.Add(Item("Cu_t", "_Kes", "Ctrl+X", CutCells, any));
        cm.Items.Add(Item("_Copy", "K_opyala", "Ctrl+C", CopyCells, any));
        cm.Items.Add(Item("Copy with Variable _Names", "Değişken _Adlarıyla Kopyala", null, () => CopyCells(CopyHeader.Names), any));
        cm.Items.Add(Item("Copy with Variable _Labels", "Değişken _Etiketleriyle Kopyala", null, () => CopyCells(CopyHeader.Labels), any));
        if (_dataHit == DataHit.ColumnHeader)
            cm.Items.Add(Item("Edit Variable Na_me", "Değişken Adını _Düzenle", null, () => EditVariableName(_hitCol), _hitCol >= 0));
        cm.Items.Add(Item("_Paste", "_Yapıştır", "Ctrl+V", () => PasteCells(), canPaste));
        if (_dataHit != DataHit.ColumnHeader)
            cm.Items.Add(Item("Paste with Variable Names", "Değişken Adlarıyla Yapıştır", null, () => PasteCells(withNames: true), canPaste));
        cm.Items.Add(Item("Cl_ear", "_Temizle", "Delete", ClearSelection, any || _columnSelection));
        Sep();
        if (_dataHit == DataHit.RowHeader)
        {
            cm.Items.Add(Item("Insert Cas_es", "_Vaka Ekle", null, () => InsertCaseAt(_hitRow)));
        }
        else
        {
            cm.Items.Add(Item("_Hide", "_Gizle", null, () => HideColumns(cols), hasVars));
            cm.Items.Add(Item("_Unhide", "Gizlemeyi _Kaldır", null, UnhideColumns, _hiddenVars.Count > 0));
            Sep();
            if (_dataHit == DataHit.ColumnHeader)
            {
                cm.Items.Add(Item("Insert Va_riable", "Değişken _Ekle", null, () => InsertVariableAt(cols.FirstOrDefault(_hitCol))));
                Sep();
                cm.Items.Add(Item("Sort _Ascending", "_Artan Sırala", null, () => Sort(cols, "A"), hasVars && hasCases));
                cm.Items.Add(Item("Sort _Descending", "A_zalan Sırala", null, () => Sort(cols, "D"), hasVars && hasCases));
                Sep();
            }
            cm.Items.Add(Item("_Variable Information...", "Değişken _Bilgisi...", null, () => VariableInformation(cols), hasVars));
            cm.Items.Add(Item("Descriptive _Statistics", "Tanımlayıcı _İstatistikler", null, () => DescriptiveStatistics(cols), hasVars && hasCases));
            Sep();
            if (_dataHit == DataHit.Cell) cm.Items.Add(Item("Grid _Font...", "Izgara _Yazı Tipi...", null, ShowGridFont));
            cm.Items.Add(Item("S_pelling...", "_Yazım Denetimi...", null, () => { }, false));
        }
        cm.IsOpen = true;
    }
    private MenuItem Item(string en, string tr, string? gesture, Action action, bool enabled = true)
    {
        var mi = new MenuItem { Header = Loc.T(en, tr), InputGestureText = gesture ?? "", IsEnabled = enabled };
        mi.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Error); }
        };
        return mi;
    }

    private void InsertVariableAt(int index)
    {
        CommitEdits();
        if (index < 0 || index > State.Dataset.VariableCount) index = State.Dataset.VariableCount;
        State.Editor.InsertVariable(index);
    }

    private void InsertCaseAt(int row)
    {
        CommitEdits();
        if (row < 0 || row > State.Dataset.CaseCount) row = State.Dataset.CaseCount;
        State.Editor.InsertCase(row);
    }

    private string VarNames(IEnumerable<int> cols) => string.Join(" ", cols.Select(c => State.Dataset.Variables[c].Name));

    // As in SPSS these run syntax, so the command is logged in the Viewer.
    private void Sort(List<int> cols, string order) =>
        SyntaxRunner.Run($"SORT CASES BY {string.Join(" ", cols.Select(c => $"{State.Dataset.Variables[c].Name}({order})"))}.", this);

    /// <summary>SPSS opens the Variables dialog; one variable shows its dictionary information, several the Variables list.</summary>
    private void VariableInformation(List<int> cols)
    {
        if (cols.Count == 1) StatForge.App.Dialogs.VariableInfo.Show(this, State.Dataset.Variables[cols[0]]);
        else StatForge.App.Dialogs.VariableInfo.ShowAll(this);
    }

    // ---- hide / unhide, variable name, grid font ---------------------------------------------------

    /// <summary>Hidden Data View columns, by variable name (they stay in the file and in analyses, as in SPSS).</summary>
    private readonly HashSet<string> _hiddenVars = new(StringComparer.OrdinalIgnoreCase);

    private void HideColumns(List<int> cols)
    {
        foreach (int c in cols) _hiddenVars.Add(State.Dataset.Variables[c].Name);
        ApplyHiddenColumns();
    }

    private void UnhideColumns()
    {
        _hiddenVars.Clear();
        ApplyHiddenColumns();
    }

    private void ApplyHiddenColumns()
    {
        var ds = State.Dataset;
        _hiddenVars.RemoveWhere(n => ds.Find(n) == null);
        for (int c = 0; c < DataGridView.Columns.Count; c++)
            DataGridView.Columns[c].Visibility = c < ds.VariableCount && _hiddenVars.Contains(ds.Variables[c].Name) ? Visibility.Collapsed : Visibility.Visible;
        UpdateVisibleCount();
    }

    private void UpdateVisibleCount()
    {
        var ds = State.Dataset;
        int visible = ds.Variables.Count(v => !_hiddenVars.Contains(v.Name));
        VisibleCount.Text = Loc.T($"Visible: {visible} of {ds.VariableCount} Variables", $"Görünür: {visible} / {ds.VariableCount} Değişken");
    }

    /// <summary>Opens Variable View on the variable's Name cell in edit mode.</summary>
    /// <summary>
    /// Renames the variable of a Data View column in place. On an empty "var" column the variables up to it are
    /// created first (as typing a value there would), and the new one gets the name typed.
    /// </summary>
    private void EditVariableName(int col)
    {
        if (col < 0) return;
        CommitEdits();
        var ds = State.Dataset;
        bool exists = col < ds.VariableCount;
        string current = exists ? ds.Variables[col].Name : ds.NextDefaultName();
        string? name = PromptVariableName(current);
        if (name == null || exists && name == current) return;
        if (!Variable.IsValidName(name, out var error)) throw new ArgumentException(error);
        if (ds.Find(name) is { } clash && (!exists || clash != ds.Variables[col]))
            throw new ArgumentException(Loc.T($"A variable named '{name}' already exists.", $"'{name}' adlı bir değişken zaten var."));
        while (ds.VariableCount <= col) State.Editor.InsertVariable(ds.VariableCount);
        State.Editor.Rename(ds.Variables[col], name);
    }

    /// <summary>A small dialog asking for a variable name; null when cancelled.</summary>
    private string? PromptVariableName(string current)
    {
        var w = new Window
        {
            Owner = this, Title = Loc.T("Edit Variable Name", "Değişken Adını Düzenle"), Width = 340, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        var box = new TextBox { Text = current, Margin = new Thickness(0, 4, 0, 12) };
        var ok = new Button { Content = Loc.T("OK", "Tamam"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = Loc.T("Cancel", "İptal"), IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) => w.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = Loc.T("Variable name:", "Değişken adı:") });
        panel.Children.Add(box);
        panel.Children.Add(buttons);
        w.Content = panel;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }

    /// <summary>View > Fonts / Grid Font: font family and size of the Data Editor grids.</summary>
    private void ShowGridFont()
    {
        var w = new Window
        {
            Owner = this, Title = Loc.T("Fonts", "Yazı Tipleri"), Width = 380, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
        };
        var families = Fonts.SystemFontFamilies.OrderBy(f => f.Source).ToList();
        var family = new ComboBox { ItemsSource = families, DisplayMemberPath = "Source", SelectedItem = families.FirstOrDefault(f => f.Source == DataGridView.FontFamily.Source), Margin = new Thickness(0, 4, 0, 8) };
        var size = new ComboBox { ItemsSource = new[] { 8, 9, 10, 11, 12, 13, 14, 16, 18, 20, 22, 24, 28 }, IsEditable = true, Text = _fontSize.ToString("0"), Margin = new Thickness(0, 4, 0, 12) };
        var ok = new Button { Content = Loc.T("OK", "Tamam"), IsDefault = true, MinWidth = 80, Margin = new Thickness(0, 0, 6, 0) };
        var cancel = new Button { Content = Loc.T("Cancel", "İptal"), IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) =>
        {
            if (family.SelectedItem is FontFamily ff) DataGridView.FontFamily = VariableGridView.FontFamily = ff;
            if (double.TryParse(size.Text, out double sz)) SetGridFont(sz);
            w.DialogResult = true;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } };
        w.Content = new StackPanel
        {
            Margin = new Thickness(16),
            Children = { new TextBlock { Text = Loc.T("Font:", "Yazı tipi:") }, family, new TextBlock { Text = Loc.T("Size:", "Boyut:") }, size, buttons },
        };
        w.ShowDialog();
    }

    /// <summary>SPSS: frequencies for nominal / ordinal and string variables, descriptives for scale variables.</summary>
    private void DescriptiveStatistics(List<int> cols)
    {
        var vars = cols.Select(c => State.Dataset.Variables[c]).ToList();
        var scale = vars.Where(v => !v.IsString && v.Measure is MeasureLevel.Scale or MeasureLevel.Unknown).Select(v => v.Name).ToList();
        var cat = vars.Where(v => v.IsString || v.Measure is MeasureLevel.Nominal or MeasureLevel.Ordinal).Select(v => v.Name).ToList();
        var parts = new List<string>();
        if (cat.Count > 0) parts.Add($"FREQUENCIES VARIABLES={string.Join(" ", cat)}\n  /ORDER=ANALYSIS.");
        if (scale.Count > 0) parts.Add($"DESCRIPTIVES VARIABLES={string.Join(" ", scale)}\n  /STATISTICS=MEAN STDDEV MIN MAX.");
        if (parts.Count > 0) SyntaxRunner.Run(string.Join("\n", parts), this);
    }

    // ---- clipboard ------------------------------------------------------------------------------

    private enum CopyHeader { None, Names, Labels }

    private static bool ClipboardHasText()
    {
        for (int i = 0; i < 5; i++)
        {
            try { return Clipboard.ContainsText(); }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(30); }
        }
        return true;   // could not tell; PasteCells checks again
    }

    /// <summary>The clipboard may be held briefly by another program; retry instead of failing.</summary>
    private void SetClipboardText(string text)
    {
        for (int i = 0; ; i++)
        {
            try { Clipboard.SetDataObject(text, true); return; }
            catch (System.Runtime.InteropServices.COMException) when (i < 10) { Thread.Sleep(50); }
        }
    }

    private static string GetClipboardText()
    {
        for (int i = 0; ; i++)
        {
            try { return Clipboard.ContainsText() ? Clipboard.GetText() : ""; }
            catch (System.Runtime.InteropServices.COMException) when (i < 10) { Thread.Sleep(50); }
        }
    }

    private void CopyCells() => CopyCells(CopyHeader.None);

    /// <summary>
    /// Copies the selected block as tab-separated text, as the cells are displayed (value labels when shown);
    /// optionally with a first row of variable names or labels (SPSS: Copy with Variable Names / Labels).
    /// </summary>
    private void CopyCells(CopyHeader header)
    {
        CommitEdits();
        var ds = State.Dataset;
        var cells = SelectedDataCells();
        if (cells.Count == 0) return;
        var set = cells.ToHashSet();
        int r0 = cells.Min(c => c.Row), r1 = cells.Max(c => c.Row), c0 = cells.Min(c => c.Col), c1 = cells.Max(c => c.Col);
        var sb = new StringBuilder();
        if (header != CopyHeader.None)
        {
            sb.AppendJoin('\t', Enumerable.Range(c0, c1 - c0 + 1).Select(c =>
            {
                var v = ds.Variables[c];
                return header == CopyHeader.Labels && v.Label.Length > 0 ? v.Label : v.Name;
            }));
            sb.Append("\r\n");
        }
        for (int r = r0; r <= r1; r++)
        {
            for (int c = c0; c <= c1; c++)
            {
                if (c > c0) sb.Append('\t');
                if (set.Contains((r, c))) sb.Append(ds.FormatValue(r, c, State.ShowValueLabels).Trim());
            }
            sb.Append("\r\n");
        }
        SetClipboardText(sb.ToString());
    }

    private void CutCells()
    {
        CopyCells();
        ClearSelection();
    }

    /// <summary>
    /// Pastes tab-separated text at the top-left selected cell (one undo step). A single copied value fills
    /// every selected cell. Pasting past the end creates cases and numeric variables, as typing does.
    /// With <paramref name="withNames"/> the first row names the target variables (SPSS: Paste with Variable Names).
    /// </summary>
    private void PasteCells(bool withNames = false)
    {
        CommitEdits();
        var ds = State.Dataset;
        var text = GetClipboardText().Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        if (text.Length == 0) return;
        var block = text.Split('\n').Select(l => l.Split('\t')).ToList();
        string[]? names = null;
        if (withNames) { names = block[0]; block.RemoveAt(0); }

        var targets = DataGridView.SelectedCells
            .Select(c => (Row: (c.Item as CaseRow)?.Index ?? -1, Col: c.Column?.DisplayIndex ?? -1))
            .Where(x => x.Row >= 0 && x.Col >= 0).ToList();
        if (targets.Count == 0 && CurrentDataCell() is { Row: >= 0, Col: >= 0 } cur) targets.Add(cur);
        if (targets.Count == 0) return;
        int row = targets.Min(t => t.Row), col = targets.Min(t => t.Col);

        var placed = new List<(int Row, int Col, string Text)>();
        if (!withNames && block.Count == 1 && block[0].Length == 1 && targets.Count > 1)
            placed.AddRange(targets.Select(t => (t.Row, t.Col, block[0][0])));
        else
            for (int i = 0; i < block.Count; i++)
                for (int j = 0; j < block[i].Length; j++)
                    placed.Add((row + i, col + j, block[i][j]));

        var edits = new List<(int Row, int Col, object? Value)>();
        int skipped = 0;
        foreach (var (r, c, s) in placed)
        {
            if (c < ds.VariableCount)
            {
                var value = CaseRow.ParseInput(ds.Variables[c], s);
                if (value is double or string) edits.Add((r, c, value)); else skipped++;
            }
            else
            {
                double d = CaseRow.ParseNumeric(s);
                if (!double.IsNaN(d)) edits.Add((r, c, d));
                else if (s.Trim().Length > 0) skipped++;
            }
        }
        if (names != null && names.Length > 0)
        {
            // Make sure the named columns exist even when no data row reaches them.
            int lastCol = col + names.Length - 1;
            if (lastCol >= ds.VariableCount && !edits.Any(e => e.Col == lastCol)) State.Editor.SetCells("Paste", [(0, lastCol, double.NaN)]);
        }
        State.Editor.SetCells("Paste", edits);
        int badNames = 0;
        if (names != null)
            for (int j = 0; j < names.Length && col + j < ds.VariableCount; j++)
            {
                string n = names[j].Trim();
                if (n.Length == 0) continue;
                try { State.Editor.Rename(ds.Variables[col + j], n); }
                catch (ArgumentException) { badNames++; }
            }
        var problems = new List<string>();
        if (skipped > 0) problems.Add(Loc.T($"{skipped} value(s) do not match the variable type and were not pasted.", $"{skipped} değer değişken türüne uymadığı için yapıştırılmadı."));
        if (badNames > 0) problems.Add(Loc.T($"{badNames} name(s) are not valid variable names and were not used.", $"{badNames} ad geçerli bir değişken adı olmadığı için kullanılmadı."));
        if (problems.Count > 0) MessageBox.Show(this, string.Join("\n", problems), "StatForge", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    // ---- Variable View --------------------------------------------------------------------------

    private void VariableGrid_RightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var src = e.OriginalSource as DependencyObject;
        if (Ancestor<TextBox>(src, VariableGridView) != null) return;
        CommitEdits();
        var item = Ancestor<DataGridCell>(src, VariableGridView)?.DataContext ?? Ancestor<DataGridRowHeader>(src, VariableGridView)?.DataContext;
        if (item is not VariableRow row) return;
        if (VariableGridView.SelectedCells.Any(c => c.Item == row)) return;
        VariableGridView.SelectedCells.Clear();
        foreach (var c in VariableGridView.Columns) VariableGridView.SelectedCells.Add(new DataGridCellInfo(row, c));
        VariableGridView.CurrentCell = new DataGridCellInfo(row, VariableGridView.Columns[0]);
    }

    private List<int> SelectedVariableRows() => VariableGridView.SelectedCells
        .Select(c => (c.Item as VariableRow)?.Index ?? -1).Where(i => i >= 0 && i < State.Dataset.VariableCount).Distinct().Order().ToList();

    private void VariableGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        e.Handled = true;
        var rows = SelectedVariableRows();
        int at = VariableGridView.CurrentCell.Item is VariableRow vr ? vr.Index : State.Dataset.VariableCount;
        var cm = new ContextMenu { PlacementTarget = VariableGridView, Placement = PlacementMode.MousePoint };
        cm.Items.Add(Item("_Insert Variable", "Değişken _Ekle", null, () => InsertVariableAt(at)));
        cm.Items.Add(Item("Cl_ear", "_Temizle", null, () => { CommitEdits(); State.Editor.DeleteVariables(rows); _varRows.Sync(); }, rows.Count > 0));
        cm.Items.Add(new Separator());
        cm.Items.Add(Item("_Variable Information", "Değişken _Bilgisi", null, () => VariableInformation(rows), rows.Count > 0));
        cm.Items.Add(Item("Descriptive _Statistics", "Tanımlayıcı _İstatistikler", null, () => DescriptiveStatistics(rows), rows.Count > 0 && State.Dataset.CaseCount > 0));
        cm.IsOpen = true;
    }
}

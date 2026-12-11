using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using StatForge.App.Editing;
using StatForge.App.Dialogs;
using StatForge.App.Output;
using StatForge.App.Shell;
using StatForge.App.Syntax;
using StatForge.Core.Data;
using StatForge.IO;
using StatForge.IO.Sav;

namespace StatForge.App;

/// <summary>The Data Editor window (Data View + Variable View), laid out like SPSS.</summary>
public partial class MainWindow : Window
{
    private static AppState State => AppState.Current;

    private CaseRowList _rows = null!;
    private VariableRowList _varRows = null!;
    private bool _structureRefreshQueued;
    private double _fontSize = 12;

    public MainWindow()
    {
        InitializeComponent();
        Loc.LanguageChanged += (_, _) => ApplyLanguage();
        Theme.Changed += (_, _) => { BuildDataColumns(); BuildVariableColumns(); };   // column styles copy the theme colours
        State.DatasetReplaced += (_, _) => AttachDataset();
        DataGridView.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        VariableGridView.LoadingRow += (_, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        DataGridView.CurrentCellChanged += (_, _) => UpdateCellInfo();
        DataGridView.PreviewKeyDown += DataGrid_PreviewKeyDown;
        VariableGridView.PreviewKeyDown += VariableGrid_PreviewKeyDown;
        Closing += MainWindow_Closing;

        BuildToolBar();
        AttachDataset();
        ApplyLanguage();
        RegisterShortcuts();
        SyntaxRunner.Ran += (_, _) => UpdateDataStatus();
        ContentRendered += (_, _) => Updater.StartupCheck(this);
        InitContextMenus();
    }

    /// <summary>Status bar indicators, as in SPSS: Filter On, Weight On, Split by ...</summary>
    private void UpdateDataStatus()
    {
        var s = SyntaxRunner.Session;
        FilterStatus.Text = s.FilterVariable != null ? Loc.T("Filter On", "Filtre Açık") : "";
        WeightStatus.Text = s.WeightVariable != null ? Loc.T("Weight On", "Ağırlık Açık") : "";
        SplitStatus.Text = s.SplitVariables.Count > 0 ? Loc.T("Split by ", "Bölme: ") + string.Join(", ", s.SplitVariables.Select(v => v.Name)) : "";
    }

    // ---- dataset wiring -------------------------------------------------------------------------

    private void AttachDataset()
    {
        var ds = State.Dataset;
        ds.Changed += Dataset_Changed;
        State.Editor.Undo.StateChanged += (_, _) => CommandManager.InvalidateRequerySuggested();
        _rows = new CaseRowList(State.Editor);
        _varRows = new VariableRowList(State.Editor);
        DataGridView.ItemsSource = _rows;
        VariableGridView.ItemsSource = _varRows;
        BuildDataColumns();
        BuildVariableColumns();
        UpdateTitle();
        UpdateCellInfo();
    }

    private void Dataset_Changed(object? sender, DatasetChange e)
    {
        if (sender != State.Dataset) return;
        switch (e.Kind)
        {
            case DatasetChangeKind.CellChanged:
                _rows.RefreshRow(e.Row);
                if (e.Row >= _rows.Count - CaseRowList.EmptyRowsBelow / 2) QueueStructureRefresh();
                break;
            default:
                QueueStructureRefresh();
                break;
        }
        UpdateTitle();
    }

    /// <summary>
    /// Structural changes (cases/variables added) are applied after the current edit transaction ends,
    /// coalesced into one refresh. Refreshing inside a DataGrid commit is not allowed.
    /// </summary>
    private void QueueStructureRefresh()
    {
        if (_structureRefreshQueued) return;
        _structureRefreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _structureRefreshQueued = false;
            var cell = DataGridView.CurrentCell;
            int row = cell.Item is CaseRow r ? r.Index : -1;
            int col = cell.Column?.DisplayIndex ?? -1;

            int dataCols = DataGridView.Columns.Count;
            if (NeedColumnRebuild()) BuildDataColumns();
            if (_rows.Count != Math.Max(State.Dataset.CaseCount + CaseRowList.EmptyRowsBelow, CaseRowList.MinRows))
            {
                if (State.Dataset.CaseCount + CaseRowList.EmptyRowsBelow > _rows.Count) _rows.EnsureCapacity();
                else _rows.Reset();
            }
            _rows.RefreshAll();
            _varRows.Sync();
            if (row >= 0 && col >= 0 && row < _rows.Count && col < DataGridView.Columns.Count && dataCols > 0)
                DataGridView.CurrentCell = new DataGridCellInfo(_rows[row], DataGridView.Columns[col]);
            UpdateCellInfo();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Columns follow names, widths and alignment; rebuilding them is cheap, so structural changes always rebuild.</summary>
    private static bool NeedColumnRebuild() => true;

    // ---- Data View ------------------------------------------------------------------------------

    private void BuildDataColumns()
    {
        var ds = State.Dataset;
        DataGridView.Columns.Clear();
        int total = Math.Max(ds.VariableCount + 10, 30);
        for (int c = 0; c < total; c++)
        {
            var v = c < ds.VariableCount ? ds.Variables[c] : null;
            var align = v?.Align ?? Alignment.Right;
            var textAlign = align switch { Alignment.Left => TextAlignment.Left, Alignment.Center => TextAlignment.Center, _ => TextAlignment.Right };
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, textAlign));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(3, 0, 3, 0)));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            var col = new DataGridTextColumn
            {
                Header = v?.Name ?? "var",
                Binding = new Binding($"[{c}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
                Width = Math.Max(56, (v?.Columns ?? 8) * 8 + 16),
                ElementStyle = style,
                EditingElementStyle = CellEditorStyle(textAlign),
            };
            if (v == null)
            {
                var hs = new Style(typeof(DataGridColumnHeader), TryFindResource(typeof(DataGridColumnHeader)) as Style);
                hs.Setters.Add(new Setter(ForegroundProperty, Theme.MutedText.Clone()));
                col.HeaderStyle = hs;
            }
            else if (!string.IsNullOrEmpty(v.Label))
            {
                var hs = new Style(typeof(DataGridColumnHeader), TryFindResource(typeof(DataGridColumnHeader)) as Style);
                hs.Setters.Add(new Setter(ToolTipProperty, v.Label));
                col.HeaderStyle = hs;
            }
            DataGridView.Columns.Add(col);
        }
        ApplyHiddenColumns();
    }

    /// <summary>In-cell editor in the theme colours (the DataGrid's default editor is a plain white TextBox).</summary>
    private static Style CellEditorStyle(TextAlignment align)
    {
        var s = new Style(typeof(TextBox));
        s.Setters.Add(new Setter(TextBox.BackgroundProperty, Theme.Surface.Clone()));
        s.Setters.Add(new Setter(TextBox.ForegroundProperty, Theme.Text.Clone()));
        s.Setters.Add(new Setter(TextBox.CaretBrushProperty, Theme.Text.Clone()));
        s.Setters.Add(new Setter(TextBox.BorderBrushProperty, Theme.Selection.Clone()));
        s.Setters.Add(new Setter(TextBox.BorderThicknessProperty, new Thickness(1)));
        s.Setters.Add(new Setter(TextBox.PaddingProperty, new Thickness(2, 0, 2, 0)));
        s.Setters.Add(new Setter(TextBox.TextAlignmentProperty, align));
        s.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        return s;
    }

    public (int Row, int Col) CurrentCell => CurrentDataCell();

    private (int Row, int Col) CurrentDataCell()
    {
        var cell = DataGridView.CurrentCell;
        return (cell.Item is CaseRow r ? r.Index : -1, cell.Column?.DisplayIndex ?? -1);
    }

    private void UpdateCellInfo()
    {
        var ds = State.Dataset;
        var (row, col) = CurrentDataCell();
        if (row < 0 || col < 0 || Tabs.SelectedItem != DataTab)
        {
            CellAddress.Text = "";
            CellValue.Text = "";
            return;
        }
        string varName = col < ds.VariableCount ? ds.Variables[col].Name : "";
        CellAddress.Text = $"{row + 1} : {varName}";
        CellValue.Text = row < ds.CaseCount && col < ds.VariableCount ? ds.FormatValue(row, col, State.ShowValueLabels) : "";
        UpdateVisibleCount();
    }

    private void DataGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataGridView.IsKeyboardFocusWithin && e.OriginalSource is TextBox) return; // in edit mode

        // IBM: Ctrl+Arrows jump to first/last variable/case; Ctrl+Home/End to first/last cell.
        var ds = State.Dataset;
        var (row, col) = CurrentDataCell();
        if (row < 0) return;
        int lastRow = Math.Max(0, ds.CaseCount - 1), lastCol = Math.Max(0, ds.VariableCount - 1);
        (int r, int c)? target = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.Left) => (row, 0),
            (ModifierKeys.Control, Key.Right) => (row, lastCol),
            (ModifierKeys.Control, Key.Up) => (0, col),
            (ModifierKeys.Control, Key.Down) => (lastRow, col),
            (ModifierKeys.Control, Key.Home) => (0, 0),
            (ModifierKeys.Control, Key.End) => (lastRow, lastCol),
            _ => null,
        };
        if (target is { } t)
        {
            GoToCell(t.r, t.c);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Shift)
        {
            DataGridView.SelectedCells.Clear();
            foreach (var c in DataGridView.Columns) DataGridView.SelectedCells.Add(new DataGridCellInfo(_rows[row], c));
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SelectVariableColumn(col);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            ClearSelection();
            e.Handled = true;
        }
    }

    private void SelectVariableColumn(int col)
    {
        if (col < 0) return;
        _selectingColumns = true;
        try
        {
            DataGridView.SelectedCells.Clear();
            int n = Math.Max(State.Dataset.CaseCount, 1);
            for (int r = 0; r < n; r++) DataGridView.SelectedCells.Add(new DataGridCellInfo(_rows[r], DataGridView.Columns[col]));
            _columnSelection = true;
        }
        finally { _selectingColumns = false; }
    }

    public void GoToCell(int row, int col)
    {
        if (row < 0 || col < 0 || row >= _rows.Count || col >= DataGridView.Columns.Count) return;
        Tabs.SelectedItem = DataTab;
        var item = _rows[row]!;
        var column = DataGridView.Columns[col];
        DataGridView.ScrollIntoView(item, column);
        DataGridView.SelectedCells.Clear();
        DataGridView.CurrentCell = new DataGridCellInfo(item, column);
        DataGridView.SelectedCells.Add(DataGridView.CurrentCell);
        DataGridView.Focus();
    }

    private void ClearSelection()
    {
        var ds = State.Dataset;
        // A selected variable column (header click / Ctrl+Space) is removed, as in SPSS.
        if (_columnSelection && SelectedColumns() is { Count: > 0 } wholeCols)
        {
            CommitEdits();
            State.Editor.DeleteVariables(wholeCols);
            _columnSelection = false;
            return;
        }
        var cells = DataGridView.SelectedCells.Select(c => (Row: (c.Item as CaseRow)?.Index ?? -1, Col: c.Column.DisplayIndex))
            .Where(x => x.Row >= 0 && x.Row < ds.CaseCount && x.Col < ds.VariableCount).ToList();
        if (cells.Count == 0) return;
        bool wholeRows = cells.GroupBy(c => c.Row).All(g => g.Count() >= ds.VariableCount) && DataGridView.SelectedCells.Count >= DataGridView.Columns.Count;
        if (wholeRows)
        {
            State.Editor.DeleteCases(cells.Select(c => c.Row).Distinct().ToList());
            return;
        }
        foreach (var (r, c) in cells)
            State.Editor.SetCell(r, c, ds.Variables[c].IsString ? "" : double.NaN);
    }

    // ---- Variable View --------------------------------------------------------------------------

    private void BuildVariableColumns()
    {
        var g = VariableGridView;
        g.Columns.Clear();
        DataGridTextColumn Text(string header, string path, double width, bool right = false)
        {
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(3, 0, 3, 0)));
            style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
            if (right) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            return new DataGridTextColumn
            {
                Header = header,
                Binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.LostFocus },
                Width = width,
                ElementStyle = style,
                EditingElementStyle = CellEditorStyle(right ? TextAlignment.Right : TextAlignment.Left),
            };
        }

        g.Columns.Add(Text(Loc.T("Name", "Ad"), nameof(VariableRow.Name), 110));
        g.Columns.Add(DialogColumn(Loc.T("Type", "Tip"), nameof(VariableRow.TypeText), 100, OpenTypeDialog));
        g.Columns.Add(Text(Loc.T("Width", "Genişlik"), nameof(VariableRow.Width), 60, true));
        g.Columns.Add(Text(Loc.T("Decimals", "Ondalık"), nameof(VariableRow.Decimals), 60, true));
        g.Columns.Add(Text(Loc.T("Label", "Etiket"), nameof(VariableRow.Label), 200));
        g.Columns.Add(DialogColumn(Loc.T("Values", "Değerler"), nameof(VariableRow.ValuesText), 130, OpenValueLabelsDialog));
        g.Columns.Add(DialogColumn(Loc.T("Missing", "Eksik"), nameof(VariableRow.MissingText), 110, OpenMissingDialog));
        g.Columns.Add(Text(Loc.T("Columns", "Sütunlar"), nameof(VariableRow.Columns), 60, true));
        g.Columns.Add(ComboColumn(Loc.T("Align", "Hizala"), nameof(VariableRow.Align), 70, Names.Aligns));
        g.Columns.Add(ComboColumn(Loc.T("Measure", "Ölçü"), nameof(VariableRow.Measure), 90, Names.Measures));
        g.Columns.Add(ComboColumn(Loc.T("Role", "Rol"), nameof(VariableRow.Role), 80, Names.Roles));
    }

    private static DataGridComboBoxColumn ComboColumn(string header, string path, double width, IReadOnlyList<string> items) => new()
    {
        Header = header,
        SelectedItemBinding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        ItemsSource = items,
        Width = width,
    };

    /// <summary>A text cell with a "..." button that opens a dialog, like the Type/Values/Missing cells in SPSS.</summary>
    private DataGridTemplateColumn DialogColumn(string header, string path, double width, Action<VariableRow> open)
    {
        var grid = new FrameworkElementFactory(typeof(DockPanel));
        var button = new FrameworkElementFactory(typeof(Button));
        button.SetValue(DockPanel.DockProperty, Dock.Right);
        button.SetValue(ContentControl.ContentProperty, "...");
        button.SetValue(PaddingProperty, new Thickness(3, -2, 3, 0));
        button.SetValue(MarginProperty, new Thickness(1));
        button.SetValue(FocusableProperty, false);
        button.SetBinding(VisibilityProperty, new Binding(nameof(VariableRow.Exists)) { Converter = new BooleanToVisibilityConverter() });
        button.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((s, _) =>
        {
            if ((s as FrameworkElement)?.DataContext is VariableRow row) open(row);
        }));
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding(path));
        text.SetValue(TextBlock.PaddingProperty, new Thickness(3, 0, 3, 0));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        grid.AppendChild(button);
        grid.AppendChild(text);
        return new DataGridTemplateColumn
        {
            Header = header,
            Width = width,
            CellTemplate = new DataTemplate { VisualTree = grid },
        };
    }

    private void VariableGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        // IBM: Spacebar opens the Variable Type / Value Labels / Missing Values dialog in those columns.
        if (e.Key == Key.Space && Keyboard.Modifiers == ModifierKeys.None &&
            VariableGridView.CurrentCell.Item is VariableRow row)
        {
            switch (VariableGridView.CurrentCell.Column?.DisplayIndex)
            {
                case 1: OpenTypeDialog(row); e.Handled = true; break;
                case 5: OpenValueLabelsDialog(row); e.Handled = true; break;
                case 6: OpenMissingDialog(row); e.Handled = true; break;
            }
        }
    }

    private void OpenTypeDialog(VariableRow row)
    {
        var v = row.EnsureVariable();
        VariableDialogs.EditType(this, State.Editor, v);
        _varRows.Sync();
    }

    private void OpenValueLabelsDialog(VariableRow row)
    {
        var v = row.EnsureVariable();
        VariableDialogs.EditValueLabels(this, State.Editor, v);
        _varRows.Sync();
    }

    private void OpenMissingDialog(VariableRow row)
    {
        var v = row.EnsureVariable();
        VariableDialogs.EditMissing(this, State.Editor, v);
        _varRows.Sync();
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs) return;
        UpdateCellInfo();
    }

    // ---- menus, toolbar, shortcuts --------------------------------------------------------------

    private void ApplyLanguage()
    {
        DataTab.Header = Loc.DataView;
        VariableTab.Header = Loc.VariableView;
        ProcessorStatus.Text = Loc.ProcessorReady;
        FilterStatus.Text = "";
        WeightStatus.Text = "";
        SplitStatus.Text = "";
        BuildMenu();
        BuildToolBar();
        BuildVariableColumns();
        UpdateTitle();
    }

    private void BuildMenu()
    {
        MainMenu.Items.Clear();
        foreach (var node in MenuModel.DataEditor()) MainMenu.Items.Add(CreateMenuItem(node));
    }

    private object CreateMenuItem(MenuNode node)
    {
        if (node.IsSeparator) return new Separator();
        var item = new MenuItem { Header = node.Text };
        if (node.Children != null)
        {
            foreach (var child in node.Children) item.Items.Add(CreateMenuItem(child));
            if (node.Children.Count == 0) item.IsEnabled = false;
            return item;
        }
        if (node.Command == null)
        {
            item.IsEnabled = false;
            item.ToolTip = Loc.T("Not available yet", "Henüz kullanılamıyor");
            ToolTipService.SetShowOnDisabled(item, true);
            return item;
        }
        item.InputGestureText = ShortcutMap.GestureFor(node.Command, ShortcutScope.DataEditor) ?? "";
        if (node.Checkable)
        {
            item.IsCheckable = true;
            item.IsChecked = node.Command switch
            {
                Cmd.ViewValueLabels => State.ShowValueLabels,
                Cmd.ViewStatusBar => StatusBarHost.Visibility == Visibility.Visible,
                Cmd.ViewGridLines => DataGridView.GridLinesVisibility != DataGridGridLinesVisibility.None,
                _ => false,
            };
        }
        string cmd = node.Command;
        item.Click += (_, _) => Execute(cmd);
        return item;
    }

    private void BuildToolBar()
    {
        MainToolBar.Items.Clear();
        // Same order as the SPSS Data Editor toolbar. Glyphs are Segoe MDL2 Assets icons.
        AddTool("", Loc.T("Open data document", "Veri belgesi aç"), Cmd.FileOpenData);
        AddTool("", Loc.T("Save this document", "Bu belgeyi kaydet"), Cmd.FileSave);
        AddTool("", Loc.T("Print", "Yazdır"), Cmd.FilePrint);
        AddTool("", Loc.T("Recall recently used dialogs", "Son kullanılan iletişim kutularını çağır"), DialogRecallCommand);
        MainToolBar.Items.Add(new Separator());
        AddTool("", Loc.T("Undo a user action", "Kullanıcı eylemini geri al"), Cmd.EditUndo);
        AddTool("", Loc.T("Redo a user action", "Kullanıcı eylemini yinele"), Cmd.EditRedo);
        MainToolBar.Items.Add(new Separator());
        AddTool("", Loc.T("Go to case", "Vakaya git"), Cmd.EditGoToCase);
        AddTool("", Loc.T("Go to variable", "Değişkene git"), Cmd.EditGoToVariable);
        AddTool("", Loc.T("Variables", "Değişkenler"), Cmd.UtilitiesVariables);
        AddTool("", Loc.T("Run descriptive statistics", "Tanımlayıcı istatistikleri çalıştır"), Cmd.AnalyzeDescriptives);
        MainToolBar.Items.Add(new Separator());
        AddTool("", Loc.T("Find", "Bul"), Cmd.EditFind);
        AddTool("", Loc.T("Insert cases", "Vaka ekle"), Cmd.EditInsertCases);
        AddTool("", Loc.T("Insert variable", "Değişken ekle"), Cmd.EditInsertVariable);
        AddTool("", Loc.T("Split file", "Dosyayı böl"), Cmd.DataSplitFile);
        AddTool("", Loc.T("Weight cases", "Vakaları ağırlıklandır"), Cmd.DataWeightCases);
        AddTool("", Loc.T("Select cases", "Vakaları seç"), Cmd.DataSelectCases);
        MainToolBar.Items.Add(new Separator());
        var vl = AddTool("", Loc.T("Value labels", "Değer etiketleri"), Cmd.ViewValueLabels);
        vl.IsChecked = State.ShowValueLabels;
    }

    private const string DialogRecallCommand = "dialog.recall";

    private ToggleButton AddTool(string glyph, string tip, string cmd)
    {
        var b = new ToggleButton
        {
            Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 },
            ToolTip = tip,
            Padding = new Thickness(4, 2, 4, 2),
            Focusable = false,
        };
        b.Click += (_, _) =>
        {
            if (cmd != Cmd.ViewValueLabels) b.IsChecked = false;
            Execute(cmd);
        };
        MainToolBar.Items.Add(b);
        return b;
    }

    private void RegisterShortcuts()
    {
        foreach (var s in ShortcutMap.For(ShortcutScope.DataEditor))
        {
            // Clipboard keys are handled by the grids themselves.
            if (s.CommandId is Cmd.EditCopy or Cmd.EditCut or Cmd.EditPaste) continue;
            string id = s.CommandId;
            var command = new RoutedCommand();
            CommandBindings.Add(new CommandBinding(command, (_, _) => Execute(id)));
            InputBindings.Add(new KeyBinding(command, s.Key, s.Modifiers));
        }
    }

    // ---- command dispatch -----------------------------------------------------------------------

    public void Execute(string cmd)
    {
        try
        {
            ExecuteCore(cmd);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ExecuteCore(string cmd)
    {
        switch (cmd)
        {
            case Cmd.FileNewData: if (ConfirmDiscard()) State.ReplaceDataset(new Dataset()); break;
            case Cmd.FileNewSyntax: SyntaxWindow.OpenNew(); break;
            case Cmd.FileNewOutput: OutputWindow.Show(); break;
            case Cmd.FileOpenData: OpenData(); break;
            case Cmd.FileOpenSyntax: SyntaxWindow.OpenFile(this); break;
            case Cmd.FileImportCsv: ImportCsv(); break;
            case Cmd.FileImportExcel: ImportExcel(); break;
            case Cmd.FileImportSas: ImportOther("SAS " + Loc.T("transport", "aktarım") + " (*.xpt)|*.xpt"); break;
            case Cmd.FileImportStata: ImportOther("Stata (*.dta)|*.dta"); break;
            case Cmd.FileImportDbase: ImportOther("dBASE (*.dbf)|*.dbf"); break;
            case Cmd.FileImportPortable: ImportOther("SPSS " + Loc.T("portable", "taşınabilir") + " (*.por)|*.por"); break;
            case Cmd.FileClose: if (ConfirmDiscard()) State.ReplaceDataset(new Dataset()); break;
            case Cmd.FileSave: Save(false); break;
            case Cmd.FileSaveAs: Save(true); break;
            case Cmd.FileExit: Close(); break;
            case Cmd.FileStopProcessor: break;
            case Cmd.FilePrint: MessageBox.Show(this, Loc.T("Printing is not available yet.", "Yazdırma henüz kullanılamıyor."), "StatForge"); break;
            case Cmd.FileDisplayDataInfo: SyntaxRunner.Run("DISPLAY DICTIONARY.", this); break;

            case Cmd.EditUndo: CommitEdits(); State.Editor.Undo.Undo(); break;
            case Cmd.EditRedo: CommitEdits(); State.Editor.Undo.Redo(); break;
            case Cmd.EditClear: ClearSelection(); break;
            case Cmd.EditCut: if (Tabs.SelectedItem == DataTab) CutCells(); break;
            case Cmd.EditCopy: if (Tabs.SelectedItem == DataTab) CopyCells(); break;
            case Cmd.EditPaste: if (Tabs.SelectedItem == DataTab) PasteCells(); break;
            case Cmd.ViewFonts: ShowGridFont(); break;
            case Cmd.EditInsertVariable: InsertVariable(); break;
            case Cmd.EditInsertCases: InsertCase(); break;
            case Cmd.EditFind: FindDialog.Show(this); break;
            case Cmd.EditGoToCase: GoToDialog.GoToCase(this); break;
            case Cmd.EditGoToVariable: GoToDialog.GoToVariable(this); break;

            case Cmd.ViewValueLabels:
                State.ShowValueLabels = !State.ShowValueLabels;
                _rows.RefreshAll();
                UpdateCellInfo();
                BuildMenu();
                BuildToolBar();
                break;
            case Cmd.ViewStatusBar:
                StatusBarHost.Visibility = StatusBarHost.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                break;
            case Cmd.ViewGridLines:
                DataGridView.GridLinesVisibility = DataGridView.GridLinesVisibility == DataGridGridLinesVisibility.None
                    ? DataGridGridLinesVisibility.All : DataGridGridLinesVisibility.None;
                break;
            case Cmd.ViewToggleDataVariable:
                CommitEdits();
                Tabs.SelectedItem = Tabs.SelectedItem == DataTab ? VariableTab : DataTab;
                break;
            case Cmd.ViewFontLarger: SetGridFont(_fontSize + 1); break;
            case Cmd.ViewFontSmaller: SetGridFont(_fontSize - 1); break;
            case Cmd.ViewLanguage + ".tr": Loc.Set(UiLanguage.Turkish); break;
            case Cmd.ViewLanguage + ".en": Loc.Set(UiLanguage.English); break;
            case Cmd.ViewTheme + ".dark": Theme.Set(UiTheme.Dark); break;
            case Cmd.ViewTheme + ".light": Theme.Set(UiTheme.Light); break;

            case Cmd.TransformRunPending: SyntaxRunner.RunPendingTransforms(this); break;

            case Cmd.WindowGoToData: Activate(); break;
            case Cmd.WindowGoToOutput: OutputWindow.Show(); break;
            case Cmd.WindowGoToSyntax: SyntaxWindow.ShowOrCreate(); break;
            case Cmd.WindowMinimizeAll:
                foreach (Window w in Application.Current.Windows) w.WindowState = WindowState.Minimized;
                break;

            case Cmd.HelpShortcuts: HelpDialogs.ShowShortcuts(this); break;
            case Cmd.HelpAbout: HelpDialogs.ShowAbout(this); break;
            case Cmd.HelpCheckUpdates: Updater.ManualCheck(this); break;
            case Cmd.HelpTopics: HelpDialogs.ShowShortcuts(this); break;

            case DialogRecallCommand: AnalysisDialogs.ShowRecall(this); break;

            default:
                if (!AnalysisDialogs.TryOpen(cmd, this))
                    MessageBox.Show(this, Loc.T("This feature is not available yet.", "Bu özellik henüz kullanılamıyor."), "StatForge",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                break;
        }
    }

    private void CommitEdits()
    {
        DataGridView.CommitEdit(DataGridEditingUnit.Row, true);
        VariableGridView.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private void SetGridFont(double size)
    {
        _fontSize = Math.Clamp(size, 8, 28);
        DataGridView.FontSize = VariableGridView.FontSize = _fontSize;
        DataGridView.RowHeight = VariableGridView.RowHeight = _fontSize * 1.8;
    }

    private void InsertVariable()
    {
        CommitEdits();
        int index = Tabs.SelectedItem == VariableTab
            ? (VariableGridView.CurrentCell.Item as VariableRow)?.Index ?? State.Dataset.VariableCount
            : CurrentDataCell().Col;
        if (index < 0 || index > State.Dataset.VariableCount) index = State.Dataset.VariableCount;
        State.Editor.InsertVariable(index);
    }

    private void InsertCase()
    {
        CommitEdits();
        int row = CurrentDataCell().Row;
        if (row < 0 || row > State.Dataset.CaseCount) row = State.Dataset.CaseCount;
        State.Editor.InsertCase(row);
    }

    // ---- files ----------------------------------------------------------------------------------

    private const string SavFilter = "SPSS Statistics (*.sav, *.zsav)|*.sav;*.zsav";

    private bool ConfirmDiscard()
    {
        CommitEdits();
        if (!State.Dataset.IsDirty || (State.Dataset.VariableCount == 0 && State.Dataset.CaseCount == 0)) return true;
        var r = MessageBox.Show(this,
            Loc.T($"Save contents of data editor to {State.Dataset.Name}?", $"Veri düzenleyicinin içeriği {State.Dataset.Name} dosyasına kaydedilsin mi?"),
            "StatForge", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes) return Save(false);
        return true;
    }

    private void OpenData()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog
        {
            Filter = SavFilter + "|Excel (*.xlsx, *.xls)|*.xlsx;*.xls|CSV (*.csv, *.txt, *.dat)|*.csv;*.txt;*.dat|Stata (*.dta)|*.dta|SAS " + Loc.T("transport", "aktarım") + " (*.xpt)|*.xpt|SPSS " + Loc.T("portable", "taşınabilir") + " (*.por)|*.por|dBASE (*.dbf)|*.dbf|" + Loc.T("All files", "Tüm dosyalar") + " (*.*)|*.*",
            Title = Loc.T("Open Data", "Veri Aç"),
        };
        if (dlg.ShowDialog(this) != true) return;
        LoadFile(dlg.FileName);
    }

    public void LoadFile(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        Dataset ds;
        try
        {
            ds = ext switch
            {
                ".sav" or ".zsav" => SavReader.Read(path),
                ".xlsx" or ".xls" => ExcelImporter.Import(path),
                ".dta" => StatForge.IO.Foreign.StataFile.Read(path),
                ".xpt" => StatForge.IO.Foreign.XportReader.Read(path).Data,
                ".por" => StatForge.IO.Foreign.PortableFile.Read(path),
                ".dbf" => StatForge.IO.Foreign.DbfReader.Read(path),
                _ => CsvImporter.Import(path),
            };
        }
        catch (InvalidDataException ex)
        {
            MessageBox.Show(this, ex.Message, "StatForge", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (ext is not (".sav" or ".zsav")) ds.FilePath = null;
        State.ReplaceDataset(ds);
        string syntax = ext switch
        {
            ".sav" or ".zsav" => $"GET\n  FILE='{path}'.\nDATASET NAME {ds.Name} WINDOW=FRONT.",
            ".dta" => $"GET STATA FILE='{path}'.",
            ".xpt" => $"GET SAS DATA='{path}'.",
            ".por" => $"IMPORT FILE='{path}'.",
            ".dbf" => $"GET TRANSLATE FILE='{path}'\n  /TYPE=DBF.",
            _ => $"GET DATA /FILE='{path}'.",
        };
        SyntaxRunner.LogOnly(syntax);
    }

    private void ImportCsv()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = "CSV (*.csv, *.txt, *.dat)|*.csv;*.txt;*.dat|" + Loc.T("All files", "Tüm dosyalar") + " (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private void ImportOther(string filter)
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = filter + "|" + Loc.T("All files", "Tüm dosyalar") + " (*.*)|*.*" };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private void ImportExcel()
    {
        if (!ConfirmDiscard()) return;
        var dlg = new OpenFileDialog { Filter = "Excel (*.xlsx, *.xls)|*.xlsx;*.xls" };
        if (dlg.ShowDialog(this) == true) LoadFile(dlg.FileName);
    }

    private bool Save(bool saveAs)
    {
        CommitEdits();
        var ds = State.Dataset;
        string? path = ds.FilePath;
        if (saveAs || path == null || !path.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
        {
            var dlg = new SaveFileDialog { Filter = "SPSS Statistics (*.sav)|*.sav|Stata 14+ (*.dta)|*.dta|SPSS " + Loc.T("portable", "taşınabilir") + " (*.por)|*.por", FileName = ds.Name, Title = Loc.T("Save Data As", "Veriyi Farklı Kaydet") };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
            // Other formats are a copy: the editor keeps its .sav identity (as SPSS's Save As for other types).
            string other = Path.GetExtension(path).ToLowerInvariant();
            if (other is ".dta" or ".por")
            {
                if (other == ".dta") StatForge.IO.Foreign.StataFile.Write(ds, path); else StatForge.IO.Foreign.PortableFile.Write(ds, path);
                SyntaxRunner.LogOnly(other == ".dta" ? $"SAVE TRANSLATE OUTFILE='{path}'\n  /TYPE=STATA /REPLACE." : $"EXPORT OUTFILE='{path}'.");
                return true;
            }
        }
        SavWriter.Write(ds, path);
        ds.FilePath = path;
        ds.IsDirty = false;
        SyntaxRunner.LogOnly($"SAVE OUTFILE='{path}'\n  /COMPRESSED.");
        UpdateTitle();
        return true;
    }

    private void UpdateTitle()
    {
        var ds = State.Dataset;
        string file = ds.FilePath != null ? Path.GetFileName(ds.FilePath) : Loc.T("Untitled1", "Adsız1");
        Title = $"{(ds.IsDirty ? "*" : "")}{file} [{ds.Name}] - StatForge {Loc.T("Data Editor", "Veri Düzenleyici")}";
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        Application.Current.Shutdown();
    }
}

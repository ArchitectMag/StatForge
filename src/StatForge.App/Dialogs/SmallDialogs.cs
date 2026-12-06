using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using StatForge.App.Shell;
using StatForge.Core.Data;

namespace StatForge.App.Dialogs;

/// <summary>Edit &gt; Find (Find and Replace - Data View): searches the current variable's column.</summary>
public static class FindDialog
{
    private static string _last = "";

    public static void Show(MainWindow owner)
    {
        var ds = AppState.Current.Dataset;
        var w = new Window
        {
            Owner = owner, Title = Loc.T("Find and Replace - Data View", "Bul ve Değiştir - Veri Görünümü"), SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = Shell.Theme.Panel,
        };
        var (startRow, col) = owner.CurrentCell;
        if (col < 0 || col >= ds.VariableCount) col = 0;
        var column = new TextBlock { Margin = new Thickness(0, 0, 0, 6) };
        var find = new TextBox { Width = 260, Text = _last };
        var replace = new TextBox { Width = 260 };
        var matchCase = new CheckBox { Content = Loc.T("Match case", "Büyük/küçük harf eşleştir"), Margin = new Thickness(0, 6, 0, 0) };
        var whole = new CheckBox { Content = Loc.T("Entire cell", "Tüm hücre"), Margin = new Thickness(0, 4, 0, 0) };
        var status = new TextBlock { Margin = new Thickness(0, 6, 0, 0), Foreground = Shell.Theme.MutedText };
        int row = startRow;

        bool Matches(int r)
        {
            string cell = ds.FormatValue(r, col, AppState.Current.ShowValueLabels).Trim();
            string q = find.Text;
            var cmp = matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            return whole.IsChecked == true ? string.Equals(cell, q, cmp) : cell.Contains(q, cmp);
        }

        bool FindNext()
        {
            _last = find.Text;
            if (ds.VariableCount == 0 || find.Text.Length == 0) return false;
            for (int i = 1; i <= ds.CaseCount; i++)
            {
                int r = ((row < 0 ? -1 : row) + i) % ds.CaseCount;
                if (Matches(r)) { row = r; owner.GoToCell(r, col); status.Text = ""; return true; }
            }
            status.Text = Loc.T("The search item was not found.", "Aranan öğe bulunamadı.");
            return false;
        }

        void ReplaceOne()
        {
            if (row < 0 || row >= ds.CaseCount || !Matches(row)) { FindNext(); return; }
            var v = ds.Variables[col];
            string cell = ds.FormatValue(row, col);
            string updated = whole.IsChecked == true ? replace.Text : cell.Replace(find.Text, replace.Text, matchCase.IsChecked == true ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
            object value = v.IsString ? updated : Dataset.ParseNumber(updated);
            AppState.Current.Editor.SetCell(row, col, value);
            FindNext();
        }

        void Sync() => column.Text = $"{Loc.T("Column", "Sütun")}: {(ds.VariableCount > 0 ? ds.Variables[col].Name : "")}";
        Sync();

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(column);
        root.Children.Add(new TextBlock { Text = Loc.T("Find:", "Bul:") });
        root.Children.Add(find);
        var showReplace = new CheckBox { Content = Loc.T("Replace", "Değiştir"), Margin = new Thickness(0, 6, 0, 2) };
        var replPanel = new StackPanel { Visibility = Visibility.Collapsed };
        replPanel.Children.Add(new TextBlock { Text = Loc.T("Replace with:", "Şununla değiştir:") });
        replPanel.Children.Add(replace);
        showReplace.Checked += (_, _) => replPanel.Visibility = Visibility.Visible;
        showReplace.Unchecked += (_, _) => replPanel.Visibility = Visibility.Collapsed;
        root.Children.Add(showReplace);
        root.Children.Add(replPanel);
        root.Children.Add(matchCase);
        root.Children.Add(whole);
        root.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        Button B(string t, Action a) { var b = new Button { Content = t, MinWidth = 80, Margin = new Thickness(4, 0, 4, 0), Padding = new Thickness(8, 3, 8, 3) }; b.Click += (_, _) => a(); buttons.Children.Add(b); return b; }
        B(Loc.T("Find Next", "Sonrakini Bul"), () => FindNext()).IsDefault = true;
        var rep = B(Loc.T("Replace", "Değiştir"), ReplaceOne);
        rep.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = showReplace });
        B(Loc.T("Close", "Kapat"), w.Close).IsCancel = true;
        B(Loc.Help, () => MessageBox.Show(w, Loc.T("Searches the current variable (column) of the Data View.", "Veri Görünümünün geçerli değişkeninde (sütununda) arar."), Loc.Help));
        root.Children.Add(buttons);
        w.Content = root;
        w.Loaded += (_, _) => { find.Focus(); find.SelectAll(); };
        w.Show();
    }
}

/// <summary>Edit &gt; Go to Case / Go to Variable.</summary>
public static class GoToDialog
{
    public static void GoToCase(MainWindow owner)
    {
        var ds = AppState.Current.Dataset;
        var box = new TextBox { Width = 120, Text = (System.Math.Max(owner.CurrentCell.Row, 0) + 1).ToString() };
        if (Ask(owner, Loc.T("Go To", "Git"), Loc.T("Go to case number:", "Vaka numarasına git:"), box) &&
            int.TryParse(box.Text, out int n) && n >= 1)
            owner.GoToCell(System.Math.Min(n, System.Math.Max(ds.CaseCount, 1)) - 1, System.Math.Max(owner.CurrentCell.Col, 0));
    }

    public static void GoToVariable(MainWindow owner)
    {
        var ds = AppState.Current.Dataset;
        if (ds.VariableCount == 0) return;
        var combo = new ComboBox { Width = 220, IsEditable = true, ItemsSource = ds.Variables.Select(v => v.Name).ToList(), SelectedIndex = System.Math.Max(owner.CurrentCell.Col, 0) < ds.VariableCount ? System.Math.Max(owner.CurrentCell.Col, 0) : 0 };
        if (Ask(owner, Loc.T("Go To", "Git"), Loc.T("Go to variable:", "Değişkene git:"), combo))
        {
            int idx = ds.IndexOf(combo.Text);
            if (idx >= 0) owner.GoToCell(System.Math.Max(owner.CurrentCell.Row, 0), idx);
        }
    }

    private static bool Ask(Window owner, string title, string prompt, Control input)
    {
        var w = new Window
        {
            Owner = owner, Title = title, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, Background = Shell.Theme.Panel,
        };
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0, 0, 0, 4) });
        root.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
        var go = new Button { Content = Loc.T("Go", "Git"), MinWidth = 76, Margin = new Thickness(4, 0, 4, 0), IsDefault = true };
        go.Click += (_, _) => w.DialogResult = true;
        var close = new Button { Content = Loc.T("Close", "Kapat"), MinWidth = 76, Margin = new Thickness(4, 0, 4, 0), IsCancel = true };
        buttons.Children.Add(go); buttons.Children.Add(close);
        root.Children.Add(buttons);
        w.Content = root;
        w.Loaded += (_, _) => { input.Focus(); if (input is TextBox tb) tb.SelectAll(); };
        return w.ShowDialog() == true;
    }
}

/// <summary>Help &gt; Keyboard Shortcuts and About.</summary>
public static class HelpDialogs
{
    public static void ShowShortcuts(Window owner)
    {
        var w = new Window
        {
            Owner = owner, Title = Loc.T("Keyboard Shortcuts", "Klavye Kısayolları"), Width = 860, Height = 560,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
        };
        string Scope(ShortcutScope s) => s switch
        {
            ShortcutScope.Global => Loc.T("All windows", "Tüm pencereler"),
            ShortcutScope.DataEditor => Loc.T("Data Editor", "Veri Düzenleyici"),
            ShortcutScope.Viewer => Loc.T("Viewer", "Görüntüleyici"),
            ShortcutScope.Syntax => Loc.T("Syntax Editor", "Sözdizimi Düzenleyicisi"),
            _ => s.ToString(),
        };
        var rows = ShortcutMap.All.Select(s => new { Keys = s.GestureText, Window = Scope(s.Scope), Command = s.CommandId, Source = s.Source }).ToList<object>();
        // Navigation keys handled by the grids (IBM Data Editor shortcuts).
        string de = Loc.T("Data Editor", "Veri Düzenleyici");
        foreach (var (k, c) in new[]
        {
            ("F2", Loc.T("Edit the active cell", "Etkin hücreyi düzenle")), ("Ctrl+Left/Right", Loc.T("First/last variable", "İlk/son değişken")),
            ("Ctrl+Up/Down", Loc.T("First/last case", "İlk/son vaka")), ("Ctrl+Home/End", Loc.T("First/last cell", "İlk/son hücre")),
            ("Shift+Space", Loc.T("Select the case (row)", "Vakayı (satırı) seç")), ("Ctrl+Space", Loc.T("Select the variable (column)", "Değişkeni (sütunu) seç")),
            ("Space", Loc.T("Variable View: open Type / Values / Missing dialog", "Değişken Görünümü: Tür / Değerler / Eksik iletişim kutusunu aç")),
        })
            rows.Add(new { Keys = k, Window = de, Command = c, Source = "IBM SPSS 30 docs: Data Editor Keyboard Shortcuts" });
        var grid = new DataGrid { ItemsSource = rows, IsReadOnly = true, AutoGenerateColumns = true, HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(8) };
        w.Content = grid;
        w.ShowDialog();
    }

    public static void ShowAbout(Window owner) =>
        MessageBox.Show(owner,
            Loc.T("StatForge\nStatistical analysis with SPSS-compatible menus, shortcuts, syntax and .sav files.\n\n© MAGDEV. All rights reserved.\nFor educational use only. Commercial use is prohibited and it may not be sold for money.\n\nStatForge is an independent program and is not affiliated with IBM. SPSS is a trademark of IBM Corporation.",
                  "StatForge\nSPSS uyumlu menüler, kısayollar, sözdizimi ve .sav dosyalarıyla istatistiksel analiz.\n\n© MAGDEV. Tüm hakları saklıdır.\nSadece öğrenim için kullanılabilir. Ticari kullanımı yasaktır ve para ile satılamaz.\n\nStatForge bağımsız bir programdır ve IBM ile bağlantılı değildir. SPSS, IBM Corporation'ın ticari markasıdır."),
            Loc.T("About StatForge", "StatForge Hakkında"), MessageBoxButton.OK, MessageBoxImage.Information);
}

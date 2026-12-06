using System.IO;
using System.Windows;
using System.Windows.Media;

namespace StatForge.App.Shell;

public enum UiTheme { Dark, Light }

/// <summary>
/// Dark / light appearance. Standard controls follow WPF's Fluent theme (<see cref="Application.ThemeMode"/>);
/// the app's own colours are the brushes below, which are recoloured in place so every window updates at once.
/// Dark is the default; the choice is remembered between runs.
/// </summary>
public static class Theme
{
    public static UiTheme Current { get; private set; } = UiTheme.Dark;
    public static bool IsDark => Current == UiTheme.Dark;
    public static event EventHandler? Changed;

    /// <summary>Menu, tool bar, status bar and dialog background.</summary>
    public static SolidColorBrush Panel { get; } = new();
    /// <summary>Background of grids, the output document and the syntax editor.</summary>
    public static SolidColorBrush Surface { get; } = new();
    public static SolidColorBrush Text { get; } = new();
    public static SolidColorBrush MutedText { get; } = new();
    public static SolidColorBrush GridLine { get; } = new();
    /// <summary>Output outline pane and syntax line-number gutter.</summary>
    public static SolidColorBrush Sidebar { get; } = new();
    public static SolidColorBrush Splitter { get; } = new();
    public static SolidColorBrush TableLine { get; } = new();
    public static SolidColorBrush TableLabelBack { get; } = new();
    public static SolidColorBrush TableHeaderText { get; } = new();
    public static SolidColorBrush WarningBack { get; } = new();
    public static SolidColorBrush WarningBorder { get; } = new();
    public static SolidColorBrush ErrorBack { get; } = new();
    public static SolidColorBrush ErrorBorder { get; } = new();
    public static SolidColorBrush Selection { get; } = new();
    public static SolidColorBrush SelectionSoft { get; } = new();

    private static string SettingsFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StatForge", "theme.txt");

    static Theme() => Recolor();

    /// <summary>Applies the remembered theme (dark if none was saved). Call once at startup.</summary>
    public static void Initialize()
    {
        try
        {
            if (File.Exists(SettingsFile) && File.ReadAllText(SettingsFile).Trim() == "light") Current = UiTheme.Light;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Apply();
    }

    public static void Set(UiTheme theme)
    {
        if (theme == Current) return;
        Current = theme;
        Apply();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, IsDark ? "dark" : "light");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void Apply()
    {
#pragma warning disable WPF0001 // Fluent ThemeMode is marked experimental
        if (Application.Current != null)
        {
            Recolor();
            Application.Current.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
            ApplyCompactStyles(Application.Current);
        }
#pragma warning restore WPF0001
        Recolor();
    }

    private static ResourceDictionary? _compact;

    /// <summary>
    /// Fluent is sized for touch (32 px rows, 120 px check boxes). SPSS dialogs are dense, so the controls used in the
    /// dialogs and grids get desktop-sized padding and minimums, based on the Fluent styles so they keep its colours.
    /// </summary>
    private static void ApplyCompactStyles(Application app)
    {
        if (_compact != null) app.Resources.MergedDictionaries.Remove(_compact);
        var dict = new ResourceDictionary();
        _compact = dict;
        void Add(Type t, params (DependencyProperty P, object V)[] setters)
        {
            var s = new Style(t, app.TryFindResource(t) as Style);
            foreach (var (p, v) in setters) s.Setters.Add(new Setter(p, v));
            dict[t] = s;
        }
        var zero = (double)0;
        Add(typeof(System.Windows.Controls.Button), (FrameworkElement.MinHeightProperty, 24.0), (FrameworkElement.MinWidthProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(8, 2, 8, 2)));
        Add(typeof(System.Windows.Controls.ListBoxItem), (FrameworkElement.MinHeightProperty, zero), (FrameworkElement.MarginProperty, new Thickness(0)),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(4, 1, 4, 1)));
        Add(typeof(System.Windows.Controls.ListBox), (System.Windows.Controls.Control.PaddingProperty, new Thickness(1)));
        Add(typeof(System.Windows.Controls.CheckBox), (FrameworkElement.MinHeightProperty, 20.0), (FrameworkElement.MinWidthProperty, zero));
        Add(typeof(System.Windows.Controls.RadioButton), (FrameworkElement.MinHeightProperty, 20.0), (FrameworkElement.MinWidthProperty, zero));
        Add(typeof(System.Windows.Controls.TextBox), (FrameworkElement.MinHeightProperty, 22.0), (FrameworkElement.MinWidthProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(4, 2, 4, 2)));
        Add(typeof(System.Windows.Controls.ComboBox), (FrameworkElement.MinHeightProperty, 22.0), (FrameworkElement.MinWidthProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(6, 2, 6, 2)));
        Add(typeof(System.Windows.Controls.ComboBoxItem), (FrameworkElement.MinHeightProperty, zero), (FrameworkElement.MarginProperty, new Thickness(0)),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(6, 2, 6, 2)));
        Add(typeof(System.Windows.Controls.MenuItem), (FrameworkElement.MinHeightProperty, zero));
        dict[typeof(System.Windows.Controls.Primitives.DataGridRowHeader)] = RowHeaderStyle();
        Add(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (FrameworkElement.MinHeightProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(4, 0, 4, 0)));
        Add(typeof(System.Windows.Controls.DataGridCell), (FrameworkElement.MinHeightProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(0)));
        Add(typeof(System.Windows.Controls.TreeViewItem), (FrameworkElement.MinHeightProperty, zero),
            (System.Windows.Controls.Control.PaddingProperty, new Thickness(2, 1, 2, 1)));
        app.Resources.MergedDictionaries.Add(dict);
    }

    private static void Recolor()
    {
        bool d = IsDark;
        Set(Panel, d ? 0x202020 : 0xF3F3F3);
        Set(Surface, d ? 0x1B1B1B : 0xFFFFFF);
        Set(Text, d ? 0xE6E6E6 : 0x000000);
        Set(MutedText, d ? 0xA0A0A0 : 0x555555);
        Set(GridLine, d ? 0x3A3A3A : 0xD8D8D8);
        Set(Sidebar, d ? 0x252525 : 0xF7F7F7);
        Set(Splitter, d ? 0x3A3A3A : 0xDDDDDD);
        Set(TableLine, d ? 0x6A6A6A : 0xA0A0A0);
        Set(TableLabelBack, d ? 0x262A31 : 0xF4F6F9);
        Set(TableHeaderText, d ? 0x8FB4F0 : 0x264078);
        Set(WarningBack, d ? 0x3A3418 : 0xFFF8D0);
        Set(WarningBorder, d ? 0xA08A20 : 0xC0A000);
        Set(ErrorBack, d ? 0x3C2222 : 0xFFEEEE);
        Set(ErrorBorder, d ? 0xD05050 : 0xB00000);
        Set(Selection, d ? 0x5C8FE0 : 0x3366CC);
        Set(SelectionSoft, d ? 0x34507A : 0x99BBEE);
    }

    // Styles freeze their values, so the shared (recoloured) brushes are copied into them; the styles are rebuilt on every switch.
    /// <summary>Case-number row header as in the SPSS Data Editor: a flat cell with the number right-aligned.</summary>
    private static Style RowHeaderStyle()
    {
        var border = new FrameworkElementFactory(typeof(System.Windows.Controls.Border));
        border.SetValue(System.Windows.Controls.Border.BackgroundProperty, Panel.Clone());
        border.SetValue(System.Windows.Controls.Border.BorderBrushProperty, GridLine.Clone());
        border.SetValue(System.Windows.Controls.Border.BorderThicknessProperty, new Thickness(0, 0, 1, 1));
        border.SetValue(System.Windows.Controls.Border.PaddingProperty, new Thickness(2, 0, 6, 0));
        var content = new FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        var s = new Style(typeof(System.Windows.Controls.Primitives.DataGridRowHeader));
        s.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, Text.Clone()));
        s.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty,
            new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Primitives.DataGridRowHeader)) { VisualTree = border }));
        return s;
    }

    private static void Set(SolidColorBrush b, int rgb) =>
        b.Color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}

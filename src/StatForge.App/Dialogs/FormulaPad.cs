using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StatForge.App.Shell;

namespace StatForge.App.Dialogs;

/// <summary>A function offered by the formula builder: its group, template ("?" marks an argument) and description.</summary>
public sealed record FormulaFunction(string GroupEn, string GroupTr, string Name, string Template, string En, string Tr);

/// <summary>
/// The SPSS expression builder shown under the Compute Variable and Select Cases expression boxes: a calculator keypad
/// and the function groups with their functions. Only functions the expression compiler supports are listed.
/// </summary>
public static class FormulaPad
{
    private static FormulaFunction F(string gEn, string gTr, string name, string template, string en, string tr) => new(gEn, gTr, name, template, en, tr);

    public static readonly IReadOnlyList<FormulaFunction> Functions =
    [
        F("Arithmetic", "Aritmetik", "ABS", "ABS(?)", "Absolute value.", "Mutlak değer."),
        F("Arithmetic", "Aritmetik", "ARSIN", "ARSIN(?)", "Arcsine, in radians.", "Ark sinüs (radyan)."),
        F("Arithmetic", "Aritmetik", "ARCOS", "ARCOS(?)", "Arccosine, in radians.", "Ark kosinüs (radyan)."),
        F("Arithmetic", "Aritmetik", "ARTAN", "ARTAN(?)", "Arctangent, in radians.", "Ark tanjant (radyan)."),
        F("Arithmetic", "Aritmetik", "COS", "COS(?)", "Cosine of an angle in radians.", "Radyan cinsinden açının kosinüsü."),
        F("Arithmetic", "Aritmetik", "EXP", "EXP(?)", "e raised to the power of the argument.", "e üzeri bağımsız değişken."),
        F("Arithmetic", "Aritmetik", "LG10", "LG10(?)", "Base-10 logarithm.", "10 tabanında logaritma."),
        F("Arithmetic", "Aritmetik", "LN", "LN(?)", "Natural logarithm.", "Doğal logaritma."),
        F("Arithmetic", "Aritmetik", "MOD", "MOD(?,?)", "Remainder of the first argument divided by the second.", "Birinci bağımsız değişkenin ikinciye bölümünden kalan."),
        F("Arithmetic", "Aritmetik", "RND", "RND(?)", "Rounds to the nearest integer.", "En yakın tamsayıya yuvarlar."),
        F("Arithmetic", "Aritmetik", "SIN", "SIN(?)", "Sine of an angle in radians.", "Radyan cinsinden açının sinüsü."),
        F("Arithmetic", "Aritmetik", "SQRT", "SQRT(?)", "Square root.", "Karekök."),
        F("Arithmetic", "Aritmetik", "TAN", "TAN(?)", "Tangent of an angle in radians.", "Radyan cinsinden açının tanjantı."),
        F("Arithmetic", "Aritmetik", "TRUNC", "TRUNC(?)", "Truncates toward zero.", "Sıfıra doğru keser."),

        F("Statistical", "İstatistiksel", "CFVAR", "CFVAR(?,?)", "Coefficient of variation of the valid arguments.", "Geçerli bağımsız değişkenlerin değişim katsayısı."),
        F("Statistical", "İstatistiksel", "MAX", "MAX(?,?)", "Largest valid value.", "En büyük geçerli değer."),
        F("Statistical", "İstatistiksel", "MEAN", "MEAN(?,?)", "Mean of the valid arguments.", "Geçerli bağımsız değişkenlerin ortalaması."),
        F("Statistical", "İstatistiksel", "MEDIAN", "MEDIAN(?,?)", "Median of the valid arguments.", "Geçerli bağımsız değişkenlerin ortancası."),
        F("Statistical", "İstatistiksel", "MIN", "MIN(?,?)", "Smallest valid value.", "En küçük geçerli değer."),
        F("Statistical", "İstatistiksel", "SD", "SD(?,?)", "Standard deviation of the valid arguments.", "Geçerli bağımsız değişkenlerin standart sapması."),
        F("Statistical", "İstatistiksel", "SUM", "SUM(?,?)", "Sum of the valid arguments.", "Geçerli bağımsız değişkenlerin toplamı."),
        F("Statistical", "İstatistiksel", "VARIANCE", "VARIANCE(?,?)", "Variance of the valid arguments.", "Geçerli bağımsız değişkenlerin varyansı."),

        F("Missing Values", "Eksik Değerler", "MISSING", "MISSING(?)", "1 if the variable's value is user- or system-missing.", "Değişkenin değeri kullanıcı ya da sistem eksikse 1."),
        F("Missing Values", "Eksik Değerler", "NMISS", "NMISS(?,?)", "Number of missing arguments.", "Eksik bağımsız değişken sayısı."),
        F("Missing Values", "Eksik Değerler", "NVALID", "NVALID(?,?)", "Number of valid arguments.", "Geçerli bağımsız değişken sayısı."),
        F("Missing Values", "Eksik Değerler", "SYSMIS", "SYSMIS(?)", "1 if the value is system-missing.", "Değer sistem eksikse 1."),
        F("Missing Values", "Eksik Değerler", "VALUE", "VALUE(?)", "The value, ignoring user-missing definitions.", "Kullanıcı eksik tanımlarını yok sayarak değer."),

        F("Search", "Arama", "ANY", "ANY(?,?,?)", "1 if the first argument equals any of the others.", "Birinci bağımsız değişken diğerlerinden birine eşitse 1."),
        F("Search", "Arama", "RANGE", "RANGE(?,?,?)", "1 if the first argument is within any of the ranges.", "Birinci bağımsız değişken aralıklardan birindeyse 1."),

        F("String", "Dize", "CONCAT", "CONCAT(?,?)", "Joins strings.", "Dizeleri birleştirir."),
        F("String", "Dize", "CHAR.INDEX", "CHAR.INDEX(?,?)", "Position of the first occurrence of a substring.", "Alt dizenin ilk geçtiği konum."),
        F("String", "Dize", "CHAR.LENGTH", "CHAR.LENGTH(?)", "Length of the string without trailing blanks.", "Sondaki boşluklar hariç dize uzunluğu."),
        F("String", "Dize", "CHAR.SUBSTR", "CHAR.SUBSTR(?,?,?)", "Substring from a position, with an optional length.", "Bir konumdan başlayan alt dize (uzunluk isteğe bağlı)."),
        F("String", "Dize", "LOWER", "LOWER(?)", "Converts to lower case.", "Küçük harfe çevirir."),
        F("String", "Dize", "LTRIM", "LTRIM(?)", "Removes leading blanks.", "Baştaki boşlukları siler."),
        F("String", "Dize", "RTRIM", "RTRIM(?)", "Removes trailing blanks.", "Sondaki boşlukları siler."),
        F("String", "Dize", "UPCASE", "UPCASE(?)", "Converts to upper case.", "Büyük harfe çevirir."),

        F("Conversion", "Dönüştürme", "NUMBER", "NUMBER(?,F8.2)", "Converts a string to a number using a format.", "Bir dizeyi biçim kullanarak sayıya çevirir."),
        F("Conversion", "Dönüştürme", "STRING", "STRING(?,F8.2)", "Converts a number to a string using a format.", "Bir sayıyı biçim kullanarak dizeye çevirir."),

        F("Date Creation", "Tarih Oluşturma", "DATE.DMY", "DATE.DMY(?,?,?)", "Date from day, month and year.", "Gün, ay ve yıldan tarih."),
        F("Date Creation", "Tarih Oluşturma", "DATE.MDY", "DATE.MDY(?,?,?)", "Date from month, day and year.", "Ay, gün ve yıldan tarih."),
        F("Date Extraction", "Tarih Çıkarma", "XDATE.YEAR", "XDATE.YEAR(?)", "Year of a date.", "Tarihin yılı."),
        F("Date Extraction", "Tarih Çıkarma", "XDATE.MONTH", "XDATE.MONTH(?)", "Month of a date.", "Tarihin ayı."),
        F("Date Extraction", "Tarih Çıkarma", "XDATE.MDAY", "XDATE.MDAY(?)", "Day of the month of a date.", "Tarihin ayın kaçıncı günü olduğu."),
        F("Date Arithmetic", "Tarih Aritmetiği", "CTIME.DAYS", "CTIME.DAYS(?)", "A time interval in days.", "Gün cinsinden zaman aralığı."),

        F("CDF & Noncentral CDF", "CDF ve Merkezi Olmayan CDF", "CDF.NORMAL", "CDF.NORMAL(?,?,?)", "Normal cumulative probability of a value (mean, sd).", "Bir değerin normal birikimli olasılığı (ortalama, ss)."),
        F("CDF & Noncentral CDF", "CDF ve Merkezi Olmayan CDF", "CDFNORM", "CDFNORM(?)", "Standard normal cumulative probability.", "Standart normal birikimli olasılık."),
        F("Inverse DF", "Ters DF", "IDF.NORMAL", "IDF.NORMAL(?,?,?)", "Normal quantile of a probability (mean, sd).", "Bir olasılığın normal yüzdeliği (ortalama, ss)."),
        F("Inverse DF", "Ters DF", "PROBIT", "PROBIT(?)", "Standard normal quantile.", "Standart normal yüzdelik."),
        F("Random Numbers", "Rastgele Sayılar", "RV.NORMAL", "RV.NORMAL(?,?)", "Random number from a normal distribution (mean, sd).", "Normal dağılımdan rastgele sayı (ortalama, ss)."),
        F("Random Numbers", "Rastgele Sayılar", "RV.UNIFORM", "RV.UNIFORM(?,?)", "Random number from a uniform distribution (min, max).", "Düzgün dağılımdan rastgele sayı (en küçük, en büyük)."),
        F("Random Numbers", "Rastgele Sayılar", "NORMAL", "NORMAL(?)", "Normal random number with mean 0 and the given sd.", "Ortalaması 0, verilen ss'li normal rastgele sayı."),
        F("Random Numbers", "Rastgele Sayılar", "UNIFORM", "UNIFORM(?)", "Uniform random number between 0 and the argument.", "0 ile bağımsız değişken arasında düzgün rastgele sayı."),

        F("Miscellaneous", "Diğer", "$CASENUM", "$CASENUM", "The case number.", "Vaka numarası."),
    ];

    private static readonly string[][] Keys =
    [
        ["+", "<", ">", "7", "8", "9"],
        ["-", "<=", ">=", "4", "5", "6"],
        ["*", "=", "~=", "1", "2", "3"],
        ["/", "&", "|", "0", ".", ""],
        ["**", "~", "()", "", "", "⌫"],
    ];

    /// <summary>Inserts text at the caret (replacing the selection); "?" in a template selects the first argument slot.</summary>
    public static void Insert(TextBox tb, string text)
    {
        int start = tb.SelectionStart;
        tb.SelectedText = text;
        int q = text.IndexOf('?');
        if (q >= 0) tb.Select(start + q, 1);
        else tb.Select(start + text.Length, 0);
        tb.Focus();
    }

    private static void Backspace(TextBox tb)
    {
        if (tb.SelectionLength > 0) tb.SelectedText = "";
        else if (tb.SelectionStart > 0)
        {
            int at = tb.SelectionStart - 1;
            tb.Text = tb.Text.Remove(at, 1);
            tb.Select(at, 0);
        }
        tb.Focus();
    }

    /// <summary>The keypad and function browser for <paramref name="tb"/>.</summary>
    public static FrameworkElement Build(TextBox tb)
    {
        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Keypad.
        var pad = new UniformGrid6();
        foreach (var row in Keys)
            foreach (var key in row)
            {
                if (key == "") { pad.Children.Add(new Border()); continue; }
                var b = new Button { Content = key, Width = 31, Height = 24, Margin = new Thickness(1), Padding = new Thickness(0), FontFamily = new FontFamily("Consolas"), Focusable = false };
                b.ToolTip = key == "⌫" ? Loc.T("Delete", "Sil") : null;
                b.Click += (_, _) =>
                {
                    if (key == "⌫") Backspace(tb);
                    else if (key == "()") { int s = tb.SelectionStart; string sel = tb.SelectedText; tb.SelectedText = "(" + sel + ")"; tb.Select(s + 1 + sel.Length, 0); tb.Focus(); }
                    else if (char.IsDigit(key[0]) || key == ".") Insert(tb, key);
                    else Insert(tb, " " + key + " ");
                };
                pad.Children.Add(b);
            }
        grid.Children.Add(pad);

        // Function groups and functions.
        var right = new Grid { Margin = new Thickness(10, 0, 0, 0) };
        right.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        right.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var gLabel = new TextBlock { Text = Loc.T("Function group:", "Fonksiyon grubu:"), Margin = new Thickness(0, 0, 0, 2) };
        var fLabel = new TextBlock { Text = Loc.T("Functions:", "Fonksiyonlar:"), Margin = new Thickness(6, 0, 0, 2) };
        Grid.SetColumn(fLabel, 1);
        var groups = new ListBox { Height = 110 };
        var funcs = new ListBox { Height = 110, Margin = new Thickness(6, 0, 0, 0), FontFamily = new FontFamily("Consolas") };
        Grid.SetRow(groups, 1);
        Grid.SetRow(funcs, 1);
        Grid.SetColumn(funcs, 1);
        var desc = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), MinHeight = 32, Foreground = Theme.MutedText };
        Grid.SetRow(desc, 2);
        Grid.SetColumnSpan(desc, 2);
        string all = Loc.T("All", "Tümü");
        groups.Items.Add(all);
        foreach (var g in Functions.Select(f => Loc.T(f.GroupEn, f.GroupTr)).Distinct()) groups.Items.Add(g);
        void Fill()
        {
            funcs.Items.Clear();
            string? g = groups.SelectedItem as string;
            foreach (var f in Functions.Where(f => g == null || g == all || Loc.T(f.GroupEn, f.GroupTr) == g).OrderBy(f => f.Name, StringComparer.Ordinal))
                funcs.Items.Add(new ListBoxItem { Content = f.Name, Tag = f });
        }
        groups.SelectionChanged += (_, _) => Fill();
        funcs.SelectionChanged += (_, _) =>
        {
            if (funcs.SelectedItem is ListBoxItem { Tag: FormulaFunction f }) desc.Text = $"{f.Template}  —  {Loc.T(f.En, f.Tr)}";
        };
        funcs.MouseDoubleClick += (_, _) => { if (funcs.SelectedItem is ListBoxItem { Tag: FormulaFunction f }) Insert(tb, f.Template); };
        groups.SelectedIndex = 0;
        foreach (var e in new UIElement[] { gLabel, fLabel, groups, funcs, desc }) right.Children.Add(e);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);

        var note = new TextBlock
        {
            Text = Loc.T("Double-click a function to insert it; ? marks an argument to fill in.", "Eklemek için bir fonksiyona çift tıklayın; ? doldurulacak bağımsız değişkeni gösterir."),
            Foreground = Theme.MutedText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0),
        };
        var outer = new StackPanel();
        outer.Children.Add(grid);
        outer.Children.Add(note);
        return outer;
    }

    /// <summary>A six-column uniform grid for the keypad.</summary>
    private sealed class UniformGrid6 : System.Windows.Controls.Primitives.UniformGrid
    {
        public UniformGrid6() { Columns = 6; VerticalAlignment = VerticalAlignment.Top; }
    }
}

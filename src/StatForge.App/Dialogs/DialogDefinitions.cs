using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

/// <summary>
/// Every menu dialog, with the controls SPSS shows and the syntax its Paste button writes.
/// OK runs exactly the pasted syntax, so a dialog and its syntax always give the same output.
/// </summary>
public static partial class DialogDefinitions
{
    private static readonly Opt[] Tails = [new("TWOTAIL", "Two-tailed", "Çift yönlü"), new("ONETAIL", "One-tailed", "Tek yönlü")];

    private static Sub CiOptions(string id = "ci") => new("Options...", "Seçenekler...",
    [
        new Field(id, "Confidence Interval Percentage", "Güven Aralığı Yüzdesi", "95", Width: 50),
        new Radio("miss", "Missing Values", "Eksik Değerler",
            [new("ANALYSIS", "Exclude cases analysis by analysis", "Vakaları analiz bazında dışla"), new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla")], "ANALYSIS"),
    ]);

    private static Sub DefineGroups(bool range = false) => range
        ? new("Define Range...", "Aralık Tanımla...", [new Field("g1", "Minimum", "En Küçük", "1", Width: 60), new Field("g2", "Maximum", "En Büyük", "", Width: 60)])
        : new("Define Groups...", "Grupları Tanımla...", [new Field("g1", "Group 1", "Grup 1", "1", Width: 60), new Field("g2", "Group 2", "Grup 2", "2", Width: 60)]);

    private static string? GroupError(Values v) =>
        v.S("g1").Trim().Length == 0 || v.S("g2").Trim().Length == 0
            ? Loc.T("Define the groups first (Define Groups...).", "Önce grupları tanımlayın (Grupları Tanımla...).")
            : null;

    public static IEnumerable<DialogDef> All()
    {
        // ================= Analyze > Descriptive Statistics =================
        yield return new DialogDef(Cmd.AnalyzeFrequencies, "Frequencies", "Frekanslar",
        [
            new VarBox("vars", "Variable(s)", "Değişken(ler)", Min: 1),
            new Check("table", "Display frequency tables", "Frekans tablolarını görüntüle", true),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Percentile Values", "Yüzdelik Değerleri",
                [
                    new Check("quart", "Quartiles", "Çeyrekler"),
                    new Field("ntiles", "Cut points for equal groups", "Eşit gruplar için kesme noktaları", "", Width: 50),
                    new Field("pct", "Percentile(s)", "Yüzdelik(ler)", "", Width: 120),
                ]),
                new Group("Central Tendency", "Merkezi Eğilim",
                    [new Check("mean", "Mean", "Ortalama"), new Check("median", "Median", "Ortanca"), new Check("mode", "Mode", "Tepe Değeri"), new Check("sum", "Sum", "Toplam")], true),
                new Group("Dispersion", "Dağılım",
                [
                    new Check("stddev", "Std. deviation", "Std. sapma"), new Check("variance", "Variance", "Varyans"), new Check("range", "Range", "Değişim aralığı"),
                    new Check("min", "Minimum", "En küçük"), new Check("max", "Maximum", "En büyük"), new Check("semean", "S.E. mean", "Ort. std. hatası"),
                ], true),
                new Group("Characterize Posterior Distribution", "Dağılımın Biçimi", [new Check("skew", "Skewness", "Çarpıklık"), new Check("kurt", "Kurtosis", "Basıklık")], true),
            ]),
            new Sub("Charts...", "Grafikler...",
            [
                new Radio("chart", "Chart Type", "Grafik Türü",
                [
                    new("NONE", "None", "Hiçbiri"), new("BAR", "Bar charts", "Çubuk grafikler"), new("PIE", "Pie charts", "Pasta grafikler"),
                    new("HIST", "Histograms", "Histogramlar"),
                ], "NONE"),
                new Check("normal", "Show normal curve on histogram", "Histogramda normal eğriyi göster"),
                new Radio("cvalues", "Chart Values", "Grafik Değerleri", [new("FREQ", "Frequencies", "Frekanslar"), new("PERCENT", "Percentages", "Yüzdeler")], "FREQ"),
            ]),
            new Sub("Format...", "Biçim...",
            [
                new Radio("order", "Order by", "Sırala", [
                    new("AVALUE", "Ascending values", "Artan değerler"), new("DVALUE", "Descending values", "Azalan değerler"),
                    new("AFREQ", "Ascending counts", "Artan sayımlar"), new("DFREQ", "Descending counts", "Azalan sayımlar")], "AVALUE"),
            ]),
        ], v =>
        {
            string stats = Words(v, ("mean", "MEAN"), ("median", "MEDIAN"), ("mode", "MODE"), ("sum", "SUM"), ("stddev", "STDDEV"), ("variance", "VARIANCE"),
                ("range", "RANGE"), ("min", "MINIMUM"), ("max", "MAXIMUM"), ("semean", "SEMEAN"), ("skew", "SKEWNESS SESKEW"), ("kurt", "KURTOSIS SEKURT"));
            string chart = v.S("chart") switch
            {
                "BAR" => Sub($"BARCHART {v.S("cvalues")}"),
                "PIE" => Sub($"PIECHART {v.S("cvalues")}"),
                "HIST" => Sub(v.B("normal") ? "HISTOGRAM NORMAL" : "HISTOGRAM"),
                _ => "",
            };
            var pcts = v.S("pct").Split([' ', ';', ','], StringSplitOptions.RemoveEmptyEntries).Select(p => Num(p, "")).Where(p => p != "");
            return Join($"FREQUENCIES VARIABLES={v.VarText("vars")}",
                If(!v.B("table"), Sub("FORMAT=NOTABLE")),
                If(v.B("table") && v.S("order") != "AVALUE", Sub($"FORMAT={v.S("order")}")),
                If(v.B("quart"), Sub("NTILES=4")),
                If(Num(v.S("ntiles"), "") != "", Sub($"NTILES={Num(v.S("ntiles"), "")}")),
                If(pcts.Any(), Sub($"PERCENTILES={string.Join(" ", pcts)}")),
                If(stats != "", Sub($"STATISTICS={stats}")),
                chart,
                Sub("ORDER=ANALYSIS"));
        });

        yield return new DialogDef(Cmd.AnalyzeDescriptives, "Descriptives", "Tanımlayıcılar",
        [
            new VarBox("vars", "Variable(s)", "Değişken(ler)", NumericOnly: true, Min: 1),
            new Check("save", "Save standardized values as variables", "Standartlaştırılmış değerleri değişken olarak kaydet"),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("", "", [new Check("mean", "Mean", "Ortalama", true), new Check("sum", "Sum", "Toplam")], true),
                new Group("Dispersion", "Dağılım",
                [
                    new Check("stddev", "Std. deviation", "Std. sapma", true), new Check("variance", "Variance", "Varyans"), new Check("range", "Range", "Değişim aralığı"),
                    new Check("min", "Minimum", "En küçük", true), new Check("max", "Maximum", "En büyük", true), new Check("semean", "S.E. mean", "Ort. std. hatası"),
                ], true),
                new Group("Characterize Posterior Distribution", "Dağılımın Biçimi", [new Check("kurt", "Kurtosis", "Basıklık"), new Check("skew", "Skewness", "Çarpıklık")], true),
            ]),
        ], v => Join($"DESCRIPTIVES VARIABLES={v.VarText("vars")}",
            If(v.B("save"), Sub("SAVE")),
            Sub("STATISTICS=" + Words(v, ("mean", "MEAN"), ("sum", "SUM"), ("stddev", "STDDEV"), ("variance", "VARIANCE"), ("range", "RANGE"),
                ("min", "MIN"), ("max", "MAX"), ("semean", "SEMEAN"), ("kurt", "KURTOSIS"), ("skew", "SKEWNESS")))));

        yield return new DialogDef(Cmd.AnalyzeExplore, "Explore", "Araştır",
        [
            new VarBox("dep", "Dependent List", "Bağımlı Liste", NumericOnly: true, Min: 1),
            new VarBox("factor", "Factor List", "Faktör Listesi"),
            new VarBox("label", "Label Cases by", "Vakaları Etiketle", Multi: false),
            new Radio("display", "Display", "Görüntüle", [new("BOTH", "Both", "Her ikisi"), new("STATS", "Statistics", "İstatistikler"), new("PLOTS", "Plots", "Grafikler")], "BOTH"),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("desc", "Descriptives", "Tanımlayıcılar", true),
                new Field("ci", "Confidence Interval for Mean", "Ortalama için Güven Aralığı", "95", Width: 50),
                new Check("outliers", "Outliers", "Uç değerler"),
                new Check("pctl", "Percentiles", "Yüzdelikler"),
            ]),
            new Sub("Plots...", "Grafikler...",
            [
                new Radio("box", "Boxplots", "Kutu Grafikleri", [new("GROUPS", "Factor levels together", "Faktör düzeyleri birlikte"), new("VARIABLES", "Dependents together", "Bağımlılar birlikte"), new("NONE", "None", "Hiçbiri")], "GROUPS"),
                new Group("Descriptive", "Tanımlayıcı", [new Check("stem", "Stem-and-leaf", "Gövde-yaprak", true), new Check("hist", "Histogram", "Histogram")]),
                new Check("npplot", "Normality plots with tests", "Testlerle normallik grafikleri"),
            ]),
        ], v =>
        {
            string by = v.Vars("factor").Count > 0 ? " BY " + v.VarText("factor") : "";
            var plots = new List<string>();
            if (v.S("box") != "NONE") plots.Add("BOXPLOT");
            if (v.B("stem")) plots.Add("STEMLEAF");
            if (v.B("hist")) plots.Add("HISTOGRAM");
            if (v.B("npplot")) plots.Add("NPPLOT");
            string plot = v.S("display") == "STATS" || plots.Count == 0 ? "PLOT NONE" : "PLOT " + string.Join(" ", plots);
            var stats = new List<string>();
            if (v.B("desc")) stats.Add("DESCRIPTIVES");
            if (v.B("outliers")) stats.Add("EXTREME");
            string statistics = v.S("display") == "PLOTS" || stats.Count == 0 ? "STATISTICS NONE" : "STATISTICS " + string.Join(" ", stats);
            return Join($"EXAMINE VARIABLES={v.VarText("dep")}{by}",
                v.Var("label") is { } id ? Sub($"ID={id}") : null,
                Sub(plot),
                If(v.S("box") != "NONE" && v.S("display") != "STATS", Sub($"COMPARE {v.S("box")}")),
                If(v.B("pctl") && v.S("display") != "PLOTS", Sub("PERCENTILES(5,10,25,50,75,90,95) HAVERAGE")),
                Sub(statistics),
                Sub($"CINTERVAL {Percent(v.S("ci"))}"),
                Sub("MISSING LISTWISE"),
                Sub("NOTOTAL"));
        });

        yield return new DialogDef(Cmd.AnalyzeCrosstabs, "Crosstabs", "Çapraz Tablolar",
        [
            new VarBox("rows", "Row(s)", "Satır(lar)", Min: 1),
            new VarBox("cols", "Column(s)", "Sütun(lar)", Min: 1),
            new VarBox("layer", "Layer 1 of 1", "Katman 1 / 1"),
            new Check("suppress", "Suppress tables", "Tabloları gizle"),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("chisq", "Chi-square", "Ki-kare"),
                new Group("Nominal", "Nominal", [new Check("cc", "Contingency coefficient", "Olumsallık katsayısı"), new Check("phi", "Phi and Cramer's V", "Phi ve Cramer V")]),
            ]),
            new Sub("Cells...", "Hücreler...",
            [
                new Group("Counts", "Sayımlar", [new Check("observed", "Observed", "Gözlenen", true), new Check("expected", "Expected", "Beklenen")], true),
                new Group("Percentages", "Yüzdeler", [new Check("row", "Row", "Satır"), new Check("column", "Column", "Sütun"), new Check("total", "Total", "Toplam")], true),
                new Group("Residuals", "Artıklar", [new Check("resid", "Unstandardized", "Standartlaştırılmamış"), new Check("sresid", "Standardized", "Standartlaştırılmış"), new Check("asresid", "Adjusted standardized", "Düzeltilmiş standartlaştırılmış")], true),
            ]),
        ], v =>
        {
            string layers = v.Vars("layer").Count > 0 ? " BY " + v.VarText("layer") : "";
            string stats = Words(v, ("chisq", "CHISQ"), ("cc", "CC"), ("phi", "PHI"));
            string cells = Words(v, ("observed", "COUNT"), ("expected", "EXPECTED"), ("row", "ROW"), ("column", "COLUMN"), ("total", "TOTAL"),
                ("resid", "RESID"), ("sresid", "SRESID"), ("asresid", "ASRESID"));
            return Join("CROSSTABS",
                Sub($"TABLES={v.VarText("rows")} BY {v.VarText("cols")}{layers}"),
                Sub(v.B("suppress") ? "FORMAT=AVALUE NOTABLES" : "FORMAT=AVALUE TABLES"),
                If(stats != "", Sub($"STATISTICS={stats}")),
                Sub($"CELLS={(cells == "" ? "NONE" : cells)}"),
                Sub("COUNT ROUND CELL"));
        });

        // ================= Analyze > Compare Means =================
        yield return new DialogDef(Cmd.AnalyzeMeans, "Means", "Ortalamalar",
        [
            new VarBox("dep", "Dependent List", "Bağımlı Liste", NumericOnly: true, Min: 1),
            new VarBox("ind", "Independent List (Layer 1 of 1)", "Bağımsız Liste (Katman 1 / 1)"),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Cell Statistics", "Hücre İstatistikleri",
                [
                    new Check("mean", "Mean", "Ortalama", true), new Check("count", "Number of Cases", "Vaka Sayısı", true), new Check("stddev", "Standard Deviation", "Standart Sapma", true),
                    new Check("median", "Median", "Ortanca"), new Check("semean", "Std. Error of Mean", "Ortalamanın Std. Hatası"), new Check("sum", "Sum", "Toplam"),
                    new Check("min", "Minimum", "En Küçük"), new Check("max", "Maximum", "En Büyük"), new Check("range", "Range", "Değişim Aralığı"),
                    new Check("variance", "Variance", "Varyans"), new Check("kurt", "Kurtosis", "Basıklık"), new Check("skew", "Skewness", "Çarpıklık"),
                ]),
            ]),
        ], v =>
        {
            string by = v.Vars("ind").Count > 0 ? " BY " + v.VarText("ind") : "";
            string cells = Words(v, ("mean", "MEAN"), ("count", "COUNT"), ("stddev", "STDDEV"), ("median", "MEDIAN"), ("semean", "SEMEAN"), ("sum", "SUM"),
                ("min", "MIN"), ("max", "MAX"), ("range", "RANGE"), ("variance", "VARIANCE"), ("kurt", "KURT"), ("skew", "SKEW"));
            return Join($"MEANS TABLES={v.VarText("dep")}{by}", Sub($"CELLS={(cells == "" ? "MEAN COUNT STDDEV" : cells)}"));
        });

        yield return new DialogDef(Cmd.AnalyzeOneSampleT, "One-Sample T Test", "Bir-Örnek T Testi",
        [
            new VarBox("vars", "Test Variable(s)", "Test Değişken(ler)i", NumericOnly: true, Min: 1),
            new Field("testval", "Test Value", "Test Değeri", "0", Width: 70),
            CiOptions(),
        ], v => Join("T-TEST", Sub($"TESTVAL={Num(v.S("testval"), "0")}"), Sub($"MISSING={v.S("miss")}"), Sub($"VARIABLES={v.VarText("vars")}"), Sub($"CRITERIA=CI({Fraction(v.S("ci"))})")));

        yield return new DialogDef(Cmd.AnalyzeIndependentT, "Independent-Samples T Test", "Bağımsız-Örnekler T Testi",
        [
            new VarBox("vars", "Test Variable(s)", "Test Değişken(ler)i", NumericOnly: true, Min: 1),
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, Min: 1),
            DefineGroups(),
            CiOptions(),
        ], v => Join($"T-TEST GROUPS={v.Var("group")}({v.Lit(v.Var("group"), v.S("g1"))} {v.Lit(v.Var("group"), v.S("g2"))})",
            Sub($"MISSING={v.S("miss")}"), Sub($"VARIABLES={v.VarText("vars")}"), Sub($"CRITERIA=CI({Fraction(v.S("ci"))})")))
        { Validate = GroupError };

        yield return new DialogDef(Cmd.AnalyzePairedT, "Paired-Samples T Test", "Eşleştirilmiş-Örnekler T Testi",
        [
            new VarBox("v1", "Paired Variables: Variable1", "Eşleştirilmiş Değişkenler: Değişken1", NumericOnly: true, Min: 1),
            new VarBox("v2", "Paired Variables: Variable2", "Eşleştirilmiş Değişkenler: Değişken2", NumericOnly: true, Min: 1),
            new Note("Pair n is Variable1[n] with Variable2[n].", "n. çift, Değişken1[n] ile Değişken2[n]'dir."),
            CiOptions(),
        ], v => Join($"T-TEST PAIRS={v.VarText("v1")} WITH {v.VarText("v2")} (PAIRED)", Sub($"CRITERIA=CI({Fraction(v.S("ci"))})"), Sub($"MISSING={v.S("miss")}")))
        { Validate = PairError };

        yield return new DialogDef(Cmd.AnalyzeOneWayAnova, "One-Way ANOVA", "Tek Yönlü ANOVA",
        [
            new VarBox("dep", "Dependent List", "Bağımlı Liste", NumericOnly: true, Min: 1),
            new VarBox("factor", "Factor", "Faktör", Multi: false, NumericOnly: true, Min: 1),
            new Sub("Post Hoc...", "Post Hoc...",
            [
                new Group("Equal Variances Assumed", "Eşit Varyanslar Varsayıldığında",
                [
                    new Check("lsd", "LSD", "LSD"), new Check("bonf", "Bonferroni", "Bonferroni"), new Check("sidak", "Sidak", "Sidak"),
                    new Check("scheffe", "Scheffe", "Scheffe"), new Check("tukey", "Tukey", "Tukey"),
                ], true),
                new Group("Equal Variances Not Assumed", "Eşit Varyanslar Varsayılmadığında", [new Check("gh", "Games-Howell", "Games-Howell")]),
                new Field("alpha", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 60),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Statistics", "İstatistikler",
                [
                    new Check("desc", "Descriptive", "Tanımlayıcı"), new Check("homog", "Homogeneity of variance test", "Varyans homojenliği testi"),
                    new Check("bf", "Brown-Forsythe", "Brown-Forsythe"), new Check("welch", "Welch", "Welch"),
                ]),
                new Check("plot", "Means plot", "Ortalamalar grafiği"),
                new Radio("miss", "Missing Values", "Eksik Değerler",
                    [new("ANALYSIS", "Exclude cases analysis by analysis", "Vakaları analiz bazında dışla"), new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla")], "ANALYSIS"),
            ]),
        ], v =>
        {
            string stats = Words(v, ("desc", "DESCRIPTIVES"), ("homog", "HOMOGENEITY"), ("bf", "BROWNFORSYTHE"), ("welch", "WELCH"));
            string post = Words(v, ("lsd", "LSD"), ("bonf", "BONFERRONI"), ("sidak", "SIDAK"), ("scheffe", "SCHEFFE"), ("tukey", "TUKEY"), ("gh", "GH"));
            return Join($"ONEWAY {v.VarText("dep")} BY {v.Var("factor")}",
                If(stats != "", Sub($"STATISTICS {stats}")),
                If(v.B("plot"), Sub("PLOT MEANS")),
                Sub($"MISSING {v.S("miss")}"),
                If(post != "", Sub($"POSTHOC={post} ALPHA({Num(v.S("alpha"), "0.05")})")));
        });

        // ================= Analyze > General Linear Model =================
        yield return new DialogDef(Cmd.AnalyzeUnivariate, "Univariate", "Tek Değişkenli",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("fixed", "Fixed Factor(s)", "Sabit Faktör(ler)", NumericOnly: true, Min: 1),
            new VarBox("cov", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Sub("Model...", "Model...",
            [
                new Radio("model", "Specify Model", "Modeli Belirt",
                    [new("FULL", "Full factorial", "Tam faktöriyel"), new("MAIN", "Main effects only", "Yalnızca ana etkiler")], "FULL"),
                new Radio("ss", "Sum of squares", "Kareler toplamı", [new("3", "Type III", "Tip III"), new("1", "Type I", "Tip I")], "3"),
            ]),
            new Sub("Plots...", "Grafikler...",
            [
                new Check("profile", "Profile plot of the first factor", "İlk faktörün profil grafiği"),
            ]),
            new Sub("Post Hoc...", "Post Hoc...",
            [
                new Note("Post hoc tests are run for every fixed factor with three or more levels.", "Post hoc testleri üç veya daha fazla düzeyi olan her sabit faktör için yapılır."),
                new Group("Equal Variances Assumed", "Eşit Varyanslar Varsayıldığında",
                [
                    new Check("lsd", "LSD", "LSD"), new Check("bonf", "Bonferroni", "Bonferroni"), new Check("sidak", "Sidak", "Sidak"),
                    new Check("scheffe", "Scheffe", "Scheffe"), new Check("tukey", "Tukey", "Tukey"),
                ], true),
                new Group("Equal Variances Not Assumed", "Eşit Varyanslar Varsayılmadığında", [new Check("gh", "Games-Howell", "Games-Howell")]),
            ]),
            new Sub("EM Means...", "TM Ortalamaları...",
            [
                new Check("emoverall", "Display means for (OVERALL)", "(OVERALL) için ortalamaları göster"),
                new Check("emfactors", "Display means for each factor", "Her faktör için ortalamaları göster"),
                new Check("eminter", "Display means for factor interactions", "Faktör etkileşimleri için ortalamaları göster"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Display", "Görüntüle",
                [
                    new Check("desc", "Descriptive statistics", "Tanımlayıcı istatistikler"), new Check("etasq", "Estimates of effect size", "Etki büyüklüğü tahminleri"),
                    new Check("param", "Parameter estimates", "Parametre tahminleri"), new Check("homog", "Homogeneity tests", "Homojenlik testleri"),
                ], true),
                new Field("alpha", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 60),
            ]),
        ], v =>
        {
            var factors = v.Vars("fixed");
            string cov = v.VarText("cov");
            string print = Words(v, ("desc", "DESCRIPTIVE"), ("etasq", "ETASQ"), ("homog", "HOMOGENEITY"), ("param", "PARAMETER"));
            string post = Words(v, ("lsd", "LSD"), ("bonf", "BONFERRONI"), ("sidak", "SIDAK"), ("scheffe", "SCHEFFE"), ("tukey", "TUKEY"), ("gh", "GH"));
            var design = new List<string>();
            if (cov != "") design.AddRange(v.Vars("cov"));
            if (v.S("model") == "MAIN") design.AddRange(factors);
            else
                // All non-empty subsets of the factors, by size: A B A*B ...
                for (int size = 1; size <= factors.Count; size++)
                    foreach (int mask in Enumerable.Range(1, (1 << factors.Count) - 1).Where(m => System.Numerics.BitOperations.PopCount((uint)m) == size))
                        design.Add(string.Join("*", factors.Where((_, i) => (mask & (1 << i)) != 0)));
            var lines = new List<string?> { $"UNIANOVA {v.Var("dep")} BY {string.Join(" ", factors)}" + (cov != "" ? $" WITH {cov}" : ""), Sub($"METHOD=SSTYPE({v.S("ss")})"), Sub("INTERCEPT=INCLUDE") };
            if (post != "") lines.Add(Sub($"POSTHOC={string.Join(" ", factors)}({post})"));
            if (v.B("profile") && factors.Count > 0) lines.Add(Sub($"PLOT=PROFILE({factors[0]})"));
            if (v.B("emoverall")) lines.Add(Sub("EMMEANS=TABLES(OVERALL)" + (cov != "" ? $" WITH({string.Join(" ", v.Vars("cov").Select(c => c + "=MEAN"))})" : "")));
            if (v.B("emfactors")) lines.AddRange(factors.Select(f => Sub($"EMMEANS=TABLES({f})" + (cov != "" ? $" WITH({string.Join(" ", v.Vars("cov").Select(c => c + "=MEAN"))})" : ""))));
            if (v.B("eminter") && v.S("model") != "MAIN")
                lines.AddRange(design.Where(d => d.Contains('*')).Select(d => Sub($"EMMEANS=TABLES({d})" + (cov != "" ? $" WITH({string.Join(" ", v.Vars("cov").Select(c => c + "=MEAN"))})" : ""))));
            if (print != "") lines.Add(Sub($"PRINT={print}"));
            lines.Add(Sub($"CRITERIA=ALPHA({Num(v.S("alpha"), "0.05")})"));
            lines.Add(Sub($"DESIGN={string.Join(" ", design)}"));
            return Join([.. lines]);
        });

        // ================= Analyze > Correlate =================
        yield return new DialogDef(Cmd.AnalyzeBivariate, "Bivariate Correlations", "İki Değişkenli Korelasyonlar",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 2),
            new Group("Correlation Coefficients", "Korelasyon Katsayıları",
                [new Check("pearson", "Pearson", "Pearson", true), new Check("kendall", "Kendall's tau-b", "Kendall tau-b"), new Check("spearman", "Spearman", "Spearman")], true),
            new Radio("tail", "Test of Significance", "Anlamlılık Testi", Tails, "TWOTAIL"),
            new Check("flag", "Flag significant correlations", "Anlamlı korelasyonları işaretle", true),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("desc", "Means and standard deviations", "Ortalamalar ve standart sapmalar"),
                new Radio("miss", "Missing Values", "Eksik Değerler",
                    [new("PAIRWISE", "Exclude cases pairwise", "Vakaları çift bazında dışla"), new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla")], "PAIRWISE"),
            ]),
        ], v =>
        {
            string sig = v.B("flag") ? "NOSIG" : "SIG";
            var parts = new List<string>();
            if (v.B("pearson"))
                parts.Add(Join("CORRELATIONS", Sub($"VARIABLES={v.VarText("vars")}"), Sub($"PRINT={v.S("tail")} {sig}"),
                    If(v.B("desc"), Sub("STATISTICS DESCRIPTIVES")), Sub($"MISSING={v.S("miss")}")));
            if (v.B("kendall") || v.B("spearman"))
            {
                string which = v.B("kendall") && v.B("spearman") ? "BOTH" : v.B("kendall") ? "KENDALL" : "SPEARMAN";
                parts.Add(Join("NONPAR CORR", Sub($"VARIABLES={v.VarText("vars")}"), Sub($"PRINT={which} {v.S("tail")} {sig}"), Sub($"MISSING={v.S("miss")}")));
            }
            return string.Join("\n", parts);
        })
        { Validate = v => v.B("pearson") || v.B("kendall") || v.B("spearman") ? null : Loc.T("Select at least one correlation coefficient.", "En az bir korelasyon katsayısı seçin.") };

        yield return new DialogDef(Cmd.AnalyzePartialCorr, "Partial Correlations", "Kısmi Korelasyonlar",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 2),
            new VarBox("control", "Controlling for", "Kontrol edilen", NumericOnly: true, Min: 1),
            new Radio("tail", "Test of Significance", "Anlamlılık Testi", Tails, "TWOTAIL"),
            new Check("actual", "Display actual significance level", "Gerçek anlamlılık düzeyini görüntüle", true),
        ], v => Join("PARTIAL CORR", Sub($"VARIABLES={v.VarText("vars")} BY {v.VarText("control")}"),
            Sub($"SIGNIFICANCE={v.S("tail")}"), Sub("MISSING=LISTWISE")));

        // ================= Analyze > Regression =================
        yield return new DialogDef(Cmd.AnalyzeLinear, "Linear Regression", "Doğrusal Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("ind", "Independent(s)", "Bağımsız(lar)", NumericOnly: true, Min: 1),
            new Radio("method", "Method", "Yöntem",
            [
                new("ENTER", "Enter", "Gir"), new("STEPWISE", "Stepwise", "Adımsal"), new("REMOVE", "Remove", "Kaldır"),
                new("BACKWARD", "Backward", "Geriye doğru"), new("FORWARD", "Forward", "İleriye doğru"),
            ], "ENTER"),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Regression Coefficients", "Regresyon Katsayıları", [new Check("coeff", "Estimates", "Tahminler", true), new Check("ci", "Confidence intervals", "Güven aralıkları")]),
                new Check("fit", "Model fit", "Model uyumu", true),
                new Check("change", "R squared change", "R kare değişimi"),
                new Check("desc", "Descriptives", "Tanımlayıcılar"),
                new Check("collin", "Collinearity diagnostics", "Eşdoğrusallık tanılamaları"),
                new Group("Residuals", "Artıklar", [new Check("durbin", "Durbin-Watson", "Durbin-Watson")]),
            ]),
            new Sub("Plots...", "Grafikler...",
            [
                new Check("scatter", "Scatterplot *ZRESID by *ZPRED", "Saçılım *ZRESID - *ZPRED"),
                new Group("Standardized Residual Plots", "Standartlaştırılmış Artık Grafikleri",
                    [new Check("hist", "Histogram", "Histogram"), new Check("normprob", "Normal probability plot", "Normal olasılık grafiği")]),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Group("Predicted Values", "Tahmin Edilen Değerler", [new Check("pred", "Unstandardized", "Standartlaştırılmamış"), new Check("zpred", "Standardized", "Standartlaştırılmış")]),
                new Group("Residuals", "Artıklar", [new Check("resid", "Unstandardized", "Standartlaştırılmamış"), new Check("zresid", "Standardized", "Standartlaştırılmış")]),
                new Group("Distances", "Uzaklıklar", [new Check("cook", "Cook's", "Cook")]),
            ]),
        ], v =>
        {
            var stats = new List<string>();
            if (v.B("coeff")) stats.Add("COEFF OUTS");
            if (v.B("ci")) stats.Add("CI(95)");
            if (v.B("fit")) stats.Add("R ANOVA");
            if (v.B("collin")) stats.Add("COLLIN TOL");
            if (v.B("change")) stats.Add("CHANGE");
            var resid = new List<string>();
            if (v.B("durbin")) resid.Add("DURBIN");
            if (v.B("hist")) resid.Add("HISTOGRAM(ZRESID)");
            if (v.B("normprob")) resid.Add("NORMPROB(ZRESID)");
            string save = Words(v, ("pred", "PRED"), ("zpred", "ZPRED"), ("resid", "RESID"), ("zresid", "ZRESID"), ("cook", "COOK"));
            return Join("REGRESSION",
                If(v.B("desc"), Sub("DESCRIPTIVES MEAN STDDEV CORR SIG N")),
                Sub("MISSING LISTWISE"),
                Sub($"STATISTICS {string.Join(" ", stats)}"),
                Sub("CRITERIA=PIN(.05) POUT(.10)"),
                Sub("NOORIGIN"),
                Sub($"DEPENDENT {v.Var("dep")}"),
                Sub($"METHOD={v.S("method")} {v.VarText("ind")}"),
                If(v.B("scatter"), Sub("SCATTERPLOT=(*ZRESID ,*ZPRED)")),
                If(resid.Count > 0, Sub($"RESIDUALS {string.Join(" ", resid)}")),
                If(save != "", Sub($"SAVE {save}")));
        });

        yield return new DialogDef(Cmd.AnalyzeBinaryLogistic, "Logistic Regression", "Lojistik Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, Min: 1),
            new VarBox("cov", "Covariates", "Ortak Değişkenler", Min: 1),
            new VarBox("cat", "Categorical Covariates", "Kategorik Ortak Değişkenler"),
            new Note("Method: Enter", "Yöntem: Gir"),
            new Sub("Categorical...", "Kategorik...",
            [
                new Radio("ref", "Reference Category", "Referans Kategorisi", [new("LAST", "Last", "Son"), new("FIRST", "First", "İlk")], "LAST"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("hl", "Hosmer-Lemeshow goodness-of-fit", "Hosmer-Lemeshow uyum iyiliği"),
                new Check("ciexp", "CI for exp(B)", "exp(B) için GA"),
                new Field("cilevel", "CI level %", "GA düzeyi %", "95", Width: 50),
                new Field("cut", "Classification cutoff", "Sınıflandırma kesme değeri", "0.5", Width: 50),
                new Field("iter", "Maximum Iterations", "En Fazla Yineleme", "20", Width: 50),
            ]),
        ], v =>
        {
            var cats = v.Vars("cat").Where(c => !v.Vars("cov").Contains(c)).ToList();
            var all = v.Vars("cov").Concat(cats).ToList();
            var print = new List<string>();
            if (v.B("hl")) print.Add("GOODFIT");
            if (v.B("ciexp")) print.Add($"CI({Percent(v.S("cilevel"))})");
            return Join($"LOGISTIC REGRESSION VARIABLES {v.Var("dep")}",
                Sub($"METHOD=ENTER {string.Join(" ", all)}"),
                v.Vars("cat").Count > 0 ? Sub($"CATEGORICAL={v.VarText("cat")}") : null,
                v.Vars("cat").Count > 0 ? string.Join("\n", v.Vars("cat").Select(c => Sub($"CONTRAST ({c})=Indicator{(v.S("ref") == "FIRST" ? "(1)" : "")}"))) : null,
                If(print.Count > 0, Sub($"PRINT={string.Join(" ", print)}")),
                Sub($"CRITERIA=PIN(0.05) POUT(0.10) ITERATE({Num(v.S("iter"), "20")}) CUT({Num(v.S("cut"), "0.5")})"));
        });

        // ================= Analyze > Nonparametric Tests > Legacy Dialogs =================
        yield return new DialogDef(Cmd.AnalyzeNparChiSquare, "Chi-square Test", "Ki-kare Testi",
        [
            new VarBox("vars", "Test Variable List", "Test Değişkeni Listesi", NumericOnly: true, Min: 1),
            new Radio("exp", "Expected Values", "Beklenen Değerler", [new("EQUAL", "All categories equal", "Tüm kategoriler eşit"), new("VALUES", "Values", "Değerler")], "EQUAL"),
            new Field("expvals", "Values (in category order)", "Değerler (kategori sırasıyla)", "", Width: 160),
        ], v => Join("NPAR TESTS", Sub($"CHISQUARE={v.VarText("vars")}"),
            Sub(v.S("exp") == "VALUES" && v.S("expvals").Trim() != "" ? $"EXPECTED={string.Join(" ", v.S("expvals").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries))}" : "EXPECTED=EQUAL"),
            Sub("MISSING ANALYSIS")));

        yield return new DialogDef(Cmd.AnalyzeNparBinomial, "Binomial Test", "Binom Testi",
        [
            new VarBox("vars", "Test Variable List", "Test Değişkeni Listesi", NumericOnly: true, Min: 1),
            new Field("prop", "Test Proportion", "Test Oranı", "0.50", Width: 60),
        ], v => Join("NPAR TESTS", Sub($"BINOMIAL ({Num(v.S("prop"), "0.50")})={v.VarText("vars")}"), Sub("MISSING ANALYSIS")));

        yield return new DialogDef(Cmd.AnalyzeNparKS, "One-Sample Kolmogorov-Smirnov Test", "Bir-Örnek Kolmogorov-Smirnov Testi",
        [
            new VarBox("vars", "Test Variable List", "Test Değişkeni Listesi", NumericOnly: true, Min: 1),
            new Group("Test Distribution", "Test Dağılımı", [new Check("normal", "Normal", "Normal", true)]),
        ], v => Join("NPAR TESTS", Sub($"K-S(NORMAL)={v.VarText("vars")}"), Sub("MISSING ANALYSIS")));

        yield return new DialogDef(Cmd.AnalyzeNpar2Ind, "Two-Independent-Samples Tests", "İki Bağımsız Örnek Testleri",
        [
            new VarBox("vars", "Test Variable List", "Test Değişkeni Listesi", NumericOnly: true, Min: 1),
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, NumericOnly: true, Min: 1),
            new Group("Test Type", "Test Türü", [new Check("mw", "Mann-Whitney U", "Mann-Whitney U", true)]),
            DefineGroups(),
        ], v => Join("NPAR TESTS", Sub($"M-W= {v.VarText("vars")} BY {v.Var("group")}({Num(v.S("g1"), "1")} {Num(v.S("g2"), "2")})"), Sub("MISSING ANALYSIS")))
        { Validate = GroupError };

        yield return new DialogDef(Cmd.AnalyzeNparKInd, "Tests for Several Independent Samples", "Birkaç Bağımsız Örnek Testleri",
        [
            new VarBox("vars", "Test Variable List", "Test Değişkeni Listesi", NumericOnly: true, Min: 1),
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, NumericOnly: true, Min: 1),
            new Group("Test Type", "Test Türü", [new Check("kw", "Kruskal-Wallis H", "Kruskal-Wallis H", true)]),
            DefineGroups(range: true),
        ], v => Join("NPAR TESTS", Sub($"K-W={v.VarText("vars")} BY {v.Var("group")}({Num(v.S("g1"), "1")} {Num(v.S("g2"), "1")})"), Sub("MISSING ANALYSIS")))
        { Validate = GroupError };

        yield return new DialogDef(Cmd.AnalyzeNpar2Rel, "Two-Related-Samples Tests", "İki İlgili Örnek Testleri",
        [
            new VarBox("v1", "Test Pairs: Variable1", "Test Çiftleri: Değişken1", NumericOnly: true, Min: 1),
            new VarBox("v2", "Test Pairs: Variable2", "Test Çiftleri: Değişken2", NumericOnly: true, Min: 1),
            new Group("Test Type", "Test Türü", [new Check("wilcoxon", "Wilcoxon", "Wilcoxon", true), new Check("sign", "Sign", "İşaret")], true),
        ], v =>
        {
            string pairs = $"{v.VarText("v1")} WITH {v.VarText("v2")} (PAIRED)";
            return Join("NPAR TESTS", If(v.B("wilcoxon"), Sub($"WILCOXON={pairs}")), If(v.B("sign"), Sub($"SIGN={pairs}")), Sub("MISSING ANALYSIS"));
        })
        { Validate = v => PairError(v) ?? (v.B("wilcoxon") || v.B("sign") ? null : Loc.T("Select a test type.", "Bir test türü seçin.")) };

        yield return new DialogDef(Cmd.AnalyzeNparKRel, "Tests for Several Related Samples", "Birkaç İlgili Örnek Testleri",
        [
            new VarBox("vars", "Test Variables", "Test Değişkenleri", NumericOnly: true, Min: 2),
            new Group("Test Type", "Test Türü", [new Check("friedman", "Friedman", "Friedman", true)]),
        ], v => Join("NPAR TESTS", Sub($"FRIEDMAN={v.VarText("vars")}"), Sub("MISSING LISTWISE")));

        // ================= Analyze > Dimension Reduction =================
        yield return new DialogDef(Cmd.AnalyzeFactor, "Factor Analysis", "Faktör Analizi",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 2),
            new Sub("Descriptives...", "Tanımlayıcılar...",
            [
                new Group("Statistics", "İstatistikler",
                    [new Check("univ", "Univariate descriptives", "Tek değişkenli tanımlayıcılar"), new Check("initial", "Initial solution", "Başlangıç çözümü", true)]),
                new Group("Correlation Matrix", "Korelasyon Matrisi",
                [
                    new Check("corr", "Coefficients", "Katsayılar"), new Check("sig", "Significance levels", "Anlamlılık düzeyleri"),
                    new Check("det", "Determinant", "Determinant"), new Check("kmo", "KMO and Bartlett's test of sphericity", "KMO ve Bartlett küresellik testi"),
                ]),
            ]),
            new Sub("Extraction...", "Çıkarma...",
            [
                new Radio("method", "Method", "Yöntem", [new("PC", "Principal components", "Temel bileşenler"), new("PAF", "Principal axis factoring", "Temel eksen faktörleme")], "PC"),
                new Group("Display", "Görüntüle",
                    [new Check("unrot", "Unrotated factor solution", "Döndürülmemiş faktör çözümü", true), new Check("scree", "Scree plot", "Yamaç grafiği")]),
                new Radio("extract", "Extract", "Çıkar",
                    [new("EIGEN", "Based on Eigenvalue (eigenvalues greater than the value below)", "Özdeğere göre (aşağıdaki değerden büyük özdeğerler)"), new("FIXED", "Fixed number of factors", "Sabit faktör sayısı")], "EIGEN"),
                new Field("mineigen", "Eigenvalues greater than", "Şundan büyük özdeğerler", "1", Width: 60),
                new Field("nfactors", "Factors to extract", "Çıkarılacak faktör sayısı", "2", Width: 60),
                new Field("extiter", "Maximum Iterations for Convergence", "Yakınsama için en fazla yineleme", "25", Width: 60),
            ]),
            new Sub("Rotation...", "Döndürme...",
            [
                new Radio("rot", "Method", "Yöntem",
                    [new("NOROTATE", "None", "Hiçbiri"), new("VARIMAX", "Varimax", "Varimax"), new("QUARTIMAX", "Quartimax", "Quartimax"), new("EQUAMAX", "Equamax", "Equamax")], "NOROTATE"),
                new Field("rotiter", "Maximum Iterations for Convergence", "Yakınsama için en fazla yineleme", "25", Width: 60),
            ]),
            new Sub("Scores...", "Puanlar...",
            [
                new Check("save", "Save as variables (Regression)", "Değişken olarak kaydet (Regresyon)"),
                new Check("fscore", "Display factor score coefficient matrix", "Faktör puanı katsayı matrisini göster"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Radio("miss", "Missing Values", "Eksik Değerler",
                    [new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla"), new("MEANSUB", "Replace with mean", "Ortalama ile değiştir")], "LISTWISE"),
                new Group("Coefficient Display Format", "Katsayı Görüntüleme Biçimi",
                    [new Check("sort", "Sorted by size", "Büyüklüğe göre sıralı"), new Check("blank", "Suppress small coefficients", "Küçük katsayıları gizle")]),
                new Field("blankval", "Absolute value below", "Şu mutlak değerin altında", ".10", Width: 60),
            ]),
        ], v =>
        {
            string vars = v.VarText("vars");
            bool rotate = v.S("rot") != "NOROTATE";
            string print = Words(v, ("univ", "UNIVARIATE"), ("initial", "INITIAL"), ("corr", "CORRELATION"), ("sig", "SIG"), ("det", "DET"), ("kmo", "KMO"), ("unrot", "EXTRACTION"));
            if (rotate) print += " ROTATION";
            if (v.B("fscore")) print += " FSCORE";
            print = print.Trim();
            string format = string.Join(" ", new[] { v.B("sort") ? "SORT" : null, v.B("blank") ? $"BLANK({Num(v.S("blankval"), ".10")})" : null }.Where(x => x != null));
            string criteria = v.S("extract") == "FIXED" ? $"FACTORS({Num(v.S("nfactors"), "2")})" : $"MINEIGEN({Num(v.S("mineigen"), "1")})";
            return Join("FACTOR",
                Sub($"VARIABLES {vars}"),
                Sub($"MISSING {v.S("miss")}"),
                Sub($"ANALYSIS {vars}"),
                Sub($"PRINT {(print == "" ? "DEFAULT" : print)}"),
                If(format != "", Sub($"FORMAT {format}")),
                If(v.B("scree"), Sub("PLOT EIGEN")),
                Sub($"CRITERIA {criteria} ITERATE({Num(v.S("extiter"), "25")})"),
                Sub($"EXTRACTION {v.S("method")}"),
                If(rotate, Sub($"CRITERIA ITERATE({Num(v.S("rotiter"), "25")})")),
                Sub($"ROTATION {v.S("rot")}"),
                If(v.B("save"), Sub("SAVE REG(ALL)")),
                Sub("METHOD=CORRELATION"));
        });

        // ================= Analyze > Scale =================
        yield return new DialogDef(Cmd.AnalyzeReliability, "Reliability Analysis", "Güvenilirlik Analizi",
        [
            new VarBox("items", "Items", "Maddeler", NumericOnly: true, Min: 2),
            new Note("Model: Alpha", "Model: Alfa"),
            new Field("scale", "Scale label", "Ölçek etiketi", "", Width: 200),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Descriptives for", "Tanımlayıcılar", [new Check("item", "Item", "Madde"), new Check("scaleS", "Scale", "Ölçek"), new Check("deleted", "Scale if item deleted", "Madde silinirse ölçek")]),
            ]),
        ], v =>
        {
            var stats = new List<string>();
            if (v.B("item")) stats.Add("DESCRIPTIVE");
            if (v.B("scaleS")) stats.Add("SCALE");
            string label = v.S("scale").Trim() == "" ? "ALL VARIABLES" : v.S("scale").Trim();
            return Join("RELIABILITY", Sub($"VARIABLES={v.VarText("items")}"), Sub($"SCALE({Quote(label)}) ALL"), Sub("MODEL=ALPHA"),
                If(stats.Count > 0, Sub($"STATISTICS={string.Join(" ", stats)}")), If(v.B("deleted"), Sub("SUMMARY=TOTAL")));
        });

        // ================= Graphs > Legacy Dialogs =================
        foreach (var (cmd, en, tr, kw) in new[] { (Cmd.GraphsBar, "Simple Bar", "Basit Çubuk", "BAR(SIMPLE)"), (Cmd.GraphsLine, "Simple Line", "Basit Çizgi", "LINE(SIMPLE)") })
            yield return new DialogDef(cmd, $"Define {en}: Summaries for groups of cases", $"{tr} Tanımla: Vaka gruplarının özetleri",
            [
                new VarBox("cat", "Category Axis", "Kategori Ekseni", Multi: false, Min: 1),
                new VarBox("var", "Variable (Other statistic)", "Değişken (Diğer istatistik)", Multi: false, NumericOnly: true),
                new Radio("rep", en.EndsWith("Bar") ? "Bars Represent" : "Line Represents", en.EndsWith("Bar") ? "Çubuklar Neyi Gösterir" : "Çizgi Neyi Gösterir",
                    [new("COUNT", "N of cases", "Vaka sayısı"), new("PCT", "% of cases", "Vakaların %'si"), new("MEAN", "Other statistic (mean)", "Diğer istatistik (ortalama)")], "COUNT"),
            ], v => Join($"GRAPH", Sub($"{kw}={(v.S("rep") == "MEAN" ? $"MEAN({v.Var("var")})" : v.S("rep"))} BY {v.Var("cat")}")))
            { Validate = v => v.S("rep") == "MEAN" && v.Var("var") == null ? Loc.T("Select a variable for the statistic.", "İstatistik için bir değişken seçin.") : null };

        yield return new DialogDef(Cmd.GraphsPie, "Define Pie: Summaries for groups of cases", "Pasta Tanımla: Vaka gruplarının özetleri",
        [
            new VarBox("cat", "Define Slices by", "Dilimleri Tanımla", Multi: false, Min: 1),
            new VarBox("var", "Variable (Sum)", "Değişken (Toplam)", Multi: false, NumericOnly: true),
            new Radio("rep", "Slices Represent", "Dilimler Neyi Gösterir", [new("COUNT", "N of cases", "Vaka sayısı"), new("PCT", "% of cases", "Vakaların %'si"), new("SUM", "Sum of variable", "Değişkenin toplamı")], "COUNT"),
        ], v => Join("GRAPH", Sub($"PIE={(v.S("rep") == "SUM" ? $"SUM({v.Var("var")})" : v.S("rep"))} BY {v.Var("cat")}")))
        { Validate = v => v.S("rep") == "SUM" && v.Var("var") == null ? Loc.T("Select a variable to sum.", "Toplanacak bir değişken seçin.") : null };

        yield return new DialogDef(Cmd.GraphsHistogram, "Histogram", "Histogram",
        [
            new VarBox("var", "Variable", "Değişken", Multi: false, NumericOnly: true, Min: 1),
            new Check("normal", "Display normal curve", "Normal eğriyi görüntüle"),
        ], v => Join("GRAPH", Sub($"HISTOGRAM{(v.B("normal") ? "(NORMAL)" : "")}={v.Var("var")}")));

        yield return new DialogDef(Cmd.GraphsScatter, "Simple Scatterplot", "Basit Saçılım Grafiği",
        [
            new VarBox("y", "Y Axis", "Y Ekseni", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("x", "X Axis", "X Ekseni", Multi: false, NumericOnly: true, Min: 1),
        ], v => Join("GRAPH", Sub($"SCATTERPLOT(BIVAR)={v.Var("x")} WITH {v.Var("y")}"), Sub("MISSING=LISTWISE")));

        yield return new DialogDef(Cmd.GraphsBoxplot, "Define Simple Boxplot: Summaries for Groups of Cases", "Basit Kutu Grafiği Tanımla: Vaka Gruplarının Özetleri",
        [
            new VarBox("var", "Variable", "Değişken", NumericOnly: true, Min: 1),
            new VarBox("cat", "Category Axis", "Kategori Ekseni", Multi: false),
        ], v => Join($"EXAMINE VARIABLES={v.VarText("var")}{(v.Var("cat") is { } c ? " BY " + c : "")}", Sub("PLOT=BOXPLOT"), Sub("STATISTICS=NONE"), Sub("NOTOTAL")));

        // ================= Data =================
        yield return new DialogDef(Cmd.DataSortCases, "Sort Cases", "Vakaları Sırala",
        [
            new VarBox("vars", "Sort by", "Sıralama ölçütü", Min: 1),
            new Radio("order", "Sort Order", "Sıralama Düzeni", [new("A", "Ascending", "Artan"), new("D", "Descending", "Azalan")], "A"),
        ], v => Join("SORT CASES BY " + string.Join(" ", v.Vars("vars").Select(n => $"{n}({v.S("order")})"))));

        yield return new DialogDef(Cmd.DataSplitFile, "Split File", "Dosyayı Böl",
        [
            new Radio("mode", "", "", [new("OFF", "Analyze all cases, do not create groups", "Tüm vakaları analiz et, grup oluşturma"),
                new("LAYERED", "Compare groups", "Grupları karşılaştır"), new("SEPARATE", "Organize output by groups", "Çıktıyı gruplara göre düzenle")], "OFF"),
            new VarBox("vars", "Groups Based on", "Gruplar Şuna Göre"),
        ], v => v.S("mode") == "OFF" || v.Vars("vars").Count == 0
            ? "SPLIT FILE OFF."
            : $"SORT CASES BY {v.VarText("vars")}.\nSPLIT FILE {v.S("mode")} BY {v.VarText("vars")}.");

        yield return new DialogDef(Cmd.DataSelectCases, "Select Cases", "Vakaları Seç",
        [
            new Radio("mode", "Select", "Seç", [new("ALL", "All cases", "Tüm vakalar"), new("IF", "If condition is satisfied", "Koşul sağlanıyorsa")], "ALL"),
            new Field("cond", "Condition", "Koşul", "", MultiLine: true, AcceptsVars: true, Formula: true),
            new Radio("output", "Output", "Çıktı", [new("FILTER", "Filter out unselected cases", "Seçilmeyen vakaları filtrele"), new("DELETE", "Delete unselected cases", "Seçilmeyen vakaları sil")], "FILTER"),
        ], v =>
        {
            string cond = v.S("cond").Trim().TrimEnd('.');
            if (v.S("mode") == "ALL" || cond == "") return "FILTER OFF.\nUSE ALL.\nEXECUTE.";
            if (v.S("output") == "DELETE") return $"SELECT IF ({cond}).\nEXECUTE.";
            return string.Join("\n",
                "USE ALL.",
                $"COMPUTE filter_$=({cond}).",
                $"VARIABLE LABELS filter_$ {Quote(cond + " (FILTER)")}.",
                "VALUE LABELS filter_$ 0 'Not Selected' 1 'Selected'.",
                "FORMATS filter_$ (f1.0).",
                "FILTER BY filter_$.",
                "EXECUTE.");
        })
        { Width = 860 };

        yield return new DialogDef(Cmd.DataWeightCases, "Weight Cases", "Vakaları Ağırlıklandır",
        [
            new Radio("mode", "", "", [new("OFF", "Do not weight cases", "Vakaları ağırlıklandırma"), new("ON", "Weight cases by", "Vakaları şuna göre ağırlıklandır")], "OFF"),
            new VarBox("var", "Frequency Variable", "Frekans Değişkeni", Multi: false, NumericOnly: true),
        ], v => v.S("mode") == "ON" && v.Var("var") is { } w ? $"WEIGHT BY {w}." : "WEIGHT OFF.");

        // ================= Transform =================
        yield return new DialogDef(Cmd.TransformCompute, "Compute Variable", "Değişken Hesapla",
        [
            new Field("target", "Target Variable", "Hedef Değişken", "", Required: true, Width: 160),
            new Field("label", "Label", "Etiket", "", Width: 220),
            new Field("expr", "Numeric Expression", "Sayısal İfade", "", Required: true, MultiLine: true, AcceptsVars: true, Formula: true),
            new Field("cond", "If (optional case selection condition)", "Eğer (isteğe bağlı vaka seçim koşulu)", "", MultiLine: true, AcceptsVars: true),
            new Note("Double-click a variable to insert it into the expression.", "Bir değişkeni ifadeye eklemek için çift tıklayın."),
        ], v =>
        {
            string t = v.S("target").Trim(), e = v.S("expr").Trim().TrimEnd('.'), c = v.S("cond").Trim().TrimEnd('.');
            return string.Join("\n", new[]
            {
                c == "" ? $"COMPUTE {t}={e}." : $"IF ({c}) {t}={e}.",
                v.S("label").Trim() != "" ? $"VARIABLE LABELS  {t} {Quote(v.S("label").Trim())}." : null,
                "EXECUTE.",
            }.Where(x => x != null));
        })
        { Width = 860 };

        yield return new DialogDef(Cmd.TransformRecodeSame, "Recode into Same Variables", "Aynı Değişkenlere Yeniden Kodla",
        [
            new VarBox("vars", "Variables", "Değişkenler", Min: 1),
            new Field("map", "Old and New Values", "Eski ve Yeni Değerler", "", Required: true, Width: 280),
            new Note("Example: (1=0) (2 thru 5=1) (MISSING=SYSMIS) (ELSE=COPY)", "Örnek: (1=0) (2 thru 5=1) (MISSING=SYSMIS) (ELSE=COPY)"),
        ], v => $"RECODE {v.VarText("vars")} {v.S("map").Trim()}.\nEXECUTE.");

        yield return new DialogDef(Cmd.TransformRecodeDifferent, "Recode into Different Variables", "Farklı Değişkenlere Yeniden Kodla",
        [
            new VarBox("var", "Input Variable", "Girdi Değişkeni", Multi: false, Min: 1),
            new Field("name", "Output Variable Name", "Çıktı Değişkeni Adı", "", Required: true, Width: 160),
            new Field("label", "Label", "Etiket", "", Width: 220),
            new Field("map", "Old and New Values", "Eski ve Yeni Değerler", "", Required: true, Width: 280),
            new Note("Example: (1 thru 3=1) (4 thru 6=2) (ELSE=SYSMIS)", "Örnek: (1 thru 3=1) (4 thru 6=2) (ELSE=SYSMIS)"),
        ], v => string.Join("\n", new[]
        {
            $"RECODE {v.Var("var")} {v.S("map").Trim()} INTO {v.S("name").Trim()}.",
            v.S("label").Trim() != "" ? $"VARIABLE LABELS  {v.S("name").Trim()} {Quote(v.S("label").Trim())}." : null,
            "EXECUTE.",
        }.Where(x => x != null)));

        yield return new DialogDef(Cmd.TransformCount, "Count Occurrences of Values within Cases", "Vakalardaki Değerlerin Tekrarını Say",
        [
            new Field("target", "Target Variable", "Hedef Değişken", "", Required: true, Width: 160),
            new Field("label", "Target Label", "Hedef Etiketi", "", Width: 220),
            new VarBox("vars", "Variables", "Değişkenler", Min: 1),
            new Field("values", "Values to count", "Sayılacak değerler", "", Required: true, Width: 200),
            new Note("Example: 1 2 3   or   1 THRU 5   or   MISSING", "Örnek: 1 2 3   veya   1 THRU 5   veya   MISSING"),
        ], v => string.Join("\n", new[]
        {
            $"COUNT {v.S("target").Trim()}={v.VarText("vars")}({v.S("values").Trim()}).",
            v.S("label").Trim() != "" ? $"VARIABLE LABELS  {v.S("target").Trim()} {Quote(v.S("label").Trim())}." : null,
            "EXECUTE.",
        }.Where(x => x != null)));

        yield return new DialogDef(Cmd.TransformAutoRecode, "Automatic Recode", "Otomatik Yeniden Kodla",
        [
            new VarBox("var", "Variable", "Değişken", Multi: false, Min: 1),
            new Field("name", "New Name", "Yeni Ad", "", Required: true, Width: 160),
            new Radio("order", "Recode Starting from", "Yeniden Kodlamaya Başla", [new("A", "Lowest value", "En küçük değer"), new("D", "Highest value", "En büyük değer")], "A"),
        ], v => Join($"AUTORECODE VARIABLES={v.Var("var")}", Sub($"INTO {v.S("name").Trim()}"), If(v.S("order") == "D", Sub("DESCENDING")), Sub("PRINT")));

        foreach (var d in DataManagementDialogs()) yield return d;
        foreach (var d in ClassifyAndCurveDialogs()) yield return d;
        foreach (var d in ModelDialogs()) yield return d;
        foreach (var d in PowerAndSeriesDialogs()) yield return d;
        foreach (var d in PowerProportionDialogs()) yield return d;
        foreach (var d in GenlinAndDateDialogs()) yield return d;
        foreach (var d in ProportionsAndMvaDialogs()) yield return d;
        foreach (var d in LoglinearAndCubesDialogs()) yield return d;
        foreach (var d in NptestsAndVarcompDialogs()) yield return d;
        foreach (var d in FileUtilityDialogs()) yield return d;
        foreach (var d in ForecastDialogs()) yield return d;
        foreach (var d in TreeClusterDialogs()) yield return d;
        foreach (var d in BayesRocDialogs()) yield return d;
        foreach (var d in MlImputationDialogs()) yield return d;
        foreach (var d in NeuralNetworkDialogs()) yield return d;
        foreach (var d in GlmmDialogs()) yield return d;
        foreach (var d in ComplexSamplesDialogs()) yield return d;
        foreach (var d in OptimalScalingDialogs()) yield return d;
        foreach (var d in CategoriesDialogs()) yield return d;
    }

    /// <summary>Data menu file operations, Rank Cases, Case Summaries and Multiple Response.</summary>
    private static IEnumerable<DialogDef> DataManagementDialogs()
    {
        // ================= Data > Aggregate =================
        yield return new DialogDef(Cmd.DataAggregate, "Aggregate Data", "Verileri Topla",
        [
            new VarBox("break", "Break Variable(s)", "Kesme Değişken(ler)i"),
            new VarBox("summ", "Summaries of Variable(s)", "Değişken Özetleri", NumericOnly: true),
            new Radio("func", "Function", "İşlev",
            [
                new("MEAN", "Mean", "Ortalama"), new("SUM", "Sum", "Toplam"), new("MEDIAN", "Median", "Ortanca"), new("SD", "Standard deviation", "Standart sapma"),
                new("MIN", "Minimum", "En küçük"), new("MAX", "Maximum", "En büyük"), new("FIRST", "First", "İlk"), new("LAST", "Last", "Son"),
            ], "MEAN"),
            new Check("count", "Number of cases", "Vaka sayısı"),
            new Field("countname", "Name", "Ad", "N_BREAK", Width: 140),
            new Radio("dest", "Save", "Kaydet",
            [
                new("ADD", "Add aggregated variables to active dataset", "Toplanmış değişkenleri etkin veri kümesine ekle"),
                new("REPLACE", "Replace active dataset with aggregated variables only", "Etkin veri kümesini yalnızca toplanmış değişkenlerle değiştir"),
            ], "ADD"),
            new Check("overwrite", "Replace existing variables with the same name", "Aynı adlı mevcut değişkenlerin yerine yaz"),
        ], v =>
        {
            string f = v.S("func");
            var lines = new List<string?>
            {
                "AGGREGATE",
                Sub("OUTFILE=*" + (v.S("dest") == "ADD" ? " MODE=ADDVARIABLES" + (v.B("overwrite") ? " OVERWRITE=YES" : "") : "")),
                Sub("BREAK=" + v.VarText("break")),
            };
            lines.AddRange(v.Vars("summ").Select(n => Sub($"{n}_{f.ToLowerInvariant()}={f}({n})")));
            if (v.B("count")) lines.Add(Sub($"{(v.S("countname").Trim() is { Length: > 0 } cn ? cn : "N_BREAK")}=N"));
            return Join([.. lines]);
        })
        {
            Width = 760,
            Validate = v => v.Vars("summ").Count == 0 && !v.B("count")
                ? Loc.T("Select variables to summarize or choose Number of cases.", "Özetlenecek değişkenleri seçin veya Vaka sayısı'nı işaretleyin.") : null,
        };

        // ================= Data > Merge Files =================
        yield return new DialogDef(Cmd.DataMergeAddCases, "Add Cases", "Vakalar Ekle",
        [
            new Field("file", "Data file to add (.sav, .csv, .xlsx)", "Eklenecek veri dosyası (.sav, .csv, .xlsx)", "", Required: true, Width: 380),
            new Field("source", "Indicate case source as variable (optional)", "Vaka kaynağını değişken olarak göster (isteğe bağlı)", "", Width: 160),
        ], v => Join("ADD FILES /FILE=*" + (v.S("source").Trim() is { Length: > 0 } src ? $" /IN={src}" : ""), Sub($"FILE={Quote(v.S("file").Trim())}.\nEXECUTE")));

        yield return new DialogDef(Cmd.DataMergeAddVariables, "Add Variables", "Değişken Ekle",
        [
            new Field("file", "Data file to add (.sav, .csv, .xlsx)", "Eklenecek veri dosyası (.sav, .csv, .xlsx)", "", Required: true, Width: 380),
            new VarBox("key", "Key Variables", "Anahtar Değişkenler"),
            new Radio("keytype", "Matching", "Eşleştirme",
            [
                new("FILE", "One-to-one merge based on key values", "Anahtar değerlere göre bire bir birleştirme"),
                new("TABLE", "Look up the other file (keyed table)", "Diğer dosyada ara (anahtarlı tablo)"),
            ], "FILE"),
        ], v =>
        {
            string file = Quote(v.S("file").Trim());
            if (v.Vars("key").Count == 0) return $"MATCH FILES /FILE=*\n  /FILE={file}.\nEXECUTE.";
            string keys = v.VarText("key");
            return $"SORT CASES BY {keys}.\nMATCH FILES /FILE=*\n  /{v.S("keytype")}={file}\n  /BY {keys}.\nEXECUTE.";
        })
        {
            Validate = v => v.S("keytype") == "TABLE" && v.Vars("key").Count == 0
                ? Loc.T("A keyed table needs key variables.", "Anahtarlı tablo için anahtar değişkenler gerekir.") : null,
        };

        // ================= Data > Transpose / Sort Variables / Restructure =================
        yield return new DialogDef(Cmd.DataTranspose, "Transpose", "Devrik",
        [
            new VarBox("vars", "Variable(s)", "Değişken(ler)", NumericOnly: true, Min: 1),
            new VarBox("names", "Name Variable", "Ad Değişkeni", Multi: false),
        ], v => Join("FLIP VARIABLES=" + v.VarText("vars"), If(v.Var("names") != null, Sub($"NEWNAMES={v.Var("names")}"))));

        yield return new DialogDef(Cmd.DataSortVariables, "Sort Variables", "Değişkenleri Sırala",
        [
            new Radio("by", "Variable View Column", "Değişken Görünümü Sütunu",
            [
                new("NAME", "Name", "Ad"), new("TYPE", "Type", "Tür"), new("FORMAT", "Width / Decimals", "Genişlik / Ondalık"), new("LABEL", "Label", "Etiket"),
                new("COLUMNS", "Columns", "Sütunlar"), new("ALIGNMENT", "Align", "Hizala"), new("MEASURE", "Measure", "Ölçü"), new("ROLE", "Role", "Rol"),
            ], "NAME"),
            new Radio("order", "Sort Order", "Sıralama Düzeni", [new("A", "Ascending", "Artan"), new("D", "Descending", "Azalan")], "A"),
        ], v => $"SORT VARIABLES BY {v.S("by")} ({v.S("order")}).");

        yield return new DialogDef(Cmd.DataRestructure, "Restructure Data", "Verileri Yeniden Yapılandır",
        [
            new Radio("mode", "What do you want to do?", "Ne yapmak istiyorsunuz?",
            [
                new("VTC", "Restructure selected variables into cases", "Seçili değişkenleri vakalara dönüştür"),
                new("CTV", "Restructure selected cases into variables", "Seçili vakaları değişkenlere dönüştür"),
            ], "VTC"),
            // Variable boxes are laid out at the top level; the groups hold each mode's other options.
            new VarBox("vars", "Variables to Transpose", "Devrilecek Değişkenler"),
            new VarBox("keyvars", "Identifier Variable(s)", "Tanımlayıcı Değişken(ler)"),
            new VarBox("idx", "Index Variable (optional)", "Dizin Değişkeni (isteğe bağlı)", Multi: false),
            new Note("Variables to Transpose is used when restructuring variables into cases; Identifier and Index when restructuring cases into variables.", "Devrilecek Değişkenler değişkenlerden vakalara, Tanımlayıcı ve Dizin vakalardan değişkenlere dönüştürürken kullanılır."),
            new Group("Variables to Cases", "Değişkenlerden Vakalara",
            [
                new Field("target", "Target Variable", "Hedef Değişken", "trans1", Width: 140),
                new Field("index", "Index Variable", "Dizin Değişkeni", "Index1", Width: 140),
                new Check("keepnull", "Keep cases with missing values in all transposed variables", "Tüm devrik değişkenleri eksik olan vakaları koru"),
            ]),
            new Group("Cases to Variables", "Vakalardan Değişkenlere",
            [
                new Radio("groupby", "Order of New Variables", "Yeni Değişkenlerin Sırası",
                    [new("VARIABLE", "Group by original variable", "Özgün değişkene göre grupla"), new("INDEX", "Group by index", "Dizine göre grupla")], "VARIABLE"),
            ]),
        ], v =>
        {
            if (v.S("mode") == "VTC")
            {
                string target = v.S("target").Trim() is { Length: > 0 } t ? t : "trans1";
                string index = v.S("index").Trim() is { Length: > 0 } ix ? ix : "Index1";
                return Join($"VARSTOCASES", Sub($"MAKE {target} FROM {v.VarText("vars")}"), Sub($"INDEX={index}({v.Vars("vars").Count})"),
                    Sub("NULL=" + (v.B("keepnull") ? "KEEP" : "DROP")));
            }
            string keys = v.VarText("keyvars");
            string sortBy = v.Var("idx") is { } i2 ? keys + " " + i2 : keys;
            return $"SORT CASES BY {sortBy}.\n" + Join("CASESTOVARS", Sub($"ID={keys}"), If(v.Var("idx") != null, Sub($"INDEX={v.Var("idx")}")), Sub($"GROUPBY={v.S("groupby")}"));
        })
        {
            Width = 760,
            Validate = v => v.S("mode") == "VTC"
                ? v.Vars("vars").Count < 2 ? Loc.T("Select at least two variables to transpose.", "Devrilecek en az iki değişken seçin.") : null
                : v.Vars("keyvars").Count == 0 ? Loc.T("Select at least one identifier variable.", "En az bir tanımlayıcı değişken seçin.") : null,
        };

        // ================= Transform > Rank Cases =================
        yield return new DialogDef(Cmd.TransformRank, "Rank Cases", "Vakaları Sırala",
        [
            new VarBox("vars", "Variable(s)", "Değişken(ler)", NumericOnly: true, Min: 1),
            new VarBox("by", "By", "Şuna Göre"),
            new Radio("order", "Assign Rank 1 to", "Sıra 1'i Ata", [new("A", "Smallest value", "En küçük değer"), new("D", "Largest value", "En büyük değer")], "A"),
            new Check("print", "Display summary tables", "Özet tabloları görüntüle", true),
            new Sub("Rank Types...", "Sıra Türleri...",
            [
                new Check("rank", "Rank", "Sıra", true),
                new Check("ntiles", "Ntiles", "N-dilimler"),
                new Field("k", "Number of groups", "Grup sayısı", "4", Width: 60),
                new Check("rfraction", "Fractional rank", "Kesirli sıra"),
                new Check("percent", "Fractional rank as %", "% olarak kesirli sıra"),
                new Check("sumw", "Sum of case weights", "Vaka ağırlıkları toplamı"),
                new Check("proportion", "Proportion estimates", "Oran tahminleri"),
                new Check("normal", "Normal scores", "Normal puanlar"),
                new Check("savage", "Savage score", "Savage puanı"),
                new Radio("fraction", "Proportion Estimation Formula", "Oran Tahmin Formülü",
                    [new("BLOM", "Blom", "Blom"), new("TUKEY", "Tukey", "Tukey"), new("RANKIT", "Rankit", "Rankit"), new("VW", "Van der Waerden", "Van der Waerden")], "BLOM"),
            ]),
            new Sub("Ties...", "Bağlar...",
            [
                new Radio("ties", "Rank Assigned to Ties", "Bağlara Atanan Sıra",
                    [new("MEAN", "Mean", "Ortalama"), new("LOW", "Low", "Düşük"), new("HIGH", "High", "Yüksek"), new("CONDENSE", "Sequential ranks to unique values", "Benzersiz değerlere ardışık sıralar")], "MEAN"),
            ]),
        ], v =>
        {
            var funcs = new List<string>();
            if (v.B("rank")) funcs.Add("RANK");
            if (v.B("ntiles")) funcs.Add($"NTILES({(int.TryParse(v.S("k").Trim(), out int k) && k >= 2 ? k : 4)})");
            if (v.B("rfraction")) funcs.Add("RFRACTION");
            if (v.B("percent")) funcs.Add("PERCENT");
            if (v.B("sumw")) funcs.Add("N");
            if (v.B("proportion")) funcs.Add("PROPORTION");
            if (v.B("normal")) funcs.Add("NORMAL");
            if (v.B("savage")) funcs.Add("SAVAGE");
            if (funcs.Count == 0) funcs.Add("RANK");
            string by = v.Vars("by").Count > 0 ? " BY " + v.VarText("by") : "";
            bool needsFraction = v.B("proportion") || v.B("normal");
            return Join($"RANK VARIABLES={v.VarText("vars")} ({v.S("order")}){by}", Sub(string.Join(" /", funcs) + " /PRINT=" + (v.B("print") ? "YES" : "NO")),
                If(needsFraction, Sub($"FRACTION={v.S("fraction")}")), Sub($"TIES={v.S("ties")}"));
        });

        // ================= Analyze > Reports > Case Summaries =================
        var cellIds = new (string Id, string Kw, string En, string Tr)[]
        {
            ("cCount", "COUNT", "Number of Cases", "Vaka Sayısı"), ("cMean", "MEAN", "Mean", "Ortalama"), ("cMedian", "MEDIAN", "Median", "Ortanca"),
            ("cSum", "SUM", "Sum", "Toplam"), ("cMin", "MIN", "Minimum", "En Küçük"), ("cMax", "MAX", "Maximum", "En Büyük"), ("cRange", "RANGE", "Range", "Aralık"),
            ("cSd", "STDDEV", "Standard Deviation", "Standart Sapma"), ("cVar", "VARIANCE", "Variance", "Varyans"), ("cSe", "SEMEAN", "Standard Error of Mean", "Ortalamanın Standart Hatası"),
            ("cFirst", "FIRST", "First", "İlk"), ("cLast", "LAST", "Last", "Son"), ("cNpct", "NPCT", "Percent of Total N", "Toplam N Yüzdesi"),
        };
        yield return new DialogDef(Cmd.AnalyzeCaseSummaries, "Summarize Cases", "Vakaları Özetle",
        [
            new VarBox("vars", "Variables", "Değişkenler", Min: 1),
            new VarBox("group", "Grouping Variable(s)", "Gruplama Değişken(ler)i"),
            new Check("display", "Display cases", "Vakaları görüntüle", true),
            new Field("limit", "Limit cases to first", "İlk şu kadar vakayla sınırla", "100", Width: 60),
            new Check("validonly", "Show only valid cases", "Yalnızca geçerli vakaları göster", true),
            new Check("casenum", "Show case numbers", "Vaka numaralarını göster"),
            new Sub("Statistics...", "İstatistikler...", [.. cellIds.Select(c => (Ctl)new Check(c.Id, c.En, c.Tr, c.Id == "cCount"))]),
        ], v =>
        {
            string fmt = (v.B("display") ? (v.B("validonly") ? "VALIDLIST" : "LIST") : "NOLIST") + " " + (v.B("casenum") ? "CASENUM" : "NOCASENUM") + " TOTAL";
            if (v.B("display") && int.TryParse(v.S("limit").Trim(), out int lim) && lim > 0) fmt += $" LIMIT={lim}";
            var cells = cellIds.Where(c => v.B(c.Id)).Select(c => c.Kw).ToList();
            string by = v.Vars("group").Count > 0 ? " BY " + v.VarText("group") : "";
            return Join("SUMMARIZE", Sub($"TABLES={v.VarText("vars")}{by}"), Sub($"FORMAT={fmt}"), Sub("TITLE='Case Summaries'"), Sub("MISSING=VARIABLE"),
                Sub("CELLS=" + (cells.Count > 0 ? string.Join(" ", cells) : "NONE")));
        });

        // ================= Analyze > Multiple Response =================
        Ctl[] SetControls() =>
        [
            new VarBox("vars", "Variables in Set", "Kümedeki Değişkenler", NumericOnly: true, Min: 2),
            new Radio("coding", "Variables Are Coded As", "Değişkenlerin Kodlanması",
                [new("D", "Dichotomies", "İkili"), new("C", "Categories", "Kategoriler")], "D"),
            new Field("counted", "Counted value", "Sayılan değer", "1", Width: 60),
            new Field("range", "Category range (min max)", "Kategori aralığı (en küçük en büyük)", "1 5", Width: 90),
            new Field("setname", "Set name", "Küme adı", "set1", Width: 120),
            new Field("setlabel", "Set label", "Küme etiketi", "", Width: 200),
        ];
        static string SetName(Values v) => "$" + (v.S("setname").Trim().TrimStart('$') is { Length: > 0 } n ? n : "set1");
        static (string Lo, string Hi) Range(string text, string lo, string hi)
        {
            var parts = text.Replace(",", " ").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return (parts.Length > 0 ? Num(parts[0], lo) : lo, parts.Length > 1 ? Num(parts[1], hi) : hi);
        }
        static string Groups(Values v)
        {
            string spec = v.S("coding") == "D"
                ? Num(v.S("counted").Trim(), "1")
                : Range(v.S("range"), "1", "5") is var (lo, hi) ? $"{lo},{hi}" : "";
            string label = v.S("setlabel").Trim() is { Length: > 0 } l ? " " + Quote(l) : "";
            return $"MULT RESPONSE GROUPS={SetName(v)}{label} ({v.VarText("vars")} ({spec}))";
        }

        yield return new DialogDef(Cmd.AnalyzeMultResponseFreq, "Multiple Response Frequencies", "Çoklu Yanıt Frekansları",
            SetControls(), v => Join(Groups(v), Sub($"FREQUENCIES={SetName(v)}")));

        yield return new DialogDef(Cmd.AnalyzeMultResponseCrosstabs, "Multiple Response Crosstabs", "Çoklu Yanıt Çapraz Tabloları",
        [
            .. SetControls(),
            new VarBox("cols", "Column Variable", "Sütun Değişkeni", Multi: false, NumericOnly: true, Min: 1),
            new Field("colrange", "Column range (min max)", "Sütun aralığı (en küçük en büyük)", "1 2", Width: 90),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Cell Percentages", "Hücre Yüzdeleri", [new Check("pRow", "Row", "Satır"), new Check("pCol", "Column", "Sütun"), new Check("pTot", "Total", "Toplam")], Horizontal: true),
                new Radio("base", "Percentages Based on", "Yüzdelerin Temeli", [new("CASES", "Cases", "Vakalar"), new("RESPONSES", "Responses", "Yanıtlar")], "CASES"),
            ]),
        ], v =>
        {
            var (lo, hi) = Range(v.S("colrange"), "1", "2");
            var cells = new List<string> { "COUNT" };
            if (v.B("pRow")) cells.Add("ROW");
            if (v.B("pCol")) cells.Add("COLUMN");
            if (v.B("pTot")) cells.Add("TOTAL");
            return Join(Groups(v), Sub($"VARIABLES={v.Var("cols")}({lo},{hi})"), Sub($"TABLES={SetName(v)} BY {v.Var("cols")}"),
                If(cells.Count > 1, Sub("CELLS=" + string.Join(" ", cells))), If(v.S("base") == "RESPONSES", Sub("BASE=RESPONSES")));
        });
    }

    private static string? PairError(Values v) =>
        v.Vars("v1").Count != v.Vars("v2").Count
            ? Loc.T("Variable1 and Variable2 must contain the same number of variables (one pair per row).", "Değişken1 ve Değişken2 aynı sayıda değişken içermelidir (her satır bir çift).")
            : null;
}

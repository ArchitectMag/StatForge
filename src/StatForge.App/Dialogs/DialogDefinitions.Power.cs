using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    private static Radio EstimateRadio() => new("estimate", "Estimate", "Tahmin Et",
        [new("N", "Sample size", "Örneklem büyüklüğü"), new("POWER", "Power", "Güç")], "N");

    private static Radio TestRadio() => new("test", "Test Direction", "Test Yönü",
        [new("NONDIRECTIONAL", "Nondirectional (two-sided)", "Yönsüz (iki yönlü)"), new("DIRECTIONAL", "Directional (one-sided)", "Yönlü (tek yönlü)")], "NONDIRECTIONAL");

    /// <summary>Space- or comma-separated numbers typed in a field, normalized for syntax.</summary>
    private static string NumList(string text, string fallback)
    {
        var parts = text.Replace(',', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => double.TryParse(x, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)).ToList();
        return parts.Count == 0 ? fallback : string.Join(" ", parts);
    }

    private static bool Positive(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0;

    /// <summary>Power analysis, autocorrelations, cross-correlations, probit and codebook.</summary>
    private static IEnumerable<DialogDef> PowerAndSeriesDialogs()
    {
        // ================= Analyze > Power Analysis > Means > One-Sample T Test =================
        yield return new DialogDef(Cmd.PowerOneSample, "Power Analysis: One-Sample Mean", "Güç Analizi: Tek Örneklem Ortalaması",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "30", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("mean", "Population mean", "Kitle ortalaması", "0.5", Required: true, Width: 80),
            new Field("null", "Null value", "Sıfır değeri", "0", Width: 80),
            new Field("sd", "Population standard deviation", "Kitle standart sapması", "1", Required: true, Width: 80),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER MEANS ONESAMPLE",
            Sub($"PARAMETERS TEST={v.S("test")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")}" : $"N={Num(v.S("n"), "30")}") +
                $" MEAN={Num(v.S("mean"), "0.5")} NULL={Num(v.S("null"), "0")} SD={Num(v.S("sd"), "1")}")))
        {
            Validate = v => Positive(v.S("sd")) ? null : Loc.T("The standard deviation must be positive.", "Standart sapma pozitif olmalıdır."),
        };

        // ================= Analyze > Power Analysis > Means > Independent-Samples T Test =================
        yield return new DialogDef(Cmd.PowerIndependent, "Power Analysis: Independent-Sample Means", "Güç Analizi: Bağımsız Örneklem Ortalamaları",
        [
            EstimateRadio(),
            new Field("n1", "Group 1 size", "Grup 1 büyüklüğü", "20", Width: 80),
            new Field("n2", "Group 2 size", "Grup 2 büyüklüğü", "20", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("nratio", "Group size ratio (N2/N1)", "Grup büyüklüğü oranı (N2/N1)", "1", Width: 80),
            new Field("mean1", "Population mean for group 1", "Grup 1 kitle ortalaması", "10", Required: true, Width: 80),
            new Field("mean2", "Population mean for group 2", "Grup 2 kitle ortalaması", "12", Required: true, Width: 80),
            new Field("sd", "Pooled standard deviation", "Birleştirilmiş standart sapma", "3", Required: true, Width: 80),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER MEANS INDEPENDENT",
            Sub($"PARAMETERS TEST={v.S("test")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")} NRATIO={Num(v.S("nratio"), "1")}" : $"N={Num(v.S("n1"), "20")} {Num(v.S("n2"), "20")}") +
                $" MEAN={Num(v.S("mean1"), "10")} {Num(v.S("mean2"), "12")} SD={Num(v.S("sd"), "3")}")))
        {
            Validate = v => Positive(v.S("sd")) ? null : Loc.T("The standard deviation must be positive.", "Standart sapma pozitif olmalıdır."),
        };

        // ================= Analyze > Power Analysis > Means > Paired-Samples T Test =================
        yield return new DialogDef(Cmd.PowerRelated, "Power Analysis: Paired-Sample Means", "Güç Analizi: Eşleştirilmiş Örneklem Ortalamaları",
        [
            EstimateRadio(),
            new Field("npairs", "Number of pairs", "Çift sayısı", "25", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("mean1", "Population mean for group 1", "Grup 1 kitle ortalaması", "5", Required: true, Width: 80),
            new Field("mean2", "Population mean for group 2", "Grup 2 kitle ortalaması", "6", Required: true, Width: 80),
            new Field("sd1", "Standard deviation for group 1", "Grup 1 standart sapması", "2", Required: true, Width: 80),
            new Field("sd2", "Standard deviation for group 2", "Grup 2 standart sapması", "2", Required: true, Width: 80),
            new Field("rho", "Correlation between pairs", "Çiftler arası korelasyon", "0.5", Width: 80),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER MEANS RELATED",
            Sub($"PARAMETERS TEST={v.S("test")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")}" : $"NPAIRS={Num(v.S("npairs"), "25")}") +
                $" MEAN={Num(v.S("mean1"), "5")} {Num(v.S("mean2"), "6")} SD={Num(v.S("sd1"), "2")} {Num(v.S("sd2"), "2")} RHO={Num(v.S("rho"), "0.5")}")));

        // ================= Analyze > Power Analysis > Means > One-Way ANOVA =================
        yield return new DialogDef(Cmd.PowerAnova, "Power Analysis: One-Way ANOVA", "Güç Analizi: Tek Yönlü ANOVA",
        [
            EstimateRadio(),
            new Field("means", "Group means (separated by spaces)", "Grup ortalamaları (boşlukla ayrılmış)", "10 12 15", Required: true, Width: 200),
            new Field("sd", "Pooled standard deviation", "Birleştirilmiş standart sapma", "5", Required: true, Width: 80),
            new Field("sizes", "Group sizes (for power)", "Grup büyüklükleri (güç için)", "10 10 10", Width: 200),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER ONEWAY ANOVA",
            Sub($"PARAMETERS SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")}" : $"GROUP_SIZES={NumList(v.S("sizes"), "10 10 10")}") +
                $" GROUP_MEANS={NumList(v.S("means"), "10 12 15")} POOLED_SD={Num(v.S("sd"), "5")}")))
        {
            Validate = v =>
            {
                int k = NumList(v.S("means"), "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (k < 2) return Loc.T("Enter at least two group means.", "En az iki grup ortalaması girin.");
                if (v.S("estimate") == "POWER" && NumList(v.S("sizes"), "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != k)
                    return Loc.T("Enter one group size for each group mean.", "Her grup ortalaması için bir grup büyüklüğü girin.");
                return Positive(v.S("sd")) ? null : Loc.T("The standard deviation must be positive.", "Standart sapma pozitif olmalıdır.");
            },
        };

        // ================= Analyze > Power Analysis > Correlations > Pearson Product-Moment =================
        yield return new DialogDef(Cmd.PowerPearson, "Power Analysis: Pearson Correlation", "Güç Analizi: Pearson Korelasyonu",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "50", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("alt", "Pearson correlation parameter", "Pearson korelasyon parametresi", "0.3", Required: true, Width: 80),
            new Field("null", "Null value", "Sıfır değeri", "0", Width: 80),
            new Check("bias", "Use bias-correction formula", "Yanlılık düzeltme formülünü kullan"),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER PEARSON ONESAMPLE",
            Sub($"PARAMETERS TEST={v.S("test")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")}" : $"N={Num(v.S("n"), "50")}") +
                $" NULL={Num(v.S("null"), "0")} ALTERNATIVE={Num(v.S("alt"), "0.3")}" + (v.B("bias") ? " ADJUST_BIAS=TRUE" : ""))));

        // ================= Analyze > Forecasting > Autocorrelations =================
        yield return new DialogDef(Cmd.AnalyzeAutocorrelations, "Autocorrelations", "Otokorelasyonlar",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new Group("Display", "Görüntüle", [new Check("acf", "Autocorrelations", "Otokorelasyonlar", true), new Check("pacf", "Partial autocorrelations", "Kısmi otokorelasyonlar", true)]),
            new Group("Transform", "Dönüştür", [new Check("ln", "Natural log transform", "Doğal log dönüşümü"), new Check("diff", "Difference", "Fark")]),
            new Field("diffn", "Difference order", "Fark derecesi", "1", Width: 60),
            new Sub("Options...", "Seçenekler...",
            [
                new Field("lags", "Maximum Number of Lags", "En Fazla Gecikme Sayısı", "16", Width: 60),
                new Radio("serror", "Standard Error Method", "Standart Hata Yöntemi",
                    [new("MA", "Bartlett's approximation", "Bartlett yaklaşımı"), new("IND", "Independence model", "Bağımsızlık modeli")], "MA"),
            ]),
        ], v =>
        {
            string common = string.Join("\n", new[] { v.B("ln") ? Sub("LN") : Sub("NOLOG"), v.B("diff") ? Sub($"DIFF={Num(v.S("diffn"), "1")}") : null }.Where(x => x != null));
            if (!v.B("acf"))
                return Join($"PACF VARIABLES={v.VarText("vars")}", common, Sub($"MXAUTO {Num(v.S("lags"), "16")}"));
            return Join($"ACF VARIABLES={v.VarText("vars")}", common, Sub($"MXAUTO {Num(v.S("lags"), "16")}"), Sub($"SERROR={v.S("serror")}"), If(v.B("pacf"), Sub("PACF")));
        })
        {
            Validate = v => v.B("acf") || v.B("pacf") ? null : Loc.T("Select autocorrelations or partial autocorrelations.", "Otokorelasyonları veya kısmi otokorelasyonları seçin."),
        };

        // ================= Analyze > Forecasting > Cross-Correlations =================
        yield return new DialogDef(Cmd.AnalyzeCrossCorrelations, "Cross-Correlations", "Çapraz Korelasyonlar",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 2),
            new Group("Transform", "Dönüştür", [new Check("ln", "Natural log transform", "Doğal log dönüşümü"), new Check("diff", "Difference", "Fark")]),
            new Field("diffn", "Difference order", "Fark derecesi", "1", Width: 60),
            new Sub("Options...", "Seçenekler...", [new Field("lags", "Maximum Number of Lags", "En Fazla Gecikme Sayısı", "7", Width: 60)]),
        ], v => Join($"CCF VARIABLES={v.VarText("vars")}",
            v.B("ln") ? Sub("LN") : Sub("NOLOG"),
            If(v.B("diff"), Sub($"DIFF={Num(v.S("diffn"), "1")}")),
            Sub($"MXCROSS {Num(v.S("lags"), "7")}")));

        // ================= Analyze > Regression > Probit =================
        yield return new DialogDef(Cmd.AnalyzeProbit, "Probit Analysis", "Probit Analizi",
        [
            new VarBox("resp", "Response Frequency", "Yanıt Sıklığı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("total", "Total Observed", "Toplam Gözlenen", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("factor", "Factor", "Faktör", Multi: false, NumericOnly: true),
            new Field("fmin", "Factor minimum", "Faktör en küçük", "1", Width: 60),
            new Field("fmax", "Factor maximum", "Faktör en büyük", "2", Width: 60),
            new VarBox("cov", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true, Min: 1),
            new Radio("transform", "Transform", "Dönüştür",
                [new("NONE", "None", "Hiçbiri"), new("10", "Log base 10", "Log taban 10"), new("2.718281828", "Natural log", "Doğal log")], "NONE"),
            new Radio("model", "Model", "Model", [new("PROBIT", "Probit", "Probit"), new("LOGIT", "Logit", "Logit")], "PROBIT"),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("freq", "Frequencies", "Sıklıklar", true), new Check("ci", "Fiducial confidence intervals", "Fiducial güven aralıkları", true),
                new Check("rmp", "Relative median potency", "Göreli ortanca potens"),
                new Field("het", "Heterogeneity factor significance level", "Heterojenlik faktörü anlamlılık düzeyi", "0.15", Width: 60),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "20", Width: 60),
            ]),
        ], v =>
        {
            string print = Words(v, ("freq", "FREQ"), ("ci", "CI"), ("rmp", "RMP"));
            bool hasFactor = v.Var("factor") != null;
            string by = hasFactor ? $" BY {v.Var("factor")}({Num(v.S("fmin"), "1")} {Num(v.S("fmax"), "2")})" : "";
            return Join($"PROBIT {v.Var("resp")} OF {v.Var("total")}{by} WITH {v.VarText("cov")}",
                Sub($"LOG={v.S("transform")}"),
                Sub($"MODEL={v.S("model")}"),
                Sub($"PRINT={(print == "" ? "NONE" : print)}"),
                Sub($"CRITERIA=ITERATE({Num(v.S("iter"), "20")}) P({Num(v.S("het"), "0.15")})"));
        });

        // ================= Analyze > Reports > Codebook =================
        yield return new DialogDef(Cmd.AnalyzeCodebook, "Codebook", "Kod Kitabı",
        [
            new VarBox("vars", "Codebook Variables", "Kod Kitabı Değişkenleri", Min: 1),
            new Sub("Output...", "Çıktı...",
            [
                new Group("Variable Information", "Değişken Bilgisi",
                [
                    new Check("position", "Position", "Konum", true), new Check("label", "Label", "Etiket", true), new Check("type", "Type", "Tür", true),
                    new Check("format", "Format", "Biçim", true), new Check("measure", "Measurement level", "Ölçüm düzeyi", true), new Check("role", "Role", "Rol", true),
                    new Check("valuelabels", "Value labels", "Değer etiketleri", true), new Check("missing", "Missing values", "Eksik değerler", true),
                ], Horizontal: false),
                new Check("fileinfo", "File information", "Dosya bilgisi"),
            ]),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Counts and Percents", "Sayılar ve Yüzdeler", [new Check("count", "Count", "Sayı", true), new Check("percent", "Percent", "Yüzde", true)]),
                new Group("Central Tendency and Dispersion", "Merkezi Eğilim ve Dağılım",
                    [new Check("mean", "Mean", "Ortalama", true), new Check("stddev", "Standard Deviation", "Standart Sapma", true), new Check("quartiles", "Quartiles", "Çeyrekler", true)]),
            ]),
        ], v =>
        {
            string info = Words(v, ("position", "POSITION"), ("label", "LABEL"), ("type", "TYPE"), ("format", "FORMAT"), ("measure", "MEASURE"), ("role", "ROLE"), ("valuelabels", "VALUELABELS"), ("missing", "MISSING"));
            string stats = Words(v, ("count", "COUNT"), ("percent", "PERCENT"), ("mean", "MEAN"), ("stddev", "STDDEV"), ("quartiles", "QUARTILES"));
            return Join($"CODEBOOK {v.VarText("vars")}",
                Sub($"VARINFO {(info == "" ? "LABEL" : info)}"),
                If(v.B("fileinfo"), Sub("FILEINFO NAME LOCATION CASECOUNT LABEL WEIGHT DOCUMENTS")),
                Sub("OPTIONS VARORDER=VARLIST SORT=ASCENDING MAXCATS=200"),
                Sub($"STATISTICS {(stats == "" ? "NONE" : stats)}"));
        });
    }
}

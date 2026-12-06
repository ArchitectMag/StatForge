using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    private static Radio EstimationMethod() => new("method", "Estimation Method", "Kestirim Yöntemi",
        [new("NORMAL", "Normal approximation", "Normal yaklaşım"), new("BINOMIAL", "Binomial enumeration", "Binom sayımı")], "NORMAL");

    private static string Target(Values v, string nKey, string nDefault) =>
        v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")}" : $"{nKey}={Num(v.S("n"), nDefault)}";

    private static bool Probability(string text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v) && v > 0 && v < 1;

    /// <summary>Power analysis for proportions, Spearman / partial correlations and linear regression; Ratio, Quantile Regression and Seasonal Decomposition.</summary>
    private static IEnumerable<DialogDef> PowerProportionDialogs()
    {
        // ================= Analyze > Power Analysis > Proportions > One-Sample Binomial Test =================
        yield return new DialogDef(Cmd.PowerPropOneSample, "Power Analysis: One-Sample Proportion", "Güç Analizi: Tek Örneklem Oranı",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "60", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("alt", "Population proportion", "Kitle oranı", "0.65", Required: true, Width: 80),
            new Field("null", "Null value", "Sıfır değeri", "0.5", Width: 80),
            EstimationMethod(),
            new Check("cc", "Apply continuity correction", "Süreklilik düzeltmesi uygula"),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER PROPORTIONS ONESAMPLE",
            Sub($"PARAMETERS TEST={v.S("test")} ESTIMATE={v.S("method")} CONTINUITY={(v.B("cc") ? "TRUE" : "FALSE")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                $"{Target(v, "N", "60")} NULL={Num(v.S("null"), "0.5")} ALTERNATIVE={Num(v.S("alt"), "0.65")}")))
        {
            Validate = v => Probability(v.S("alt")) && Probability(v.S("null")) ? null : Loc.T("Proportions must be between 0 and 1.", "Oranlar 0 ile 1 arasında olmalıdır."),
        };

        // ================= Analyze > Power Analysis > Proportions > Related-Samples Binomial Test =================
        yield return new DialogDef(Cmd.PowerPropRelated, "Power Analysis: Paired-Sample Proportions", "Güç Analizi: Eşleştirilmiş Örneklem Oranları",
        [
            EstimateRadio(),
            new Field("n", "Number of pairs", "Çift sayısı", "50", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("cells", "Cell proportions (1,1) (1,2) (2,1) (2,2)", "Hücre oranları (1,1) (1,2) (2,1) (2,2)", "0.4 0.1 0.25 0.25", Required: true, Width: 200),
            EstimationMethod(),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER PROPORTIONS RELATED",
            Sub($"PARAMETERS TEST={v.S("test")} ESTIMATE={v.S("method")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                $"{Target(v, "NPAIRS", "50")} VALUES=PROPORTIONS {NumList(v.S("cells"), "0.4 0.1 0.25 0.25")}")))
        {
            Validate = v => NumList(v.S("cells"), "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Length == 4 ? null
                : Loc.T("Enter the four cell proportions of the 2x2 table.", "2x2 tablonun dört hücre oranını girin."),
        };

        // ================= Analyze > Power Analysis > Proportions > Independent-Samples Binomial Test =================
        yield return new DialogDef(Cmd.PowerPropIndependent, "Power Analysis: Independent-Sample Proportions", "Güç Analizi: Bağımsız Örneklem Oranları",
        [
            EstimateRadio(),
            new Field("n1", "Group 1 size", "Grup 1 büyüklüğü", "40", Width: 80),
            new Field("n2", "Group 2 size", "Grup 2 büyüklüğü", "40", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("nratio", "Group size ratio (N2/N1)", "Grup büyüklüğü oranı (N2/N1)", "1", Width: 80),
            new Field("p1", "Proportion for group 1", "Grup 1 oranı", "0.3", Required: true, Width: 80),
            new Field("p2", "Proportion for group 2", "Grup 2 oranı", "0.5", Required: true, Width: 80),
            new Radio("test2", "Test Method", "Test Yöntemi",
                [new("CHISQ", "Chi-square test", "Ki-kare testi"), new("T", "t test", "t testi"), new("LRT", "Likelihood ratio test", "Olabilirlik oranı testi"), new("FISHER", "Fisher's exact test", "Fisher kesin testi")], "CHISQ"),
            EstimationMethod(),
            new Check("pooled", "Pooled standard error", "Birleştirilmiş standart hata", true),
            new Check("cc", "Apply continuity correction", "Süreklilik düzeltmesi uygula"),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER PROPORTIONS INDEPENDENT",
            Sub($"PARAMETERS TEST={v.S("test")} METHOD={v.S("test2")} ESTIMATE={v.S("method")} POOLED={(v.B("pooled") ? "TRUE" : "FALSE")} CONTINUITY={(v.B("cc") ? "TRUE" : "FALSE")} " +
                $"SIGNIFICANCE={Num(v.S("sig"), "0.05")} " +
                (v.S("estimate") == "N" ? $"POWER={Num(v.S("power"), "0.8")} NRATIO={Num(v.S("nratio"), "1")}" : $"N={Num(v.S("n1"), "40")} {Num(v.S("n2"), "40")}") +
                $" PROPORTIONS={Num(v.S("p1"), "0.3")} {Num(v.S("p2"), "0.5")}")))
        {
            Validate = v => Probability(v.S("p1")) && Probability(v.S("p2")) ? null : Loc.T("Proportions must be between 0 and 1.", "Oranlar 0 ile 1 arasında olmalıdır."),
        };

        // ================= Analyze > Power Analysis > Correlations > Partial Correlation =================
        yield return new DialogDef(Cmd.PowerPartial, "Power Analysis: Partial Correlation", "Güç Analizi: Kısmi Korelasyon",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "60", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("k", "Number of variables partialed out", "Kontrol edilen değişken sayısı", "1", Required: true, Width: 80),
            new Field("alt", "Partial correlation parameter", "Kısmi korelasyon parametresi", "0.3", Required: true, Width: 80),
            new Field("null", "Null value", "Sıfır değeri", "0", Width: 80),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER PARTIALCORR",
            Sub($"PARAMETERS TEST={v.S("test")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} {Target(v, "N", "60")} PARTIALOUT={Num(v.S("k"), "1")} " +
                $"NULL={Num(v.S("null"), "0")} ALTERNATIVE={Num(v.S("alt"), "0.3")}")));

        // ================= Analyze > Power Analysis > Correlations > Spearman Rank-Order =================
        yield return new DialogDef(Cmd.PowerSpearman, "Power Analysis: Spearman Correlation", "Güç Analizi: Spearman Korelasyonu",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "40", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("alt", "Spearman correlation parameter", "Spearman korelasyon parametresi", "0.4", Required: true, Width: 80),
            new Field("null", "Null value", "Sıfır değeri", "0", Width: 80),
            new Radio("variance", "Asymptotic Variance", "Asimptotik Varyans",
                [new("BW", "Bonett and Wright", "Bonett ve Wright"), new("FHP", "Fieller, Hartley and Pearson", "Fieller, Hartley ve Pearson"), new("CC", "Caruso and Cliff", "Caruso ve Cliff")], "BW"),
            TestRadio(),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER SPEARMAN ONESAMPLE",
            Sub($"PARAMETERS TEST={v.S("test")} VARIANCE={v.S("variance")} SIGNIFICANCE={Num(v.S("sig"), "0.05")} {Target(v, "N", "40")} " +
                $"NULL={Num(v.S("null"), "0")} ALTERNATIVE={Num(v.S("alt"), "0.4")}")));

        // ================= Analyze > Power Analysis > Regression > Univariate Linear =================
        yield return new DialogDef(Cmd.PowerLinear, "Power Analysis: Univariate Linear Regression", "Güç Analizi: Tek Değişkenli Doğrusal Regresyon",
        [
            EstimateRadio(),
            new Field("n", "Sample size", "Örneklem büyüklüğü", "80", Width: 80),
            new Field("power", "Single power value", "Tek güç değeri", "0.8", Width: 80),
            new Field("total", "Total number of predictors", "Toplam yordayıcı sayısı", "3", Required: true, Width: 80),
            new Field("tested", "Number of tested predictors", "Test edilen yordayıcı sayısı", "1", Required: true, Width: 80),
            new Field("pc", "Partial correlation", "Kısmi korelasyon", "0.3", Required: true, Width: 80),
            new Check("intercept", "Include intercept", "Sabit terimi dahil et", true),
            new Field("sig", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 80),
        ], v => Join("POWER UNIVARIATE LINEAR",
            Sub($"PARAMETERS MODEL=FIXED SIGNIFICANCE={Num(v.S("sig"), "0.05")} {Target(v, "N", "80")} TOTAL_PREDICTORS={Num(v.S("total"), "3")} " +
                $"TEST_PREDICTORS={Num(v.S("tested"), "1")} PARTIAL_CORR={Num(v.S("pc"), "0.3")} INTERCEPT={(v.B("intercept") ? "TRUE" : "FALSE")}")))
        {
            Validate = v => Probability(v.S("pc")) ? null : Loc.T("The partial correlation must be between 0 and 1.", "Kısmi korelasyon 0 ile 1 arasında olmalıdır."),
        };

        // ================= Analyze > Descriptive Statistics > Ratio =================
        yield return new DialogDef(Cmd.AnalyzeRatio, "Ratio Statistics", "Oran İstatistikleri",
        [
            new VarBox("num", "Numerator", "Pay", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("den", "Denominator", "Payda", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("group", "Group Variable", "Grup Değişkeni", Multi: false),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Central Tendency", "Merkezi Eğilim",
                    [new Check("median", "Median", "Ortanca", true), new Check("mean", "Mean", "Ortalama", true), new Check("wgtmean", "Weighted Mean", "Ağırlıklı Ortalama", true), new Check("cin", "Confidence intervals", "Güven aralıkları")]),
                new Field("level", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 60),
                new Group("Dispersion", "Dağılım",
                [
                    new Check("aad", "AAD", "AAD"), new Check("cod", "COD", "COD", true), new Check("prd", "PRD", "PRD", true),
                    new Check("mdcov", "Median Centered COV", "Ortanca Merkezli COV"), new Check("mncov", "Mean Centered COV", "Ortalama Merkezli COV"),
                    new Check("stddev", "Standard deviation", "Standart sapma"), new Check("range", "Range", "Aralık"), new Check("min", "Minimum", "En küçük"), new Check("max", "Maximum", "En büyük"),
                ], Horizontal: false),
                new Field("within", "Concentration: within percent of median", "Yoğunlaşma: ortancanın yüzde içinde", "", Width: 60),
            ]),
        ], v =>
        {
            string print = Words(v, ("aad", "AAD"), ("cod", "COD"), ("max", "MAX"), ("mdcov", "MDCOV"), ("mean", "MEAN"), ("median", "MEDIAN"),
                ("min", "MIN"), ("mncov", "MNCOV"), ("prd", "PRD"), ("range", "RANGE"), ("stddev", "STDDEV"), ("wgtmean", "WGTMEAN"));
            if (v.B("cin")) print += $" CIN({Num(v.S("level"), "95")})";
            string within = NumList(v.S("within"), "");
            if (within != "") print += $" WCOC({within})";
            string by = v.Var("group") != null ? $" BY {v.Var("group")} (ASCENDING)" : "";
            return Join($"RATIO STATISTICS {v.Var("num")} WITH {v.Var("den")}{by}",
                Sub("MISSING=EXCLUDE"),
                Sub($"PRINT={(print.Trim() == "" ? "MEDIAN" : print.Trim())}"));
        });

        // ================= Analyze > Regression > Quantile =================
        yield return new DialogDef(Cmd.AnalyzeQuantile, "Quantile Regression", "Kantil Regresyon",
        [
            new VarBox("dep", "Target Variable", "Hedef Değişken", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("factors", "Factor(s)", "Faktör(ler)"),
            new VarBox("covs", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Field("quantiles", "Quantile values (separated by spaces)", "Kantil değerleri (boşlukla ayrılmış)", "0.5", Width: 160),
            new Sub("Criteria...", "Ölçütler...",
            [
                new Check("iid", "Assume errors are independent and identically distributed", "Hataların bağımsız ve özdeş dağıldığını varsay", true),
                new Radio("bandwidth", "Bandwidth Method", "Bant Genişliği Yöntemi",
                    [new("BOFINGER", "Bofinger", "Bofinger"), new("HALL_SHEATHER", "Hall-Sheather", "Hall-Sheather")], "BOFINGER"),
                new Field("level", "Confidence interval level (%)", "Güven aralığı düzeyi (%)", "95", Width: 60),
                new Check("intercept", "Include intercept", "Sabit terimi dahil et", true),
            ]),
            new Sub("Output...", "Çıktı...",
            [
                new Group("Print", "Yazdır", [new Check("covb", "Covariance matrix", "Kovaryans matrisi"), new Check("corb", "Correlation matrix", "Korelasyon matrisi")]),
                new Group("Save", "Kaydet", [new Check("pred", "Predicted values", "Tahmin değerleri"), new Check("resid", "Residuals", "Artıklar")]),
            ]),
        ], v =>
        {
            string spec = v.Var("dep")!;
            if (v.VarText("factors") != "") spec += $" BY {v.VarText("factors")}";
            if (v.VarText("covs") != "") spec += $" WITH {v.VarText("covs")}";
            string extra = Words(v, ("covb", "COVB"), ("corb", "CORB"));
            string print = extra == "" ? "PARAMETER" : $"PARAMETER {extra}";
            string save = Words(v, ("pred", "PRED"), ("resid", "RESID"));
            return Join($"QUANTILE REGRESSION {spec}",
                Sub($"CRITERIA QUANTILE={NumList(v.S("quantiles"), "0.5")} IID={(v.B("iid") ? "TRUE" : "FALSE")} BANDWIDTH={v.S("bandwidth")} CILEVEL={Num(v.S("level"), "95")}"),
                Sub($"MODEL INTERCEPT={(v.B("intercept") ? "TRUE" : "FALSE")}"),
                Sub($"PRINT {print}"),
                If(save != "", Sub($"SAVE {save}")));
        })
        {
            Validate = v => v.VarText("factors") != "" || v.VarText("covs") != "" ? null
                : Loc.T("Select at least one factor or covariate.", "En az bir faktör veya ortak değişken seçin."),
        };

        // ================= Analyze > Forecasting > Seasonal Decomposition =================
        yield return new DialogDef(Cmd.AnalyzeSeason, "Seasonal Decomposition", "Mevsimsel Ayrıştırma",
        [
            new VarBox("vars", "Variable(s)", "Değişken(ler)", NumericOnly: true, Min: 1),
            new Field("period", "Periodicity", "Periyot", "12", Required: true, Width: 60),
            new Radio("model", "Model Type", "Model Türü", [new("MULTIPLICATIVE", "Multiplicative", "Çarpımsal"), new("ADDITIVE", "Additive", "Toplamsal")], "MULTIPLICATIVE"),
            new Radio("ma", "Moving Average Weight", "Hareketli Ortalama Ağırlığı",
                [new("CENTERED", "Endpoints weighted by .5", "Uç noktalar .5 ağırlıklı"), new("EQUAL", "All points equal", "Tüm noktalar eşit")], "CENTERED"),
        ], v => Join($"SEASON VARIABLES={v.VarText("vars")}",
            Sub($"MODEL={v.S("model")}"),
            Sub($"MA={v.S("ma")}"),
            Sub($"PERIOD={Num(v.S("period"), "12")}")))
        {
            Validate = v => int.TryParse(v.S("period"), out int pe) && pe >= 2 ? null : Loc.T("The periodicity must be an integer of at least 2.", "Periyot en az 2 olan bir tamsayı olmalıdır."),
        };
    }
}

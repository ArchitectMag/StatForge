using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Generalized Linear Models, Define Date and Time, Sequence Charts.</summary>
    private static IEnumerable<DialogDef> GenlinAndDateDialogs()
    {
        // ================= Analyze > Generalized Linear Models > Generalized Linear Models =================
        yield return new DialogDef(Cmd.AnalyzeGenlin, "Generalized Linear Models", "Genelleştirilmiş Doğrusal Modeller",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            new VarBox("trials", "Number of Trials (binomial events/trials)", "Deneme Sayısı (binom olay/deneme)", Multi: false, NumericOnly: true),
            new VarBox("factors", "Factors", "Faktörler"),
            new VarBox("covs", "Covariates", "Ortak Değişkenler", NumericOnly: true),
            new Radio("dist", "Distribution", "Dağılım",
            [
                new("NORMAL", "Normal", "Normal"), new("BINOMIAL", "Binomial", "Binom"), new("POISSON", "Poisson", "Poisson"),
                new("GAMMA", "Gamma", "Gamma"), new("IGAUSS", "Inverse Gaussian", "Ters Gauss"), new("NEGBIN", "Negative binomial", "Negatif binom"),
            ], "NORMAL"),
            new Radio("link", "Link Function", "Bağlantı Fonksiyonu",
            [
                new("DEFAULT", "Default for distribution", "Dağılımın varsayılanı"), new("IDENTITY", "Identity", "Özdeşlik"), new("LOG", "Log", "Log"),
                new("LOGIT", "Logit", "Logit"), new("PROBIT", "Probit", "Probit"), new("CLOGLOG", "Complementary log-log", "Tümleyen log-log"),
            ], "DEFAULT"),
            new Sub("Response...", "Yanıt...",
            [
                new Radio("reference", "Reference Category (binary response)", "Referans Kategori (ikili yanıt)",
                    [new("LAST", "Last (default)", "Son (varsayılan)"), new("FIRST", "First", "İlk")], "LAST"),
                new Field("nbk", "Negative binomial parameter (empty = estimate)", "Negatif binom parametresi (boş = kestir)", "1", Width: 60),
            ]),
            new Sub("Estimation...", "Kestirim...",
            [
                new Radio("scale", "Scale Parameter Method", "Ölçek Parametresi Yöntemi",
                    [new("MLE", "Maximum likelihood estimate", "En çok olabilirlik kestirimi"), new("DEVIANCE", "Deviance", "Sapma"), new("PEARSON", "Pearson chi-square", "Pearson ki-kare")], "MLE"),
                new Radio("covb", "Covariance Matrix", "Kovaryans Matrisi", [new("MODEL", "Model-based estimator", "Model tabanlı kestirici"), new("ROBUST", "Robust estimator", "Dayanıklı kestirici")], "MODEL"),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "100", Width: 60),
                new Check("intercept", "Include intercept in model", "Modele sabit terimi dahil et", true),
            ]),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Radio("analysis", "Analysis Type", "Analiz Türü", [new("WALD", "Type III, Wald chi-square", "Tip III, Wald ki-kare"), new("LR", "Type III, likelihood ratio", "Tip III, olabilirlik oranı")], "WALD"),
                new Field("level", "Confidence interval level (%)", "Güven aralığı düzeyi (%)", "95", Width: 60),
                new Group("Print", "Yazdır",
                [
                    new Check("exp", "Include exponential parameter estimates", "Üstel parametre kestirimlerini ekle"),
                    new Check("covbp", "Covariance matrix for parameter estimates", "Parametre kestirimleri kovaryans matrisi"),
                    new Check("corbp", "Correlation matrix for parameter estimates", "Parametre kestirimleri korelasyon matrisi"),
                ], Horizontal: false),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("meanpred", "Predicted value of mean of response", "Yanıt ortalamasının tahmin değeri"),
                new Check("xbpred", "Predicted value of linear predictor", "Doğrusal yordayıcının tahmin değeri"),
                new Check("resid", "Raw residual", "Ham artık"),
                new Check("pearsonresid", "Pearson residual", "Pearson artığı"),
                new Check("devresid", "Deviance residual", "Sapma artığı"),
            ]),
        ], v =>
        {
            string dist = v.S("dist");
            string spec = v.Var("dep")!;
            if (dist == "BINOMIAL" && v.S("reference") == "FIRST" && v.Var("trials") == null) spec += " (REFERENCE=FIRST)";
            if (dist == "BINOMIAL" && v.Var("trials") is { } tr) spec += $" OF {tr}";
            if (v.VarText("factors") != "") spec += $" BY {v.VarText("factors")}";
            if (v.VarText("covs") != "") spec += $" WITH {v.VarText("covs")}";
            string effects = string.Join(" ", new[] { v.VarText("factors"), v.VarText("covs") }.Where(x => x != ""));
            string distText = dist == "NEGBIN" ? (v.S("nbk").Trim() == "" ? "NEGBIN(MLE)" : $"NEGBIN({Num(v.S("nbk"), "1")})") : dist;
            string link = v.S("link") == "DEFAULT" ? "" : $" LINK={v.S("link")}";
            string save = Words(v, ("meanpred", "MEANPRED"), ("xbpred", "XBPRED"), ("resid", "RESID"), ("pearsonresid", "PEARSONRESID"), ("devresid", "DEVIANCERESID"));
            string extra = Words(v, ("covbp", "COVB"), ("corbp", "CORB"));
            return Join($"GENLIN {spec}",
                Sub($"MODEL {effects}{(effects == "" ? "" : " ")}INTERCEPT={(v.B("intercept") ? "YES" : "NO")} DISTRIBUTION={distText}{link}"),
                Sub($"CRITERIA SCALE={v.S("scale")} COVB={v.S("covb")} MAXITERATIONS={Num(v.S("iter"), "100")} ANALYSISTYPE=3({v.S("analysis")}) CILEVEL={Num(v.S("level"), "95")}"),
                Sub($"PRINT CPS DESCRIPTIVES MODELINFO FIT SUMMARY SOLUTION{(v.B("exp") ? " EXPONENTIATED" : "")}{(extra == "" ? "" : " " + extra)}"),
                If(save != "", Sub($"SAVE {save}")));
        })
        {
            Validate = v =>
            {
                if (v.S("link") is "LOGIT" or "PROBIT" or "CLOGLOG" && v.S("dist") != "BINOMIAL")
                    return Loc.T("The logit, probit and complementary log-log links need the binomial distribution.", "Logit, probit ve tümleyen log-log bağlantıları binom dağılımı gerektirir.");
                if (v.S("dist") != "BINOMIAL" && v.Var("trials") != null)
                    return Loc.T("Number of trials can only be used with the binomial distribution.", "Deneme sayısı yalnızca binom dağılımıyla kullanılabilir.");
                if (v.S("dist") == "BINOMIAL" && v.Var("trials") == null && v.Dataset is { } ds && v.Var("dep") is { } dn && ds.Find(dn) is { } dv)
                {
                    var col = dv.IsNumeric ? ds.GetNumeric(dv).Values.Where(x => !double.IsNaN(x)).Select(x => (object)x) : ds.GetString(dv).Values.Select(x => (object)x.Trim());
                    if (col.Distinct().Count() != 2) return Loc.T("A binomial dependent variable needs exactly two values, or a number-of-trials variable.", "Binom bağımlı değişkenin tam olarak iki değeri olmalı ya da bir deneme sayısı değişkeni seçilmeli.");
                }
                return null;
            },
        };

        // ================= Data > Define Date and Time =================
        yield return new DialogDef(Cmd.DataDefineDates, "Define Dates", "Tarihleri Tanımla",
        [
            new Radio("cases", "Cases Are", "Vakalar",
            [
                new("YEAR", "Years", "Yıllar"), new("YQ", "Years, quarters", "Yıllar, çeyrekler"), new("YM", "Years, months", "Yıllar, aylar"),
                new("WD", "Weeks, days", "Haftalar, günler"), new("DH", "Days, hours", "Günler, saatler"), new("CYCLE", "Cycles, periods", "Döngüler, dönemler"),
            ], "YM"),
            new Field("first", "First case: year / week / day / cycle", "İlk vaka: yıl / hafta / gün / döngü", "2000", Width: 80),
            new Field("second", "First case: quarter / month / day / hour / period", "İlk vaka: çeyrek / ay / gün / saat / dönem", "1", Width: 80),
            new Field("period", "Periodicity (days per week, periods per cycle)", "Periyot (haftadaki gün, döngüdeki dönem)", "7", Width: 80),
        ], v =>
        {
            string a = Num(v.S("first"), "1"), b = Num(v.S("second"), "1"), pe = Num(v.S("period"), "7");
            return v.S("cases") switch
            {
                "YEAR" => Join($"DATE YEAR {a}"),
                "YQ" => Join($"DATE YEAR {a} QUARTER {b}"),
                "WD" => Join($"DATE WEEK {a} DAY {b} {pe}"),
                "DH" => Join($"DATE DAY {a} HOUR {(b == "1" ? "0" : b)}"),
                "CYCLE" => Join($"DATE CYCLE {a} OBS {b} {pe}"),
                _ => Join($"DATE YEAR {a} MONTH {b}"),
            };
        });

        // ================= Analyze > Forecasting > Sequence Charts =================
        yield return new DialogDef(Cmd.AnalyzeSequenceCharts, "Sequence Charts", "Sıra Grafikleri",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new VarBox("id", "Time Axis Labels", "Zaman Ekseni Etiketleri", Multi: false, NumericOnly: true),
            new Group("Transform", "Dönüştür", [new Check("ln", "Natural log transform", "Doğal log dönüşümü"), new Check("diff", "Difference", "Fark")]),
            new Field("diffn", "Difference order", "Fark derecesi", "1", Width: 60),
            new Check("onechart", "One chart per variable", "Her değişken için ayrı grafik"),
        ], v => Join($"TSPLOT VARIABLES={v.VarText("vars")}",
            If(v.Var("id") != null, Sub($"ID={v.Var("id")}")),
            v.B("ln") ? Sub("LN") : Sub("NOLOG"),
            If(v.B("diff"), Sub($"DIFF={Num(v.S("diffn"), "1")}")),
            Sub($"FORMAT {(v.B("onechart") ? "NOJOIN" : "JOIN")}")));
    }
}

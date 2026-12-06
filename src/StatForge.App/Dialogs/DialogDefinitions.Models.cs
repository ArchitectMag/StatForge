using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Multinomial / ordinal regression, weight estimation, 2SLS, life tables, Cox regression, distances and kappa.</summary>
    private static IEnumerable<DialogDef> ModelDialogs()
    {
        // ================= Analyze > Regression > Multinomial Logistic =================
        yield return new DialogDef(Cmd.AnalyzeMultinomial, "Multinomial Logistic Regression", "Çok Terimli Lojistik Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, Min: 1),
            new Radio("base", "Reference Category", "Başvuru Kategorisi", [new("LAST", "Last category", "Son kategori"), new("FIRST", "First category", "İlk kategori")], "LAST"),
            new VarBox("factor", "Factor(s)", "Faktör(ler)"),
            new VarBox("cov", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("cps", "Case processing summary", "Vaka işleme özeti", true),
                new Group("Model", "Model",
                [
                    new Check("summary", "Pseudo R-square", "Sözde R-kare", true), new Check("mfi", "Model fitting information", "Model uyum bilgisi", true),
                    new Check("classtable", "Classification table", "Sınıflandırma tablosu"), new Check("fit", "Goodness-of-fit", "Uyum iyiliği"),
                ]),
                new Group("Parameters", "Parametreler",
                    [new Check("parameter", "Estimates", "Tahminler", true), new Check("lrt", "Likelihood ratio tests", "Olabilirlik oranı testleri", true)]),
                new Field("cin", "Confidence Interval (%)", "Güven Aralığı (%)", "95", Width: 60),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("estprob", "Estimated response probabilities", "Tahmini yanıt olasılıkları"), new Check("predcat", "Predicted category", "Tahmin edilen kategori"),
                new Check("pcprob", "Predicted category probability", "Tahmin edilen kategori olasılığı"), new Check("acprob", "Actual category probability", "Gerçek kategori olasılığı"),
            ]),
        ], v =>
        {
            string print = Words(v, ("classtable", "CLASSTABLE"), ("fit", "FIT"), ("parameter", "PARAMETER"), ("summary", "SUMMARY"), ("lrt", "LRT"), ("cps", "CPS"), ("mfi", "MFI"));
            string save = Words(v, ("estprob", "ESTPROB"), ("predcat", "PREDCAT"), ("pcprob", "PCPROB"), ("acprob", "ACPROB"));
            string spec = $"NOMREG {v.Var("dep")} (BASE={v.S("base")} ORDER=ASCENDING)"
                + (v.Vars("factor").Count > 0 ? $" BY {v.VarText("factor")}" : "") + (v.Vars("cov").Count > 0 ? $" WITH {v.VarText("cov")}" : "");
            return Join(spec,
                Sub($"CRITERIA CIN({Percent(v.S("cin"))}) DELTA(0) MXITER(100) MXSTEP(5) CHKSEP(20) LCONVERGE(0) PCONVERGE(0.000001) SINGULAR(0.00000001)"),
                Sub("INTERCEPT=INCLUDE"),
                Sub($"PRINT={(print == "" ? "NONE" : print)}"),
                If(save != "", Sub($"SAVE {save}")));
        })
        {
            Validate = v => v.Vars("factor").Count + v.Vars("cov").Count > 0 ? null : Loc.T("Specify at least one factor or covariate.", "En az bir faktör veya ortak değişken belirtin."),
        };

        // ================= Analyze > Regression > Ordinal =================
        yield return new DialogDef(Cmd.AnalyzeOrdinal, "Ordinal Regression", "Sıralı Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, Min: 1),
            new VarBox("factor", "Factor(s)", "Faktör(ler)"),
            new VarBox("cov", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Sub("Options...", "Seçenekler...",
            [
                new Radio("link", "Link", "Bağlantı",
                [
                    new("LOGIT", "Logit", "Logit"), new("PROBIT", "Probit", "Probit"), new("CLOGLOG", "Complementary Log-log", "Tümleyen log-log"),
                    new("NLOGLOG", "Negative Log-log", "Negatif log-log"), new("CAUCHIT", "Cauchit", "Cauchit"),
                ], "LOGIT"),
                new Field("cin", "Confidence interval (%)", "Güven aralığı (%)", "95", Width: 60),
            ]),
            new Sub("Output...", "Çıktı...",
            [
                new Check("fit", "Goodness of fit statistics", "Uyum iyiliği istatistikleri", true), new Check("summary", "Summary statistics", "Özet istatistikler", true),
                new Check("parameter", "Parameter estimates", "Parametre tahminleri", true), new Check("tparallel", "Test of parallel lines", "Paralel çizgiler testi"),
                new Check("estprob", "Save estimated response probabilities", "Tahmini yanıt olasılıklarını kaydet"), new Check("predcat", "Save predicted category", "Tahmin edilen kategoriyi kaydet"),
            ]),
        ], v =>
        {
            string print = Words(v, ("fit", "FIT"), ("parameter", "PARAMETER"), ("summary", "SUMMARY"), ("tparallel", "TPARALLEL"));
            string save = Words(v, ("estprob", "ESTPROB"), ("predcat", "PREDCAT"));
            string spec = $"PLUM {v.Var("dep")}" + (v.Vars("factor").Count > 0 ? $" BY {v.VarText("factor")}" : "") + (v.Vars("cov").Count > 0 ? $" WITH {v.VarText("cov")}" : "");
            return Join(spec,
                Sub($"CRITERIA=CIN({Percent(v.S("cin"))}) DELTA(0) LCONVERGE(0) MXITER(100) MXSTEP(5) PCONVERGE(1.0E-6) SINGULAR(1.0E-8)"),
                Sub($"LINK={v.S("link")}"),
                Sub($"PRINT={(print == "" ? "SUMMARY" : print)}"),
                If(save != "", Sub($"SAVE={save}")));
        })
        {
            Validate = v => v.Vars("factor").Count + v.Vars("cov").Count > 0 ? null : Loc.T("Specify at least one factor or covariate.", "En az bir faktör veya ortak değişken belirtin."),
        };

        // ================= Analyze > Regression > Weight Estimation =================
        yield return new DialogDef(Cmd.AnalyzeWeightEstimation, "Weight Estimation", "Ağırlık Tahmini",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("ind", "Independent(s)", "Bağımsız(lar)", NumericOnly: true, Min: 1),
            new VarBox("source", "Weight Variable", "Ağırlık Değişkeni", Multi: false, NumericOnly: true, Min: 1),
            new Field("pfrom", "Power range: from", "Kuvvet aralığı: başlangıç", "-2", Width: 60),
            new Field("pto", "through", "bitiş", "2", Width: 60),
            new Field("pby", "by", "artış", "0.5", Width: 60),
            new Check("const", "Include constant in equation", "Denkleme sabit ekle", true),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("savew", "Save best weight as new variable", "En iyi ağırlığı yeni değişken olarak kaydet"),
                new Radio("print", "Display ANOVA and Estimates", "ANOVA ve Tahminleri Göster", [new("BEST", "For best power", "En iyi kuvvet için"), new("ALL", "For each power value", "Her kuvvet değeri için")], "BEST"),
            ]),
        ], v => Join($"WLS VARIABLES={v.Var("dep")} WITH {v.VarText("ind")}",
            Sub($"SOURCE={v.Var("source")}"),
            Sub($"POWER={Num(v.S("pfrom"), "-2")} TO {Num(v.S("pto"), "2")} BY {Num(v.S("pby"), "0.5")}"),
            Sub(v.B("const") ? "CONSTANT" : "NOCONSTANT"),
            If(v.B("savew"), Sub("SAVE WEIGHT")),
            Sub($"PRINT={v.S("print")}")))
        {
            Validate = v => double.TryParse(v.S("pby"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double by) && by > 0
                ? null : Loc.T("The power increment must be a positive number.", "Kuvvet artışı pozitif bir sayı olmalıdır."),
        };

        // ================= Analyze > Regression > 2-Stage Least Squares =================
        yield return new DialogDef(Cmd.Analyze2Sls, "Two-Stage Least Squares", "İki Aşamalı En Az Kareler",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("ind", "Explanatory", "Açıklayıcı", NumericOnly: true, Min: 1),
            new VarBox("inst", "Instrumental", "Araç", NumericOnly: true, Min: 1),
            new Check("const", "Include constant in equation", "Denkleme sabit ekle", true),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("pred", "Save predicted", "Tahmin edilenleri kaydet"), new Check("resid", "Save residuals", "Artıkları kaydet"),
                new Check("cov", "Display covariance of parameters", "Parametrelerin kovaryansını göster"),
            ]),
        ], v =>
        {
            string save = Words(v, ("pred", "PRED"), ("resid", "RESID"));
            return Join($"2SLS {v.Var("dep")} WITH {v.VarText("ind")}",
                Sub($"INSTRUMENTS {v.VarText("inst")}"),
                Sub(v.B("const") ? "CONSTANT" : "NOCONSTANT"),
                If(v.B("cov"), Sub("PRINT=COV")),
                If(save != "", Sub($"SAVE {save}")));
        })
        {
            Validate = v => v.Vars("inst").Count + (v.B("const") ? 1 : 0) >= v.Vars("ind").Count + (v.B("const") ? 1 : 0)
                ? null : Loc.T("There must be at least as many instrumental variables as explanatory variables.", "Açıklayıcı değişken sayısı kadar araç değişken olmalıdır."),
        };

        // ================= Analyze > Survival > Life Tables =================
        yield return new DialogDef(Cmd.AnalyzeLifeTables, "Life Tables", "Yaşam Tabloları",
        [
            new VarBox("var", "Time", "Zaman", Multi: false, NumericOnly: true, Min: 1),
            new Field("thru", "Display Time Intervals: 0 through", "Zaman Aralıkları: 0'dan", "50", Required: true, Width: 60),
            new Field("by", "by", "adım", "10", Required: true, Width: 60),
            new VarBox("status", "Status", "Durum", Multi: false, NumericOnly: true, Min: 1),
            new Field("event", "Value indicating event has occurred", "Olayın gerçekleştiğini gösteren değer", "1", Required: true, Width: 80),
            new VarBox("factor", "First-order Factor", "Birinci Derece Faktör", Multi: false, NumericOnly: true),
            new Field("fmin", "Factor minimum", "Faktör en küçük", "1", Width: 60),
            new Field("fmax", "Factor maximum", "Faktör en büyük", "3", Width: 60),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("table", "Life table(s)", "Yaşam tablo(lar)ı", true),
                new Group("Plot", "Grafik",
                [
                    new Check("psurv", "Survival", "Sağkalım"), new Check("plog", "Log survival", "Log sağkalım"), new Check("phaz", "Hazard", "Tehlike"),
                    new Check("pdens", "Density", "Yoğunluk"), new Check("poms", "One minus survival", "Bir eksi sağkalım"),
                ]),
                new Check("compare", "Compare levels of first-order factor", "Birinci derece faktör düzeylerini karşılaştır"),
            ]),
        ], v =>
        {
            string plots = Words(v, ("psurv", "SURVIVAL"), ("plog", "LOGSURV"), ("phaz", "HAZARD"), ("pdens", "DENSITY"), ("poms", "OMS"));
            bool hasFactor = v.Var("factor") != null;
            string by = hasFactor ? $" BY {v.Var("factor")}({Num(v.S("fmin"), "1")} {Num(v.S("fmax"), "3")})" : "";
            return Join($"SURVIVAL TABLE={v.Var("var")}{by}",
                Sub($"INTERVAL=THRU {Num(v.S("thru"), "50")} BY {Num(v.S("by"), "10")}"),
                Sub($"STATUS={v.Var("status")}({Num(v.S("event"), "1")})"),
                Sub($"PRINT={(v.B("table") ? "TABLE" : "NOTABLE")}"),
                If(plots != "", Sub($"PLOTS ({plots})={v.Var("var")}{(hasFactor ? $" BY {v.Var("factor")}" : "")}")),
                If(hasFactor && v.B("compare"), Sub($"COMPARE={v.Var("var")} BY {v.Var("factor")}")));
        })
        {
            Validate = v => double.TryParse(v.S("by"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double by) && by > 0
                ? null : Loc.T("The interval width must be a positive number.", "Aralık genişliği pozitif bir sayı olmalıdır."),
        };

        // ================= Analyze > Survival > Cox Regression =================
        yield return new DialogDef(Cmd.AnalyzeCox, "Cox Regression", "Cox Regresyonu",
        [
            new VarBox("var", "Time", "Zaman", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("status", "Status", "Durum", Multi: false, NumericOnly: true, Min: 1),
            new Field("event", "Value indicating event has occurred", "Olayın gerçekleştiğini gösteren değer", "1", Required: true, Width: 80),
            new VarBox("cov", "Covariates", "Ortak Değişkenler", Min: 1),
            new VarBox("catv", "Categorical Covariates", "Kategorik Ortak Değişkenler"),
            new VarBox("strata", "Strata", "Katmanlar", Multi: false),
            new Radio("ref", "Reference Category (Indicator)", "Başvuru Kategorisi (Gösterge)", [new("LAST", "Last", "Son"), new("FIRST", "First", "İlk")], "LAST"),
            new Sub("Options...", "Seçenekler...",
            [
                new Check("ci", "CI for exp(B)", "exp(B) için GA"), new Field("cilevel", "Level (%)", "Düzey (%)", "95", Width: 60),
                new Check("baseline", "Display baseline function", "Temel fonksiyonu göster"),
            ]),
            new Sub("Plots...", "Grafikler...",
            [
                new Check("psurv", "Survival", "Sağkalım"), new Check("phaz", "Hazard", "Tehlike"),
                new Check("plml", "Log minus log", "Log eksi log"), new Check("poms", "One minus survival", "Bir eksi sağkalım"),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("ssurv", "Survival function", "Sağkalım fonksiyonu"), new Check("shaz", "Hazard function", "Tehlike fonksiyonu"),
                new Check("slml", "Log minus log survival function", "Log eksi log sağkalım fonksiyonu"), new Check("sxb", "X*Beta", "X*Beta"),
            ]),
        ], v =>
        {
            var cov = v.Vars("cov");
            var cats = v.Vars("catv").Where(c => cov.Contains(c)).ToList();
            string plot = Words(v, ("psurv", "SURVIVAL"), ("phaz", "HAZARD"), ("plml", "LML"), ("poms", "OMS"));
            string save = Words(v, ("ssurv", "SURVIVAL"), ("shaz", "HAZARD"), ("slml", "LML"), ("sxb", "XBETA"));
            var print = new List<string>();
            if (v.B("ci")) print.Add($"CI({Percent(v.S("cilevel"))})");
            if (v.B("baseline")) print.Add("BASELINE");
            return Join($"COXREG {v.Var("var")}",
                Sub($"STATUS={v.Var("status")}({Num(v.S("event"), "1")})"),
                If(v.Var("strata") != null, Sub($"STRATA={v.Var("strata")}")),
                If(cats.Count > 0, Sub($"CATEGORICAL={string.Join(" ", cats)}")),
                string.Join("\n", cats.Select(c => Sub($"CONTRAST ({c})=Indicator{(v.S("ref") == "FIRST" ? "(1)" : "")}"))),
                Sub($"METHOD=ENTER {v.VarText("cov")}"),
                If(plot != "", Sub($"PLOT {plot}")),
                If(print.Count > 0, Sub($"PRINT={string.Join(" ", print)}")),
                If(save != "", Sub($"SAVE={save}")),
                Sub("CRITERIA=PIN(.05) POUT(.10) ITERATE(20)"));
        });

        // ================= Analyze > Correlate > Distances =================
        yield return new DialogDef(Cmd.AnalyzeDistances, "Distances", "Uzaklıklar",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new VarBox("label", "Label Cases by", "Vakaları Etiketle", Multi: false),
            new Radio("view", "Compute Distances", "Uzaklıkları Hesapla", [new("CASE", "Between cases", "Vakalar arasında"), new("VARIABLE", "Between variables", "Değişkenler arasında")], "CASE"),
            new Radio("measure", "Measure", "Ölçü",
            [
                new("EUCLID", "Euclidean distance", "Öklid uzaklığı"), new("SEUCLID", "Squared Euclidean distance", "Kareli Öklid uzaklığı"),
                new("BLOCK", "Block", "Blok"), new("CHEBYCHEV", "Chebychev", "Chebychev"),
                new("COSINE", "Cosine (similarity)", "Kosinüs (benzerlik)"), new("CORRELATION", "Pearson correlation (similarity)", "Pearson korelasyonu (benzerlik)"),
            ], "EUCLID"),
            new Radio("std", "Standardize", "Standartlaştır",
            [
                new("NONE", "None", "Hiçbiri"), new("Z", "Z scores", "Z puanları"), new("RANGE", "Range -1 to 1", "Aralık -1 ile 1"), new("RESCALE", "Range 0 to 1", "Aralık 0 ile 1"),
                new("MAX", "Maximum magnitude of 1", "En büyük büyüklük 1"), new("MEAN", "Mean of 1", "Ortalama 1"), new("SD", "Standard deviation of 1", "Standart sapma 1"),
            ], "NONE"),
        ], v => Join($"PROXIMITIES {v.VarText("vars")}",
            Sub($"VIEW={v.S("view")}"),
            Sub($"MEASURE={v.S("measure")}"),
            Sub($"STANDARDIZE={(v.S("view") == "CASE" ? "VARIABLE" : "CASE")} {v.S("std")}"),
            Sub("PRINT PROXIMITIES"),
            If(v.Var("label") != null && v.S("view") == "CASE", Sub($"ID={v.Var("label")}"))))
        {
            Validate = v => v.S("view") == "VARIABLE" && v.Vars("vars").Count < 2
                ? Loc.T("Distances between variables need at least two variables.", "Değişkenler arası uzaklık için en az iki değişken gerekir.") : null,
        };

        // ================= Analyze > Scale > Weighted Kappa =================
        yield return new DialogDef(Cmd.AnalyzeWeightedKappa, "Weighted Kappa", "Ağırlıklı Kappa",
        [
            new VarBox("vars", "Ratings", "Derecelendirmeler", Min: 2),
            new Radio("weighting", "Weighting", "Ağırlıklandırma", [new("LINEAR", "Linear", "Doğrusal"), new("QUADRATIC", "Quadratic", "Karesel")], "LINEAR"),
            new Field("ci", "Asymptotic confidence level (%)", "Asimptotik güven düzeyi (%)", "95", Width: 60),
            new Check("tab", "Display tabulation", "Çapraz tabloyu göster"),
        ], v => Join($"WEIGHTED KAPPA VARIABLES={v.VarText("vars")}",
            Sub("MISSING SCOPE=TABLE CLASSMISSING=EXCLUDE"),
            Sub($"CRITERIA WEIGHTING={v.S("weighting")} ASYMPTOTIC_CILEVEL={Percent(v.S("ci"))}"),
            If(v.B("tab"), Sub("PRINT TABULATION"))));

        // ================= Analyze > Scale > Fleiss Multirater Kappa =================
        yield return new DialogDef(Cmd.AnalyzeFleissKappa, "Fleiss Multiple Rater Kappa", "Fleiss Çok Değerlendiricili Kappa",
        [
            new VarBox("vars", "Raters", "Değerlendiriciler", Min: 2),
            new Field("ci", "Asymptotic confidence level (%)", "Asimptotik güven düzeyi (%)", "95", Width: 60),
            new Check("category", "Display agreement on individual categories", "Kategori bazında uyumu göster"),
        ], v => Join($"FLEISS MULTIRATER KAPPA {v.VarText("vars")}",
            Sub("MISSING CLASSMISSING=EXCLUDE"),
            Sub($"CRITERIA ASYMPTOTIC_CILEVEL={Percent(v.S("ci"))}"),
            If(v.B("category"), Sub("PRINT CATEGORY"))));
    }
}

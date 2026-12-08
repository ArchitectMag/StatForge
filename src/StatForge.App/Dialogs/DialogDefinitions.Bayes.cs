using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Bayesian Statistics and Analyze > Classify > ROC Analysis.</summary>
    private static IEnumerable<DialogDef> BayesRocDialogs()
    {
        static Radio Analysis() => new("analysis", "Bayesian Analysis", "Bayesci Analiz",
            [new("BOTH", "Use both methods", "Her iki yöntem"), new("POSTERIOR", "Characterize posterior distribution", "Sonsal dağılımı tanımla"), new("BAYESFACTOR", "Estimate Bayes factor", "Bayes faktörünü kestir")], "BOTH");
        static Field Ci() => new("ci", "Credible interval (%)", "Güvenilir aralık (%)", "95", Width: 50);
        static string Criteria(Values v) => Sub($"CRITERIA CILEVEL={Percent(v.S("ci"))}");
        static string? CiValid(Values v) => double.TryParse(v.S("ci").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && d > 0 && d < 100
            ? null : Loc.T("The credible interval must be between 0 and 100.", "Güvenilir aralık 0 ile 100 arasında olmalıdır.");

        yield return new DialogDef(Cmd.AnalyzeBayesOneSample, "Bayesian One Sample Inference: Normal", "Bayesci Tek Örneklem Çıkarımı: Normal",
        [
            new VarBox("vars", "Test Variable(s)", "Test Değişken(ler)i", NumericOnly: true, Min: 1),
            Analysis(),
            new Field("null", "Null test value", "Sıfır test değeri", "0", Width: 60),
            Ci(),
        ], v => Join("BAYES ONESAMPLE: Normal",
            Sub("MISSING SCOPE=ANALYSIS"),
            Criteria(v),
            Sub($"INFERENCE DISTRIBUTION=NORMAL VARIABLES={v.VarText("vars")} ANALYSIS={v.S("analysis")} NULLVALUE={Num(v.S("null"), "0")}"),
            Sub("PRIOR VARDIST=DIFFUSE MEANDIST=DIFFUSE")))
        { Validate = CiValid };

        yield return new DialogDef(Cmd.AnalyzeBayesBinomial, "Bayesian One Sample Inference: Binomial", "Bayesci Tek Örneklem Çıkarımı: Binom",
        [
            new VarBox("vars", "Test Variable(s)", "Test Değişken(ler)i", Min: 1),
            Analysis(),
            new Field("success", "Success category (value; blank: first category)", "Başarı kategorisi (değer; boş: ilk kategori)", "", Width: 80),
            new Field("null", "Null proportion", "Sıfır oranı", "0.5", Width: 60),
            Ci(),
        ], v => Join("BAYES ONESAMPLE: Binomial",
            Sub("MISSING SCOPE=ANALYSIS"),
            Criteria(v),
            Sub($"INFERENCE DISTRIBUTION=BINOMIAL VARIABLES={v.VarText("vars")} ANALYSIS={v.S("analysis")} NULLVALUE={Num(v.S("null"), "0.5")} " +
                (v.S("success").Trim().Length > 0 ? $"SUCCESS=LEVEL({(double.TryParse(v.S("success").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? v.S("success").Trim() : Quote(v.S("success").Trim()))})" : "SUCCESS=FIRST"))))
        {
            Validate = v => double.TryParse(v.S("null").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double p0) && p0 > 0 && p0 < 1
                ? CiValid(v) : Loc.T("The null proportion must be between 0 and 1.", "Sıfır oranı 0 ile 1 arasında olmalıdır."),
        };

        yield return new DialogDef(Cmd.AnalyzeBayesRelated, "Bayesian Related Sample Inference: Normal", "Bayesci İlişkili Örneklem Çıkarımı: Normal",
        [
            new VarBox("v1", "Variable 1", "Değişken 1", NumericOnly: true, Min: 1),
            new VarBox("v2", "Variable 2 (paired in order)", "Değişken 2 (sırayla eşlenir)", NumericOnly: true, Min: 1),
            Analysis(),
            Ci(),
        ], v => Join("BAYES RELATED: Normal",
            Sub("MISSING SCOPE=ANALYSIS"),
            Criteria(v),
            Sub($"INFERENCE VARIABLES={v.VarText("v1")} WITH {v.VarText("v2")} (PAIRED) ANALYSIS={v.S("analysis")}"),
            Sub("PRIOR VARDIST=DIFFUSE MEANDIST=DIFFUSE")))
        {
            Validate = v => v.Vars("v1").Count != v.Vars("v2").Count ? Loc.T("Both lists need the same number of variables.", "İki listede aynı sayıda değişken olmalıdır.") : CiValid(v),
        };

        yield return new DialogDef(Cmd.AnalyzeBayesIndependent, "Bayesian Independent Sample Inference", "Bayesci Bağımsız Örneklem Çıkarımı",
        [
            new VarBox("vars", "Test Variable(s)", "Test Değişken(ler)i", NumericOnly: true, Min: 1),
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, Min: 1),
            new Group("Define Groups", "Grupları Tanımla",
            [
                new Field("g1", "Group 1", "Grup 1", "1", Width: 60),
                new Field("g2", "Group 2", "Grup 2", "2", Width: 60),
            ], Horizontal: true),
            Analysis(),
            new Check("equal", "Assume equal variances", "Eşit varyans varsay", true),
            Ci(),
        ], v =>
        {
            string G(string id) => double.TryParse(v.S(id).Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? v.S(id).Trim() : Quote(v.S(id).Trim());
            return Join("BAYES INDEPENDENT: Normal",
                Sub("MISSING SCOPE=ANALYSIS"),
                Criteria(v),
                Sub($"INFERENCE VARIABLES={v.VarText("vars")} ANALYSIS={v.S("analysis")} GROUP={v.VarText("group")} SELECT=LEVEL({G("g1")} {G("g2")})"),
                Sub($"PRIOR EQUALDATAVAR={(v.B("equal") ? "TRUE" : "FALSE")} VARDIST=DIFFUSE"),
                Sub("ESTBF COMPUTATION=ROUDER"));
        })
        {
            Validate = v => v.S("g1").Trim().Length == 0 || v.S("g2").Trim().Length == 0 ? Loc.T("Define both groups.", "İki grubu da tanımlayın.") : CiValid(v),
        };

        yield return new DialogDef(Cmd.AnalyzeBayesCorrelation, "Bayesian Pearson Correlation", "Bayesci Pearson Korelasyonu",
        [
            new VarBox("vars", "Test Variables", "Test Değişkenleri", NumericOnly: true, Min: 2),
            Analysis(),
            Ci(),
        ], v => Join("BAYES CORRELATION",
            Sub("MISSING SCOPE=PAIRWISE"),
            Criteria(v),
            Sub($"INFERENCE VARIABLES={v.VarText("vars")} ANALYSIS={v.S("analysis")}"),
            Sub("ESTBF COMPUTATION=JZS")))
        { Validate = CiValid };

        yield return new DialogDef(Cmd.AnalyzeBayesRegression, "Bayesian Linear Regression", "Bayesci Doğrusal Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("factors", "Factor(s)", "Faktör(ler)"),
            new VarBox("covs", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            Analysis(),
            Ci(),
        ], v => Join($"BAYES REGRESSION {v.VarText("dep")}" + (v.Vars("factors").Count > 0 ? $" BY {v.VarText("factors")}" : "") + (v.Vars("covs").Count > 0 ? $" WITH {v.VarText("covs")}" : ""),
            Criteria(v),
            Sub($"INFERENCE ANALYSIS={v.S("analysis")}"),
            Sub("PRIOR TYPE=REFERENCE"),
            Sub("ESTBF COMPUTATION=JZS")))
        {
            Validate = v => v.Vars("factors").Count + v.Vars("covs").Count == 0 ? Loc.T("Select at least one factor or covariate.", "En az bir faktör veya ortak değişken seçin.") : CiValid(v),
        };

        yield return new DialogDef(Cmd.AnalyzeBayesAnova, "Bayesian One-way ANOVA", "Bayesci Tek Yönlü ANOVA",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("factor", "Factor", "Faktör", Multi: false, Min: 1),
            Analysis(),
            Ci(),
        ], v => Join($"BAYES ANOVA {v.VarText("dep")} BY {v.VarText("factor")}",
            Criteria(v),
            Sub($"INFERENCE ANALYSIS={v.S("analysis")}"),
            Sub("PRIOR TYPE=REFERENCE"),
            Sub("ESTBF COMPUTATION=JZS")))
        { Validate = CiValid };

        // ================= Analyze > Classify > ROC Analysis =================
        yield return new DialogDef(Cmd.AnalyzeRocAnalysis, "ROC Analysis", "ROC Analizi",
        [
            new VarBox("tests", "Test Variable(s)", "Test Değişken(ler)i", NumericOnly: true, Min: 1),
            new VarBox("state", "State Variable", "Durum Değişkeni", Multi: false, Min: 1),
            new Field("value", "Value of state variable", "Durum değişkeninin değeri", "1", Required: true, Width: 60),
            new VarBox("group", "Grouping Variable (optional)", "Gruplama Değişkeni (isteğe bağlı)", Multi: false),
            new Check("pair", "Pairwise comparison of the test variables", "Test değişkenlerinin ikili karşılaştırması"),
            new Group("Display", "Görüntüle",
            [
                new Check("roc", "ROC curve", "ROC eğrisi", true),
                new Check("reference", "With diagonal reference line", "Köşegen referans çizgisiyle", true),
                new Check("pr", "Precision-recall curve", "Kesinlik-duyarlılık eğrisi"),
                new Check("classifier", "Classifier evaluation metrics", "Sınıflandırıcı değerlendirme ölçüleri", true),
                new Check("coord", "Coordinate points of the curves", "Eğrilerin koordinat noktaları"),
            ]),
            new Radio("testpos", "Test Direction", "Test Yönü", [new("LARGE", "Larger test result indicates more positive test", "Büyük değer daha pozitif"), new("SMALL", "Smaller test result indicates more positive test", "Küçük değer daha pozitif")], "LARGE"),
            new Field("ci", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 50),
        ], v =>
        {
            string value = double.TryParse(v.S("value").Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? v.S("value").Trim() : Quote(v.S("value").Trim());
            var curves = new List<string>();
            if (v.B("roc")) curves.Add(v.B("reference") ? "ROC(REFERENCE)" : "ROC");
            if (v.B("pr")) curves.Add("PR");
            string design = (v.B("pair") ? "PAIR=TRUE" : "PAIR=FALSE") + (v.Vars("group").Count > 0 ? $" GROUP={v.VarText("group")}" : "");
            return Join($"ROC ANALYSIS {v.VarText("tests")} BY {v.VarText("state")} ({value})",
                Sub("PLOT CURVE=" + (curves.Count == 0 ? "NONE" : string.Join(" ", curves))),
                Sub("PRINT SE=TRUE" + (v.B("coord") ? " COORDINATES=ROC" + (v.B("pr") ? " PR" : "") : "") + (v.B("classifier") ? " CLASSIFIER=TRUE" : "")),
                Sub($"CRITERIA CUTOFF=INCLUDE TESTPOS={v.S("testpos")} CI={Percent(v.S("ci"))} DISTRIBUTION=FREE"),
                Sub($"DESIGN {design}"),
                Sub("MISSING USERMISSING=EXCLUDE"));
        })
        {
            Validate = v => v.B("pair") && v.Vars("tests").Count < 2 ? Loc.T("Pairwise comparison needs at least two test variables.", "İkili karşılaştırma en az iki test değişkeni gerektirir.") : null,
        };
    }
}

using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Classify > Nearest Neighbor, Regression > Automatic Linear Modeling and Multiple Imputation.</summary>
    private static IEnumerable<DialogDef> MlImputationDialogs()
    {
        static bool IsInt(string s, int min) => int.TryParse(s.Trim(), out int v) && v >= min;
        static bool IsNum(string s, out double d) => double.TryParse(s.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);

        // ================= Analyze > Classify > Nearest Neighbor =================
        yield return new DialogDef(Cmd.AnalyzeKnn, "Nearest Neighbor Analysis", "En Yakın Komşu Analizi",
        [
            new VarBox("target", "Target (optional)", "Hedef (isteğe bağlı)", Multi: false),
            new VarBox("factors", "Features: Factors", "Özellikler: Faktörler"),
            new VarBox("covs", "Features: Covariates", "Özellikler: Ortak Değişkenler", NumericOnly: true),
            new Radio("neighbors", "Number of Nearest Neighbors (k)", "En Yakın Komşu Sayısı (k)",
                [new("FIXED", "Specify fixed k", "Sabit k belirt"), new("AUTO", "Automatically select k", "k'yı otomatik seç")], "FIXED"),
            new Group("", "",
            [
                new Field("k", "k", "k", "3", Width: 40),
                new Field("kmin", "Minimum", "En az", "3", Width: 40),
                new Field("kmax", "Maximum", "En fazla", "5", Width: 40),
            ], Horizontal: true),
            new Radio("metric", "Distance Computation", "Uzaklık Hesabı", [new("EUCLID", "Euclidean metric", "Öklid ölçüsü"), new("CITYBLOCK", "City block metric", "Şehir bloğu ölçüsü")], "EUCLID"),
            new Radio("features", "Features", "Özellikler", [new("ALL", "Use all features", "Tüm özellikleri kullan"), new("AUTO", "Perform feature selection", "Özellik seçimi yap")], "ALL"),
            new Check("rescale", "Normalize scale features", "Ölçek özelliklerini normalleştir", true),
            new Group("Partitions", "Bölümlendirme",
            [
                new Field("training", "Training %", "Eğitim %", "70", Width: 50),
                new Field("holdout", "Holdout %", "Test %", "30", Width: 50),
                new Field("folds", "V-fold cross-validation folds", "V-katlı çapraz doğrulama katı", "10", Width: 50),
            ], Horizontal: true),
            new Check("savepred", "Save predicted value or category", "Tahmin edilen değeri veya kategoriyi kaydet", true),
            new Check("savepart", "Save partition membership", "Bölüm üyeliğini kaydet"),
        ], v =>
        {
            string head = "KNN " + string.Join(" ", new[]
            {
                v.Vars("target").Count > 0 ? v.VarText("target") : "",
                v.Vars("factors").Count > 0 ? "BY " + v.VarText("factors") : "",
                v.Vars("covs").Count > 0 ? "WITH " + v.VarText("covs") : "",
            }.Where(x => x.Length > 0));
            bool hasTarget = v.Vars("target").Count > 0;
            string save = string.Join(" ", new[] { hasTarget && v.B("savepred") ? "PREDVAL" : "", v.B("savepart") ? "PARTITION" : "" }.Where(x => x.Length > 0));
            return Join(head,
                Sub($"RESCALE COVARIATE={(v.B("rescale") ? "ADJNORMALIZED" : "NONE")}"),
                Sub($"PARTITION TRAINING={v.S("training").Trim()} HOLDOUT={v.S("holdout").Trim()}"),
                Sub($"MODEL METRIC={v.S("metric")} FEATURES={(hasTarget ? v.S("features") : "ALL")} NEIGHBORS=" +
                    (hasTarget && v.S("neighbors") == "AUTO" ? $"AUTO(KMIN={v.S("kmin").Trim()} KMAX={v.S("kmax").Trim()})" : $"FIXED(K={v.S("k").Trim()})")),
                Sub("CRITERIA NUMFEATURES=AUTO PREDICTED=MEAN WEIGHTFEATURES=NO"),
                If(hasTarget && v.S("neighbors") == "AUTO" && v.S("features") != "AUTO", Sub($"CROSSVALIDATION FOLDS={v.S("folds").Trim()}")),
                Sub("MISSING USERMISSING=EXCLUDE"),
                Sub("PRINT CPS"),
                If(save.Length > 0, Sub("SAVE " + save)));
        })
        {
            Validate = v =>
            {
                if (v.Vars("factors").Count + v.Vars("covs").Count == 0) return Loc.T("Select at least one feature.", "En az bir özellik seçin.");
                if (!IsInt(v.S("k"), 1) || !IsInt(v.S("kmin"), 1) || !IsInt(v.S("kmax"), 1) || int.Parse(v.S("kmax").Trim()) < int.Parse(v.S("kmin").Trim()))
                    return Loc.T("Enter valid numbers of neighbors (minimum ≤ maximum).", "Geçerli komşu sayıları girin (en az ≤ en fazla).");
                if (!IsNum(v.S("training"), out double tr) || !IsNum(v.S("holdout"), out double ho) || tr <= 0 || ho < 0)
                    return Loc.T("Enter valid partition percentages.", "Geçerli bölüm yüzdeleri girin.");
                if (!IsInt(v.S("folds"), 2)) return Loc.T("The number of folds must be at least 2.", "Kat sayısı en az 2 olmalıdır.");
                return null;
            },
        };

        // ================= Analyze > Regression > Automatic Linear Modeling =================
        yield return new DialogDef(Cmd.AnalyzeAutoLinear, "Automatic Linear Modeling", "Otomatik Doğrusal Modelleme",
        [
            new VarBox("target", "Target", "Hedef", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("inputs", "Predictors (Inputs)", "Yordayıcılar (Girdiler)", Min: 1),
            new Check("adp", "Automatically prepare data", "Veriyi otomatik hazırla", true),
            new Radio("selection", "Model Selection Method", "Model Seçim Yöntemi",
                [new("FORWARDSTEPWISE", "Forward stepwise", "İleri adımsal"), new("BESTSUBSETS", "Best subsets", "En iyi alt kümeler"), new("NONE", "Include all predictors", "Tüm yordayıcıları dahil et")], "FORWARDSTEPWISE"),
            new Radio("criterion", "Criteria for Entry/Removal", "Giriş/Çıkarma Ölçütü",
                [new("AICC", "Information criterion (AICc)", "Bilgi ölçütü (AICc)"), new("F", "F statistics", "F istatistikleri"), new("ADJUSTEDRSQUARED", "Adjusted R-squared", "Düzeltilmiş R-kare")], "AICC"),
            new Field("conf", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 50),
            new Check("save", "Save predicted values", "Tahmin edilen değerleri kaydet"),
        ], v =>
        {
            string sel = v.S("selection");
            string crit = sel == "BESTSUBSETS"
                ? $" CRITERIA_BEST_SUBSETS={(v.S("criterion") == "F" ? "AICC" : v.S("criterion"))}"
                : sel == "FORWARDSTEPWISE" ? $" CRITERIA_FORWARD_STEPWISE={v.S("criterion")}" + (v.S("criterion") == "F" ? " PROBABILITY_ENTRY=0.05 PROBABILITY_REMOVAL=0.1" : "") : "";
            return Join("LINEAR",
                Sub($"FIELDS TARGET={v.VarText("target")} INPUTS={v.VarText("inputs")}"),
                Sub($"BUILD_OPTIONS OBJECTIVE=STANDARD USE_AUTO_DATA_PREPARATION={(v.B("adp") ? "TRUE" : "FALSE")} CONFIDENCE_LEVEL={Percent(v.S("conf"))} MODEL_SELECTION={sel}{crit}"),
                If(v.B("save"), Sub("SAVE PREDICTED_VALUES")));
        })
        {
            Validate = v => IsNum(v.S("conf"), out double c) && c > 0 && c < 100 ? null : Loc.T("The confidence level must be between 0 and 100.", "Güven düzeyi 0 ile 100 arasında olmalıdır."),
        };

        // ================= Analyze > Multiple Imputation > Analyze Patterns =================
        yield return new DialogDef(Cmd.AnalyzeMiPatterns, "Analyze Patterns", "Örüntüleri Çözümle",
        [
            new VarBox("vars", "Analyze Across Variables", "Çözümlenecek Değişkenler", Min: 2),
            new Check("overall", "Summary of missing values", "Eksik değer özeti", true),
            new Check("variables", "Variables with the highest frequency of missing values", "En sık eksik değeri olan değişkenler", true),
            new Check("patterns", "Patterns of missing values", "Eksik değer örüntüleri", true),
            new Group("", "",
            [
                new Field("maxvars", "Maximum number of variables displayed", "Gösterilecek en fazla değişken", "25", Width: 50),
                new Field("minpct", "Minimum percentage missing (%)", "En az eksik yüzdesi (%)", "10", Width: 50),
            ], Horizontal: true),
        ], v => Join($"MULTIPLE IMPUTATION {v.VarText("vars")}",
            Sub("IMPUTE METHOD=NONE"),
            Sub("MISSINGSUMMARIES " + string.Join(" ", new[]
            {
                v.B("overall") ? "OVERALL" : "",
                v.B("variables") ? $"VARIABLES(MAXVARS={v.S("maxvars").Trim()} MINPCTMISSING={Num(v.S("minpct"), "10")})" : "",
                v.B("patterns") ? "PATTERNS" : "",
            }.Where(x => x.Length > 0)))))
        {
            Validate = v =>
            {
                if (!v.B("overall") && !v.B("variables") && !v.B("patterns")) return Loc.T("Select at least one output.", "En az bir çıktı seçin.");
                if (!IsInt(v.S("maxvars"), 1) || !IsNum(v.S("minpct"), out double mp) || mp < 0 || mp > 100) return Loc.T("Enter valid display limits.", "Geçerli gösterim sınırları girin.");
                return null;
            },
        };

        // ================= Analyze > Multiple Imputation > Impute Missing Data Values =================
        yield return new DialogDef(Cmd.AnalyzeMiImpute, "Impute Missing Data Values", "Eksik Veri Değerlerini Ata",
        [
            new VarBox("vars", "Variables in Model", "Modeldeki Değişkenler", Min: 2),
            new Field("nimp", "Imputations", "Atama sayısı", "5", Width: 50),
            new Field("dataset", "Create a new dataset named", "Yeni veri kümesinin adı", "imputed", Width: 120),
            new Radio("method", "Imputation Method", "Atama Yöntemi",
                [new("AUTO", "Automatic", "Otomatik"), new("FCS", "Fully conditional specification (MCMC)", "Tam koşullu belirtim (MCMC)"), new("MONOTONE", "Monotone", "Monoton")], "AUTO"),
            new Field("maxiter", "Maximum iterations (FCS)", "En fazla yineleme (FCS)", "10", Width: 50),
            new Radio("scalemodel", "Model Type for Scale Variables", "Ölçek Değişkenleri için Model Türü",
                [new("LINEAR", "Linear regression", "Doğrusal regresyon"), new("PMM", "Predictive mean matching", "Tahmini ortalama eşleştirme")], "LINEAR"),
            new Check("descriptives", "Descriptive statistics for variables with imputed values", "Atanan değişkenler için betimleyici istatistikler"),
            new Check("iterations", "Save the FCS iteration history (dataset <name>_iter)", "FCS yineleme geçmişini kaydet (<ad>_iter veri kümesi)"),
        ], v =>
        {
            string ds = v.S("dataset").Trim();
            bool fcsHistory = v.B("iterations") && v.S("method") != "MONOTONE";
            return $"DATASET DECLARE {ds}.\n" + (fcsHistory ? $"DATASET DECLARE {ds}_iter.\n" : "") + Join($"MULTIPLE IMPUTATION {v.VarText("vars")}",
                Sub($"IMPUTE METHOD={v.S("method")} NIMPUTATIONS={v.S("nimp").Trim()}" + (v.S("method") == "MONOTONE" ? "" : $" MAXITER={v.S("maxiter").Trim()}") + $" SCALEMODEL={v.S("scalemodel")} INTERACTIONS=NONE MAXPCTMISSING=NONE MAXCASEDRAWS=50 MAXPARAMDRAWS=2"),
                Sub("MISSINGSUMMARIES NONE"),
                Sub("IMPUTATIONSUMMARIES MODELS" + (v.B("descriptives") ? " DESCRIPTIVES" : "")),
                Sub($"OUTFILE IMPUTATIONS={ds}" + (fcsHistory ? $" FCSITERATIONS={ds}_iter" : "")));
        })
        {
            Validate = v =>
            {
                if (!IsInt(v.S("nimp"), 1) || int.Parse(v.S("nimp").Trim()) > 100) return Loc.T("The number of imputations must be between 1 and 100.", "Atama sayısı 1 ile 100 arasında olmalıdır.");
                if (!IsInt(v.S("maxiter"), 1)) return Loc.T("Enter a valid maximum number of iterations.", "Geçerli bir en fazla yineleme sayısı girin.");
                if (!System.Text.RegularExpressions.Regex.IsMatch(v.S("dataset").Trim(), @"^[A-Za-z@][A-Za-z0-9_.@]*$")) return Loc.T("Enter a valid dataset name.", "Geçerli bir veri kümesi adı girin.");
                return null;
            },
        };
    }
}

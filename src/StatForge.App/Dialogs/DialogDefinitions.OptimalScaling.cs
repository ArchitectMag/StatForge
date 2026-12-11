using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Regression > Optimal Scaling (CATREG), Dimension Reduction > Optimal Scaling (CATPCA), Classify > Naive Bayes.</summary>
    private static IEnumerable<DialogDef> OptimalScalingDialogs()
    {
        static Opt[] Levels() =>
            [new("ORDI", "Ordinal", "Sıralı"), new("NOMI", "Nominal", "Sınıflayıcı"), new("NUME", "Numeric", "Sayısal")];
        static bool IsInt(string s, int min) => int.TryParse(s.Trim(), out int v) && v >= min;

        // ================= Analyze > Regression > Optimal Scaling (CATREG) =================
        yield return new DialogDef(Cmd.AnalyzeCatreg, "Categorical Regression", "Kategorik Regresyon",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            new VarBox("indep", "Independent Variable(s)", "Bağımsız Değişken(ler)", Min: 1),
            new Radio("deplevel", "Scaling level of the dependent variable", "Bağımlı değişkenin ölçekleme düzeyi", Levels(), "ORDI"),
            new Radio("indlevel", "Scaling level of the independent variables", "Bağımsız değişkenlerin ölçekleme düzeyi", Levels(), "ORDI"),
            new Check("corr", "Correlations of transformed variables", "Dönüştürülmüş değişkenlerin korelasyonları"),
            new Check("quant", "Category quantifications", "Kategori nicelleştirmeleri", true),
            new Check("savepred", "Save predicted values", "Tahmin edilen değerleri kaydet"),
            new Check("saveres", "Save residuals", "Artıkları kaydet"),
        ], v =>
        {
            string all = v.VarText("dep") + " " + v.VarText("indep");
            string print = "R COEFF ANOVA" + (v.B("corr") ? " CORR" : "") + (v.B("quant") ? $" QUANT({all})" : "");
            string save = string.Join(" ", new[] { v.B("savepred") ? "PRED" : "", v.B("saveres") ? "RES" : "" }.Where(x => x.Length > 0));
            return Join($"CATREG VARIABLES={all}",
                Sub($"ANALYSIS={v.VarText("dep")}(LEVEL={v.S("deplevel")}) WITH {v.VarText("indep")}(LEVEL={v.S("indlevel")})"),
                Sub("INITIAL=NUMERICAL"),
                Sub("MAXITER=100"),
                Sub("CRITITER=.00001"),
                Sub("PRINT=" + print),
                If(save.Length > 0, Sub("SAVE=" + save)));
        })
        {
            Validate = v => v.Vars("indep").Contains(v.Var("dep") ?? "") ? Loc.T("The dependent variable cannot also be an independent variable.", "Bağımlı değişken bağımsız değişken olarak da seçilemez.") : null,
        };

        // ================= Analyze > Dimension Reduction > Optimal Scaling (CATPCA) =================
        yield return new DialogDef(Cmd.AnalyzeCatpca, "Categorical Principal Components", "Kategorik Temel Bileşenler",
        [
            new VarBox("vars", "Analysis Variables", "Analiz Değişkenleri", Min: 2),
            new Radio("level", "Optimal scaling level", "En iyi ölçekleme düzeyi", Levels(), "ORDI"),
            new Field("dim", "Dimensions in solution", "Çözümdeki boyut sayısı", "2", Width: 50),
            new Check("quant", "Category quantifications", "Kategori nicelleştirmeleri"),
            new Check("vaf", "Variance accounted for", "Açıklanan varyans"),
            new Check("saveobj", "Save object scores", "Nesne puanlarını kaydet"),
        ], v => Join($"CATPCA VARIABLES={v.VarText("vars")}",
            Sub($"ANALYSIS={v.VarText("vars")}(WEIGHT=1,LEVEL={v.S("level")})"),
            Sub($"DIMENSION={v.S("dim").Trim()}"),
            Sub("NORMALIZATION=VPRINCIPAL"),
            Sub("MAXITER=100"),
            Sub("CRITITER=.00001"),
            Sub("PRINT=LOADING CORR" + (v.B("quant") ? $" QUANT({v.VarText("vars")})" : "") + (v.B("vaf") ? " VAF" : "")),
            If(v.B("saveobj"), Sub("SAVE=OBJECT"))))
        {
            Validate = v => IsInt(v.S("dim"), 1) && int.Parse(v.S("dim").Trim()) <= v.Vars("vars").Count ? null
                : Loc.T("The number of dimensions must be between 1 and the number of variables.", "Boyut sayısı 1 ile değişken sayısı arasında olmalıdır."),
        };

        // ================= Analyze > Classify > Naive Bayes =================
        yield return new DialogDef(Cmd.AnalyzeNaiveBayes, "Naive Bayes", "Naive Bayes",
        [
            new VarBox("target", "Target", "Hedef", Multi: false, Min: 1),
            new VarBox("factors", "Factors", "Faktörler"),
            new VarBox("covs", "Covariates", "Ortak Değişkenler", NumericOnly: true),
            new Radio("selection", "Predictor selection", "Yordayıcı seçimi",
                [new("AUTO", "Forward selection (pseudo-BIC)", "İleri seçim (sözde BIC)"), new("NONE", "Use all predictors", "Tüm yordayıcıları kullan")], "AUTO"),
            new Group("", "",
            [
                new Field("training", "Training sample %", "Eğitim örneklemi %", "70", Width: 50),
                new Field("bins", "Bins for covariates", "Ortak değişken aralık sayısı", "10", Width: 50),
            ], Horizontal: true),
            new Check("savepred", "Save predicted category", "Tahmin edilen kategoriyi kaydet"),
            new Check("saveprob", "Save predicted probabilities", "Tahmin edilen olasılıkları kaydet"),
        ], v =>
        {
            string head = $"NAIVEBAYES {v.VarText("target")}"
                + (v.Vars("factors").Count > 0 ? " BY " + v.VarText("factors") : "")
                + (v.Vars("covs").Count > 0 ? " WITH " + v.VarText("covs") : "");
            string save = string.Join(" ", new[] { v.B("savepred") ? "PREDVAL" : "", v.B("saveprob") ? "PREDPROB" : "" }.Where(x => x.Length > 0));
            return Join(head,
                Sub($"TRAININGSAMPLE PERCENT={Num(v.S("training"), "70")}"),
                Sub(v.S("selection") == "NONE" ? "SUBSET NOSELECTION" : "SUBSET MAXSIZE=AUTO BESTSUBSET=PSEUDOBIC"),
                Sub($"CRITERIA BINS={v.S("bins").Trim()}"),
                Sub("MISSING USERMISSING=EXCLUDE"),
                Sub("PRINT CPS SUMMARY CLASSIFICATION"),
                If(save.Length > 0, Sub("SAVE " + save)));
        })
        {
            Validate = v =>
            {
                if (v.Vars("factors").Count + v.Vars("covs").Count == 0) return Loc.T("Select at least one factor or covariate.", "En az bir faktör veya ortak değişken seçin.");
                if (!double.TryParse(v.S("training").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double t) || t <= 0 || t > 100)
                    return Loc.T("The training sample percentage must be between 0 and 100.", "Eğitim örneklemi yüzdesi 0 ile 100 arasında olmalıdır.");
                if (!IsInt(v.S("bins"), 2)) return Loc.T("The number of bins must be at least 2.", "Aralık sayısı en az 2 olmalıdır.");
                return null;
            },
        };
    }
}

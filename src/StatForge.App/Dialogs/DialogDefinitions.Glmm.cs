using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Mixed Models > Generalized Linear (GENLINMIXED).</summary>
    private static IEnumerable<DialogDef> GlmmDialogs()
    {
        yield return new DialogDef(Cmd.AnalyzeMixedGeneralized, "Generalized Linear Mixed Models", "Genelleştirilmiş Doğrusal Karma Modeller",
        [
            new VarBox("tgt", "Target", "Hedef", Multi: false, Min: 1),
            new VarBox("inputs", "Fixed Effects (factors by measurement level, else covariates)", "Sabit Etkiler (ölçüm düzeyine göre faktör, değilse ortak değişken)"),
            new VarBox("subject", "Subjects", "Denekler", Multi: false),
            new VarBox("reffects", "Random Effects (slopes)", "Rastgele Etkiler (eğimler)"),
            new Radio("dist", "Target Distribution", "Hedef Dağılımı",
            [
                new("NORMAL", "Linear (normal)", "Doğrusal (normal)"), new("BINOMIAL", "Binary logistic (binomial)", "İkili lojistik (binom)"),
                new("POISSON", "Poisson loglinear", "Poisson log-doğrusal"), new("GAMMA", "Gamma", "Gamma"), new("INVERSE_GAUSSIAN", "Inverse Gaussian", "Ters Gauss"),
            ], "NORMAL"),
            new Radio("link", "Link Function", "Bağ Fonksiyonu",
            [
                new("DEFAULT", "Default for the distribution", "Dağılım için varsayılan"), new("IDENTITY", "Identity", "Birim"), new("LOG", "Log", "Log"),
                new("LOGIT", "Logit", "Logit"), new("PROBIT", "Probit", "Probit"), new("CLOGLOG", "Complementary log-log", "Tümleyen log-log"),
            ], "DEFAULT"),
            new Sub("Random...", "Rastgele...",
            [
                new Check("rint", "Include random intercept", "Rastgele sabiti dahil et", true),
                new Radio("covtype", "Covariance Type", "Kovaryans Türü",
                [
                    new("VARIANCE_COMPONENTS", "Variance components", "Varyans bileşenleri"), new("IDENTITY", "Scaled identity", "Ölçekli birim"),
                    new("DIAGONAL", "Diagonal", "Köşegen"), new("COMPOUND_SYMMETRY", "Compound symmetry", "Bileşik simetri"), new("UNSTRUCTURED", "Unstructured", "Yapısız"),
                ], "VARIANCE_COMPONENTS"),
                new Check("solution", "Display random-effect predictions (EBLUP)", "Rastgele etki tahminlerini göster (EBLUP)"),
            ]),
            new Sub("Build Options...", "Oluşturma Seçenekleri...",
            [
                new Check("int", "Include intercept", "Sabiti dahil et", true),
                new Radio("df", "Degrees of Freedom", "Serbestlik Derecesi", [new("RESIDUAL", "Residual", "Artık"), new("SATTERTHWAITE", "Satterthwaite", "Satterthwaite")], "RESIDUAL"),
                new Radio("covb", "Tests of Fixed Effects and Coefficients", "Sabit Etki ve Katsayı Testleri", [new("MODEL", "Model-based covariance", "Modele dayalı kovaryans"), new("ROBUST", "Robust covariance", "Sağlam kovaryans")], "MODEL"),
                new Field("conf", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 60),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "100", Width: 60),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("savepred", "Predicted values", "Tahmin edilen değerler", true),
                new Check("saveprob", "Predicted probabilities (binary target)", "Tahmini olasılıklar (ikili hedef)"),
                new Check("saveci", "Confidence intervals", "Güven aralıkları"),
                new Check("saveres", "Pearson residuals", "Pearson artıkları"),
            ]),
        ], v =>
        {
            bool hasSubject = v.Vars("subject").Count > 0;
            bool hasRandom = v.B("rint") || v.Vars("reffects").Count > 0;
            string link = v.S("link") == "DEFAULT" ? "" : $" LINK={v.S("link")}";
            string save = string.Join(" ", new[]
            {
                v.B("savepred") ? "PREDICTED_VALUES(PredictedValue)" : "",
                v.B("saveprob") && v.S("dist") == "BINOMIAL" ? "PREDICTED_PROBABILITY(PredictedProbability)" : "",
                v.B("saveci") ? "CONFIDENCE_INTERVALS(CI)" : "",
                v.B("saveres") ? "PEARSON_RESIDUALS(PearsonResidual)" : "",
            }.Where(x => x.Length > 0));
            return Join("GENLINMIXED",
                If(hasSubject, Sub($"DATA_STRUCTURE SUBJECTS={v.VarText("subject")}")),
                Sub($"FIELDS TARGET={v.VarText("tgt")}"),
                Sub($"TARGET_OPTIONS DISTRIBUTION={v.S("dist")}{link}"),
                Sub($"FIXED{(v.Vars("inputs").Count > 0 ? " EFFECTS=" + v.VarText("inputs") : "")} USE_INTERCEPT={(v.B("int") ? "TRUE" : "FALSE")}"),
                If(hasRandom, Sub($"RANDOM{(v.Vars("reffects").Count > 0 ? " EFFECTS=" + v.VarText("reffects") : "")} USE_INTERCEPT={(v.B("rint") ? "TRUE" : "FALSE")}" +
                    $"{(hasSubject ? " SUBJECTS=" + v.VarText("subject") : "")} COVARIANCE_TYPE={v.S("covtype")} SOLUTION={(v.B("solution") ? "TRUE" : "FALSE")}")),
                Sub($"BUILD_OPTIONS MAX_ITERATIONS={v.S("iter").Trim()} CONFIDENCE_LEVEL={v.S("conf").Trim()} DF_METHOD={v.S("df")} COVB={v.S("covb")}"),
                If(save.Length > 0, Sub("SAVE " + save)));
        })
        {
            Validate = v =>
            {
                if (!v.B("int") && v.Vars("inputs").Count == 0) return Loc.T("Add fixed effects or include the intercept.", "Sabit etki ekleyin veya sabiti dahil edin.");
                if (v.S("link") is "LOGIT" or "PROBIT" or "CLOGLOG" && v.S("dist") != "BINOMIAL")
                    return Loc.T("The logit, probit and complementary log-log links need the binomial distribution.", "Logit, probit ve tümleyen log-log bağları binom dağılımı gerektirir.");
                if (v.S("dist") == "BINOMIAL" && v.Vars("tgt").Count == 1 && v.Dataset.Find(v.Vars("tgt")[0]) is { } tv)
                {
                    var col = Enumerable.Range(0, v.Dataset.CaseCount);
                    var distinct = tv.IsString
                        ? col.Select(r => v.Dataset.GetString(tv)[r].TrimEnd()).Where(x => x.Length > 0).Distinct().Count()
                        : col.Select(r => v.Dataset.GetNumeric(tv)[r]).Where(x => !double.IsNaN(x)).Distinct().Count();
                    if (distinct != 2) return Loc.T("A binary logistic model needs a target with exactly two values.", "İkili lojistik model tam iki değerli bir hedef gerektirir.");
                }
                if (!int.TryParse(v.S("iter").Trim(), out int it) || it < 1) return Loc.T("Enter a valid maximum number of iterations.", "Geçerli bir en fazla yineleme sayısı girin.");
                if (!double.TryParse(v.S("conf").Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cf) || cf <= 0 || cf >= 100)
                    return Loc.T("The confidence level must be between 0 and 100.", "Güven düzeyi 0 ile 100 arasında olmalıdır.");
                return null;
            },
        };
    }
}

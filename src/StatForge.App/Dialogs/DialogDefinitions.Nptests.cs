using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Nonparametric Tests > One Sample / Independent / Related Samples (NPTESTS), General Linear Model > Variance Components and Multivariate, Regression > Nonlinear.</summary>
    private static IEnumerable<DialogDef> NptestsAndVarcompDialogs()
    {
        static string Tail(Values v) => string.Join("\n",
            Sub("MISSING SCOPE=" + (v.B("listwise") ? "LISTWISE" : "ANALYSIS") + " USERMISSING=" + (v.B("include") ? "INCLUDE" : "EXCLUDE")),
            Sub($"CRITERIA ALPHA={Num(v.S("alpha"), "0.05")}") + ".");
        Ctl[] Settings() =>
        [
            new Sub("Test Options...", "Test Seçenekleri...",
            [
                new Field("alpha", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 60),
                new Check("listwise", "Exclude cases listwise", "Vakaları liste bazında dışla"),
                new Check("include", "Treat user-missing values as valid", "Kullanıcı eksik değerlerini geçerli say"),
            ]),
        ];
        static string Tests(Values v, params (string Id, string Text)[] map) => string.Join(" ", map.Where(m => v.B(m.Id)).Select(m => m.Text));

        // ================= Analyze > Nonparametric Tests > One Sample =================
        yield return new DialogDef(Cmd.AnalyzeNpOneSample, "One-Sample Nonparametric Tests", "Tek Örneklem Parametrik Olmayan Testler",
        [
            new VarBox("vars", "Test Fields", "Test Alanları", Min: 1),
            new Group("Tests (none checked: chosen automatically from the data)", "Testler (hiçbiri seçilmezse veriye göre otomatik)",
            [
                new Check("binom", "Compare observed binary probability to hypothesized (Binomial test)", "Gözlenen ikili olasılığı varsayılanla karşılaştır (Binom testi)"),
                new Check("chisq", "Compare observed probabilities to hypothesized (Chi-Square test)", "Gözlenen olasılıkları varsayılanla karşılaştır (Ki-kare testi)"),
                new Check("ks", "Test observed distribution against normal (Kolmogorov-Smirnov test)", "Gözlenen dağılımı normale karşı test et (Kolmogorov-Smirnov testi)"),
                new Check("wilcox", "Compare median to hypothesized (Wilcoxon signed-rank test)", "Medyanı varsayılanla karşılaştır (Wilcoxon işaretli sıra testi)"),
                new Check("runs", "Test sequence for randomness (Runs test)", "Dizinin rastlantısallığını test et (Runs testi)"),
            ]),
            new Field("median", "Hypothesized median (Wilcoxon)", "Varsayılan medyan (Wilcoxon)", "0", Width: 60),
            .. Settings(),
        ], v =>
        {
            var on = new List<string>();
            if (v.B("binom")) on.Add("BINOMIAL");
            if (v.B("chisq")) on.Add("CHISQUARE");
            if (v.B("ks")) on.Add("KOLMOGOROV_SMIRNOV");
            if (v.B("wilcox")) on.Add($"WILCOXON(TESTVALUE={Num(v.S("median"), "0")})");
            if (v.B("runs")) on.Add("RUNS");
            return $"NPTESTS\n  /ONESAMPLE TEST({v.VarText("vars")}){(on.Count == 0 ? "" : " " + string.Join(" ", on))}\n" + Tail(v);
        });

        // ================= Analyze > Nonparametric Tests > Independent Samples =================
        yield return new DialogDef(Cmd.AnalyzeNpIndependent, "Nonparametric Tests: Two or More Independent Samples", "Parametrik Olmayan Testler: İki veya Daha Fazla Bağımsız Örneklem",
        [
            new VarBox("vars", "Test Fields", "Test Alanları", NumericOnly: true, Min: 1),
            new VarBox("group", "Groups", "Gruplar", Multi: false, Min: 1),
            new Group("Tests (none checked: chosen automatically from the number of groups)", "Testler (hiçbiri seçilmezse grup sayısına göre otomatik)",
            [
                new Check("mw", "Mann-Whitney U (2 samples)", "Mann-Whitney U (2 örneklem)"),
                new Check("ks", "Kolmogorov-Smirnov (2 samples)", "Kolmogorov-Smirnov (2 örneklem)"),
                new Check("kw", "Kruskal-Wallis 1-way ANOVA (k samples)", "Kruskal-Wallis tek yönlü ANOVA (k örneklem)"),
                new Check("med", "Median test (k samples)", "Medyan testi (k örneklem)"),
                new Check("jt", "Jonckheere-Terpstra (k samples)", "Jonckheere-Terpstra (k örneklem)"),
            ]),
            .. Settings(),
        ], v =>
        {
            string tests = Tests(v, ("mw", "MANN_WHITNEY"), ("ks", "KOLMOGOROV_SMIRNOV"), ("kw", "KRUSKAL_WALLIS"), ("med", "MEDIAN"), ("jt", "JONCKHEERE_TERPSTRA"));
            return $"NPTESTS\n  /INDEPENDENT TEST({v.VarText("vars")}) GROUP({v.Var("group")}){(tests == "" ? "" : " " + tests)}\n" + Tail(v);
        });

        // ================= Analyze > Nonparametric Tests > Related Samples =================
        yield return new DialogDef(Cmd.AnalyzeNpRelated, "Nonparametric Tests: Two or More Related Samples", "Parametrik Olmayan Testler: İki veya Daha Fazla İlişkili Örneklem",
        [
            new VarBox("vars", "Test Fields", "Test Alanları", Min: 2),
            new Group("Tests (none checked: chosen automatically from the number of fields)", "Testler (hiçbiri seçilmezse alan sayısına göre otomatik)",
            [
                new Check("wilcox", "Wilcoxon matched-pair signed-rank (2 samples)", "Wilcoxon eşleştirilmiş çift işaretli sıra (2 örneklem)"),
                new Check("sign", "Sign test (2 samples)", "İşaret testi (2 örneklem)"),
                new Check("mcnemar", "McNemar's test (2 samples)", "McNemar testi (2 örneklem)"),
                new Check("friedman", "Friedman's 2-way ANOVA by ranks (k samples)", "Friedman sıralarla iki yönlü ANOVA (k örneklem)"),
                new Check("kendall", "Kendall's coefficient of concordance (k samples)", "Kendall uyum katsayısı (k örneklem)"),
                new Check("cochran", "Cochran's Q (k samples)", "Cochran Q (k örneklem)"),
            ]),
            .. Settings(),
        ], v =>
        {
            string tests = Tests(v, ("wilcox", "WILCOXON"), ("sign", "SIGN"), ("mcnemar", "MCNEMAR"), ("friedman", "FRIEDMAN"), ("kendall", "KENDALL"), ("cochran", "COCHRAN"));
            return $"NPTESTS\n  /RELATED TEST({v.VarText("vars")}){(tests == "" ? "" : " " + tests)}\n" + Tail(v);
        })
        {
            Validate = v => v.Vars("vars").Count == 2 || !(v.B("wilcox") || v.B("sign") || v.B("mcnemar"))
                ? null : Loc.T("Wilcoxon, sign and McNemar tests need exactly two fields.", "Wilcoxon, işaret ve McNemar testleri tam iki alan gerektirir."),
        };

        // ================= Analyze > General Linear Model > Variance Components =================
        yield return new DialogDef(Cmd.AnalyzeVarcomp, "Variance Components", "Varyans Bileşenleri",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("fixed", "Fixed Factor(s)", "Sabit Faktör(ler)"),
            new VarBox("random", "Random Factor(s)", "Rastgele Faktör(ler)", Min: 1),
            new VarBox("covs", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Sub("Options...", "Seçenekler...",
            [
                new Radio("method", "Method", "Yöntem",
                [
                    new("MINQUE(1)", "MINQUE", "MINQUE"), new("SSTYPE(3)", "ANOVA (Type III sum of squares)", "ANOVA (Tip III kareler toplamı)"),
                    new("SSTYPE(1)", "ANOVA (Type I sum of squares)", "ANOVA (Tip I kareler toplamı)"),
                    new("ML", "Maximum likelihood", "En çok olabilirlik"), new("REML", "Restricted maximum likelihood", "Kısıtlı en çok olabilirlik"),
                ], "MINQUE(1)"),
                new Check("intercept", "Include intercept in model", "Sabiti modele dahil et", true),
                new Group("Display", "Göster",
                [
                    new Check("ss", "Sums of squares (ANOVA)", "Kareler toplamı (ANOVA)"), new Check("ems", "Expected mean squares (ANOVA)", "Beklenen ortalama kareler (ANOVA)"),
                    new Check("history", "Iteration history (ML, REML)", "Yineleme geçmişi (ML, REML)"),
                ]),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "50", Width: 60),
            ]),
        ], v =>
        {
            string print = Words(v, ("ss", "SS"), ("ems", "EMS"), ("history", "HISTORY"));
            string factors = string.Join(" ", v.Vars("fixed").Concat(v.Vars("random")));
            return Join($"VARCOMP {v.Var("dep")} BY {factors}" + (v.Vars("covs").Count > 0 ? $" WITH {v.VarText("covs")}" : ""),
                Sub($"RANDOM={v.VarText("random")}"),
                Sub($"METHOD={v.S("method")}"),
                Sub("INTERCEPT=" + (v.B("intercept") ? "INCLUDE" : "EXCLUDE")),
                If(print != "", Sub($"PRINT={print}")),
                Sub($"CRITERIA ITERATE({Num(v.S("iter"), "50")})"));
        })
        {
            Validate = v => v.Vars("random").Intersect(v.Vars("fixed")).Any() || v.Vars("random").Contains(v.Var("dep") ?? "")
                ? Loc.T("A variable can be in only one list.", "Bir değişken yalnızca bir listede olabilir.") : null,
        };

        // ================= Analyze > General Linear Model > Multivariate =================
        yield return new DialogDef(Cmd.AnalyzeMultivariate, "Multivariate", "Çok Değişkenli",
        [
            new VarBox("dep", "Dependent Variables", "Bağımlı Değişkenler", NumericOnly: true, Min: 2),
            new VarBox("fixed", "Fixed Factor(s)", "Sabit Faktör(ler)"),
            new VarBox("cov", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new Sub("Model...", "Model...",
            [
                new Radio("model", "Specify Model", "Modeli Belirt",
                    [new("FULL", "Full factorial", "Tam faktöriyel"), new("MAIN", "Main effects only", "Yalnızca ana etkiler")], "FULL"),
                new Radio("ss", "Sum of squares", "Kareler toplamı", [new("3", "Type III", "Tip III"), new("1", "Type I", "Tip I")], "3"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Display", "Görüntüle",
                [
                    new Check("desc", "Descriptive statistics", "Tanımlayıcı istatistikler"), new Check("etasq", "Estimates of effect size", "Etki büyüklüğü tahminleri"),
                    new Check("homog", "Homogeneity tests", "Homojenlik testleri"), new Check("rsscp", "Residual SSCP matrix", "Artık SSCP matrisi"),
                ], true),
                new Field("alpha", "Significance level", "Anlamlılık düzeyi", "0.05", Width: 60),
            ]),
        ], v =>
        {
            var factors = v.Vars("fixed");
            var covs = v.Vars("cov");
            var design = new List<string>(covs);
            if (v.S("model") == "MAIN") design.AddRange(factors);
            else
                for (int size = 1; size <= factors.Count; size++)
                    foreach (int mask in Enumerable.Range(1, (1 << factors.Count) - 1).Where(m => System.Numerics.BitOperations.PopCount((uint)m) == size))
                        design.Add(string.Join("*", factors.Where((_, i) => (mask & (1 << i)) != 0)));
            string print = Words(v, ("desc", "DESCRIPTIVE"), ("etasq", "ETASQ"), ("homog", "HOMOGENEITY"), ("rsscp", "RSSCP"));
            return Join($"GLM {v.VarText("dep")}" + (factors.Count > 0 ? $" BY {string.Join(" ", factors)}" : "") + (covs.Count > 0 ? $" WITH {string.Join(" ", covs)}" : ""),
                Sub($"METHOD=SSTYPE({v.S("ss")})"),
                Sub("INTERCEPT=INCLUDE"),
                If(print != "", Sub($"PRINT={print}")),
                Sub($"CRITERIA=ALPHA({Num(v.S("alpha"), "0.05")})"),
                Sub($"DESIGN={string.Join(" ", design)}"));
        })
        {
            Validate = v => v.Vars("fixed").Count + v.Vars("cov").Count > 0 ? null
                : Loc.T("Select at least one fixed factor or covariate.", "En az bir sabit faktör veya ortak değişken seçin."),
        };

        // ================= Analyze > Regression > Nonlinear (MODEL PROGRAM + NLR / CNLR) =================
        yield return new DialogDef(Cmd.AnalyzeNonlinear, "Nonlinear Regression", "Doğrusal Olmayan Regresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new Field("expr", "Model Expression (e.g. a*EXP(b*x))", "Model İfadesi (ör. a*EXP(b*x))", "", Required: true, Width: 320),
            new Field("params", "Parameters with starting values (e.g. a=1 b=0.1)", "Başlangıç değerli parametreler (ör. a=1 b=0.1)", "", Required: true, Width: 320),
            new Field("bounds", "Constraints, optional (e.g. a >= 0; b <= 1)", "Kısıtlar, isteğe bağlı (ör. a >= 0; b <= 1)", "", Width: 320),
            new Sub("Save...", "Kaydet...", [new Check("pred", "Predicted values", "Kestirilen değerler"), new Check("resid", "Residuals", "Artıklar"), new Check("deriv", "Derivatives", "Türevler")]),
            new Sub("Options...", "Seçenekler...",
            [
                new Field("iter", "Maximum iterations", "En fazla yineleme", "100", Width: 60),
                new Field("sscon", "Sum-of-squares convergence", "Kareler toplamı yakınsaması", "1E-8", Width: 80),
                new Field("pcon", "Parameter convergence", "Parametre yakınsaması", "1E-8", Width: 80),
            ]),
        ], v =>
        {
            string bounds = v.S("bounds").Trim();
            string proc = bounds == "" ? "NLR" : "CNLR";
            string save = Words(v, ("pred", "PRED"), ("resid", "RESID"), ("deriv", "DERIVATIVES"));
            return $"MODEL PROGRAM {v.S("params").Trim()}.\nCOMPUTE PRED_ = {v.S("expr").Trim()}.\n" + Join($"{proc} {v.Var("dep")}",
                Sub("PRED PRED_"),
                If(bounds != "", Sub($"BOUNDS {bounds}")),
                If(save != "", Sub($"SAVE {save}")),
                Sub($"CRITERIA ITER {Num(v.S("iter"), "100")} SSCON {Num(v.S("sscon"), "1E-8")} PCON {Num(v.S("pcon"), "1E-8")}"));
        })
        {
            Validate = v => System.Text.RegularExpressions.Regex.IsMatch(v.S("params"), @"^\s*([A-Za-z_@#$][\w.@#$]*\s*=\s*[-+]?[\d.]+(E[-+]?\d+)?\s*,?\s*)+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                ? null : Loc.T("Write each parameter as name=starting value, e.g. a=1 b=0.1.", "Her parametreyi ad=başlangıç değeri olarak yazın, ör. a=1 b=0.1."),
        };
        // ================= Analyze > Mixed Models > Linear (MIXED) =================
        yield return new DialogDef(Cmd.AnalyzeMixedLinear, "Linear Mixed Models", "Doğrusal Karma Modeller",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("factors", "Factor(s)", "Faktör(ler)"),
            new VarBox("covs", "Covariate(s)", "Ortak Değişken(ler)", NumericOnly: true),
            new VarBox("subject", "Subjects", "Denekler"),
            new VarBox("rcovs", "Random slopes (covariates)", "Rastgele eğimler (ortak değişkenler)", NumericOnly: true),
            new Sub("Fixed...", "Sabit...",
            [
                new Radio("model", "Fixed Effects", "Sabit Etkiler",
                    [new("FULL", "Full factorial of the factors, plus covariates", "Faktörlerin tam faktöriyeli ve ortak değişkenler"), new("MAIN", "Main effects only", "Yalnızca ana etkiler")], "FULL"),
                new Check("int", "Include intercept", "Sabiti dahil et", true),
            ]),
            new Sub("Random...", "Rastgele...",
            [
                new Check("rint", "Include random intercept", "Rastgele sabiti dahil et", true),
                new Radio("covtype", "Covariance Type", "Kovaryans Türü",
                [
                    new("VC", "Variance Components", "Varyans Bileşenleri"), new("ID", "Identity", "Birim"), new("DIAG", "Diagonal", "Köşegen"),
                    new("CS", "Compound Symmetry", "Bileşik Simetri"), new("UN", "Unstructured", "Yapısız"),
                ], "VC"),
            ]),
            new Sub("Estimation...", "Kestirim...",
            [
                new Radio("method", "Method", "Yöntem", [new("REML", "Restricted Maximum Likelihood (REML)", "Kısıtlı En Çok Olabilirlik (REML)"), new("ML", "Maximum Likelihood (ML)", "En Çok Olabilirlik (ML)")], "REML"),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "100", Width: 60),
            ]),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("solution", "Parameter estimates for fixed effects", "Sabit etkiler için parametre kestirimleri", true),
                new Check("testcov", "Tests for covariance parameters", "Kovaryans parametreleri için testler"),
                new Check("g", "Covariances of random effects", "Rastgele etkilerin kovaryansları"),
                new Field("cin", "Confidence interval (%)", "Güven aralığı (%)", "95", Width: 60),
            ]),
            new Sub("Save...", "Kaydet...",
                [new Check("fixpred", "Fixed predicted values", "Sabit kestirilen değerler"), new Check("pred", "Predicted values", "Kestirilen değerler"), new Check("resid", "Residuals", "Artıklar")]),
        ], v =>
        {
            var factors = v.Vars("factors");
            var covs = v.Vars("covs");
            var rcovs = v.Vars("rcovs");
            var fixedTerms = new List<string>();
            if (v.S("model") == "MAIN") fixedTerms.AddRange(factors);
            else
                for (int size = 1; size <= factors.Count; size++)
                    foreach (int mask in Enumerable.Range(1, (1 << factors.Count) - 1).Where(m => System.Numerics.BitOperations.PopCount((uint)m) == size))
                        fixedTerms.Add(string.Join("*", factors.Where((_, i) => (mask & (1 << i)) != 0)));
            fixedTerms.AddRange(covs);
            var withVars = covs.Concat(rcovs.Where(r => !covs.Contains(r))).ToList();
            string randomEffects = string.Join(" ", (v.B("rint") ? new[] { "INTERCEPT" } : []).Concat(rcovs));
            string print = Words(v, ("solution", "SOLUTION"), ("testcov", "TESTCOV"), ("g", "G"));
            string save = Words(v, ("fixpred", "FIXPRED"), ("pred", "PRED"), ("resid", "RESID"));
            return Join($"MIXED {v.Var("dep")}" + (factors.Count > 0 ? $" BY {string.Join(" ", factors)}" : "") + (withVars.Count > 0 ? $" WITH {string.Join(" ", withVars)}" : ""),
                Sub($"CRITERIA=CIN({Num(v.S("cin"), "95")}) MXITER({Num(v.S("iter"), "100")})"),
                Sub($"FIXED={string.Join(" ", fixedTerms)} | " + (v.B("int") ? "SSTYPE(3)" : "NOINT SSTYPE(3)")),
                Sub($"METHOD={v.S("method")}"),
                If(print != "", Sub($"PRINT={print}")),
                Sub($"RANDOM={randomEffects}" + (v.Vars("subject").Count > 0 ? $" | SUBJECT({string.Join("*", v.Vars("subject"))})" : " |") + $" COVTYPE({v.S("covtype")})"),
                If(save != "", Sub($"SAVE={save}")));
        })
        {
            Validate = v => !v.B("rint") && v.Vars("rcovs").Count == 0
                ? Loc.T("Include a random intercept or random slopes.", "Rastgele sabit veya rastgele eğim ekleyin.")
                : !v.B("int") && v.Vars("factors").Count + v.Vars("covs").Count == 0
                    ? Loc.T("The model has no fixed effects.", "Modelde sabit etki yok.") : null,
        };

    }
}

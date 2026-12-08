using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Nonparametric Tests > One Sample / Independent Samples / Related Samples (NPTESTS), General Linear Model > Variance Components.</summary>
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
    }
}

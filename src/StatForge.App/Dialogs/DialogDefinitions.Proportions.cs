using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Compare Means and Proportions > One-Sample / Independent-Samples / Paired-Samples Proportions; Missing Value Analysis.</summary>
    private static IEnumerable<DialogDef> ProportionsAndMvaDialogs()
    {
        static Ctl SuccessSub() => new Sub("Define Success...", "Başarıyı Tanımla...",
        [
            new Radio("success", "Define Success for Categorical Fields", "Başarı Tanımı",
            [
                new("LAST", "Last value", "Son değer"), new("FIRST", "First value", "İlk değer"),
                new("MIDPOINT", "Values at or above the midpoint", "Orta noktaya eşit ya da büyük değerler"),
                new("CUTPOINT", "Values at or above the cut point", "Kesme noktasına eşit ya da büyük değerler"),
            ], "LAST"),
            new Field("cut", "Cut point", "Kesme noktası", "1", Width: 80),
        ]);
        static Ctl MissingSub() => new Sub("Missing Values...", "Eksik Değerler...",
        [
            new Radio("scope", "Missing Values", "Eksik Değerler",
                [new("ANALYSIS", "Exclude cases analysis by analysis", "Vakaları analiz bazında dışla"), new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla")], "ANALYSIS"),
            new Check("include", "Treat user-missing values as valid", "Kullanıcı eksik değerlerini geçerli say"),
        ]);
        static string Common(Values v)
        {
            string success = v.S("success") == "CUTPOINT" ? $"CUTPOINT({Num(v.S("cut"), "1")})" : v.S("success");
            return string.Join("\n", Sub($"SUCCESS VALUE={success}"), Sub($"CRITERIA CILEVEL={Num(v.S("level"), "95")}"),
                Sub($"MISSING SCOPE={v.S("scope")} USERMISSING={(v.B("include") ? "INCLUDE" : "EXCLUDE")}"));
        }
        static string OrNone(string s) => s == "" ? "NONE" : s;

        // ================= One-Sample Proportions =================
        yield return new DialogDef(Cmd.AnalyzePropOneSample, "One-Sample Proportions", "Bir-Örnek Oranları",
        [
            new VarBox("vars", "Test Variables", "Test Değişkenleri", Min: 1),
            new Field("testval", "Test value (proportion)", "Test değeri (oran)", "0.5", Width: 80),
            new Field("level", "Confidence interval level (%)", "Güven aralığı düzeyi (%)", "95", Width: 60),
            new Sub("Confidence Intervals...", "Güven Aralıkları...",
            [
                new Group("Confidence Intervals", "Güven Aralıkları",
                [
                    new Check("ci_ac", "Agresti-Coull", "Agresti-Coull"), new Check("ci_an", "Anscombe", "Anscombe"),
                    new Check("ci_cp", "Clopper-Pearson (\"Exact\")", "Clopper-Pearson (\"Kesin\")", true), new Check("ci_j", "Jeffreys", "Jeffreys"),
                    new Check("ci_l", "Logit", "Logit"), new Check("ci_w", "Wald", "Wald"), new Check("ci_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                    new Check("ci_ws", "Wilson Score", "Wilson Skoru", true), new Check("ci_wsc", "Wilson Score (Continuity Corrected)", "Wilson Skoru (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            new Sub("Tests...", "Testler...",
            [
                new Group("Tests", "Testler",
                [
                    new Check("t_ex", "Exact binomial", "Kesin binom", true), new Check("t_mp", "Mid-p adjusted binomial", "Orta-p düzeltmeli binom"),
                    new Check("t_sc", "Score", "Skor", true), new Check("t_scc", "Score (Continuity Corrected)", "Skor (Süreklilik Düzeltmeli)"),
                    new Check("t_w", "Wald", "Wald"), new Check("t_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            SuccessSub(), MissingSub(),
        ], v =>
        {
            string tests = OrNone(Words(v, ("t_ex", "EXACT"), ("t_mp", "MIDP"), ("t_sc", "SCORE"), ("t_scc", "SCORECC"), ("t_w", "WALD"), ("t_wc", "WALDCC")));
            string cis = OrNone(Words(v, ("ci_ac", "AGRESTI_COULL"), ("ci_an", "ANSCOMBE"), ("ci_cp", "CLOPPER_PEARSON"), ("ci_j", "JEFFREYS"), ("ci_l", "LOGIT"),
                ("ci_w", "WALD"), ("ci_wc", "WALDCC"), ("ci_ws", "WILSON_SCORE"), ("ci_wsc", "WILSON_SCORECC")));
            return Join("PROPORTIONS", Sub($"ONESAMPLE {v.VarText("vars")} TESTVAL={Num(v.S("testval"), "0.5")} TESTTYPES={tests} CITYPES={cis}"), Common(v));
        })
        {
            Validate = v => double.TryParse(v.S("testval").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var p0) && p0 > 0 && p0 < 1
                ? null : Loc.T("The test value must be a proportion strictly between 0 and 1.", "Test değeri 0 ile 1 arasında (uçlar hariç) bir oran olmalı."),
        };

        // ================= Independent-Samples Proportions =================
        yield return new DialogDef(Cmd.AnalyzePropIndependent, "Independent-Samples Proportions", "Bağımsız-Örnekler Oranları",
        [
            new VarBox("vars", "Test Variables", "Test Değişkenleri", Min: 1),
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, Min: 1),
            new Radio("sel", "Define Groups", "Grupları Tanımla",
            [
                new("LEVEL", "Specified values", "Belirtilen değerler"), new("MIDPOINT", "Midpoint", "Orta nokta"), new("CUTPOINT", "Cut point", "Kesme noktası"),
            ], "LEVEL"),
            new Field("g1", "Group 1 (empty = the variable's two values)", "Grup 1 (boş = değişkenin iki değeri)", "", Width: 80),
            new Field("g2", "Group 2", "Grup 2", "", Width: 80),
            new Field("gcut", "Cut point", "Kesme noktası", "1.5", Width: 80),
            new Field("level", "Confidence interval level (%)", "Güven aralığı düzeyi (%)", "95", Width: 60),
            new Sub("Confidence Intervals...", "Güven Aralıkları...",
            [
                new Group("Confidence Intervals", "Güven Aralıkları",
                [
                    new Check("ci_ac", "Agresti-Caffo", "Agresti-Caffo"), new Check("ci_bl", "Brown-Li's Jeffreys", "Brown-Li Jeffreys"),
                    new Check("ci_ha", "Hauck-Anderson", "Hauck-Anderson"), new Check("ci_n", "Newcombe", "Newcombe", true),
                    new Check("ci_nc", "Newcombe (Continuity Corrected)", "Newcombe (Süreklilik Düzeltmeli)"),
                    new Check("ci_w", "Wald", "Wald", true), new Check("ci_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            new Sub("Tests...", "Testler...",
            [
                new Group("Tests", "Testler",
                [
                    new Check("t_ha", "Hauck-Anderson", "Hauck-Anderson"), new Check("t_w", "Wald", "Wald", true),
                    new Check("t_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                    new Check("t_w0", "Wald H0", "Wald H0", true), new Check("t_w0c", "Wald H0 (Continuity Corrected)", "Wald H0 (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            SuccessSub(), MissingSub(),
        ], v =>
        {
            string tests = OrNone(Words(v, ("t_ha", "HAUCK_ANDERSON"), ("t_w", "WALD"), ("t_wc", "WALDCC"), ("t_w0", "WALDH0"), ("t_w0c", "WALDH0CC")));
            string cis = OrNone(Words(v, ("ci_ac", "AGRESTI_CAFFO"), ("ci_bl", "BROWN_LI_JEFFREYS"), ("ci_ha", "HAUCK_ANDERSON"), ("ci_n", "NEWCOMBE"),
                ("ci_nc", "NEWCOMBECC"), ("ci_w", "WALD"), ("ci_wc", "WALDCC")));
            string sel = v.S("sel") switch
            {
                "MIDPOINT" => " SELECT=MIDPOINT",
                "CUTPOINT" => $" SELECT=CUTPOINT({Num(v.S("gcut"), "1.5")})",
                _ => v.S("g1").Trim() != "" && v.S("g2").Trim() != "" ? $" SELECT=LEVEL({Val(v, "g1")} {Val(v, "g2")})" : "",
            };
            return Join("PROPORTIONS", Sub($"INDEPENDENTSAMPLES {v.VarText("vars")} BY {v.Var("group")}{sel} TESTTYPES={tests} CITYPES={cis}"), Common(v));
        })
        {
            Validate = v =>
            {
                if (v.S("sel") != "LEVEL" && v.Dataset is { } ds && v.Var("group") is { } g && ds.Find(g) is { IsString: true })
                    return Loc.T("Midpoint and cut point need a numeric grouping variable.", "Orta nokta ve kesme noktası sayısal bir gruplama değişkeni gerektirir.");
                if (v.S("sel") == "LEVEL" && (v.S("g1").Trim() == "") != (v.S("g2").Trim() == ""))
                    return Loc.T("Enter both group values, or leave both empty.", "Her iki grup değerini girin ya da ikisini de boş bırakın.");
                return null;
            },
        };

        // ================= Paired-Samples Proportions =================
        yield return new DialogDef(Cmd.AnalyzePropPaired, "Paired-Samples Proportions", "Eşleştirilmiş-Örnekler Oranları",
        [
            new VarBox("v1", "Variable 1 of each pair", "Her çiftin 1. değişkeni", Min: 1),
            new VarBox("v2", "Variable 2 of each pair (same order)", "Her çiftin 2. değişkeni (aynı sırada)", Min: 1),
            new Field("level", "Confidence interval level (%)", "Güven aralığı düzeyi (%)", "95", Width: 60),
            new Sub("Confidence Intervals...", "Güven Aralıkları...",
            [
                new Group("Confidence Intervals", "Güven Aralıkları",
                [
                    new Check("ci_am", "Agresti-Min", "Agresti-Min"), new Check("ci_bp", "Bonett-Price", "Bonett-Price"),
                    new Check("ci_n", "Newcombe", "Newcombe", true), new Check("ci_w", "Wald", "Wald", true),
                    new Check("ci_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            new Sub("Tests...", "Testler...",
            [
                new Group("Tests", "Testler",
                [
                    new Check("t_ex", "Exact binomial", "Kesin binom", true), new Check("t_mp", "Mid-p adjusted binomial", "Orta-p düzeltmeli binom"),
                    new Check("t_mc", "McNemar", "McNemar", true), new Check("t_mcc", "McNemar (Continuity Corrected)", "McNemar (Süreklilik Düzeltmeli)"),
                    new Check("t_w", "Wald", "Wald"), new Check("t_wc", "Wald (Continuity Corrected)", "Wald (Süreklilik Düzeltmeli)"),
                ]),
            ]),
            SuccessSub(), MissingSub(),
        ], v =>
        {
            string tests = OrNone(Words(v, ("t_ex", "EXACT"), ("t_mp", "MIDP"), ("t_mc", "MCNEMAR"), ("t_mcc", "MCNEMARCC"), ("t_w", "WALD"), ("t_wc", "WALDCC")));
            string cis = OrNone(Words(v, ("ci_am", "AGRESTI_MIN"), ("ci_bp", "BONETT_PRICE"), ("ci_n", "NEWCOMBE"), ("ci_w", "WALD"), ("ci_wc", "WALDCC")));
            return Join("PROPORTIONS", Sub($"PAIREDSAMPLES {v.VarText("v1")} WITH {v.VarText("v2")} (PAIRED) TESTTYPES={tests} CITYPES={cis}"), Common(v));
        })
        {
            Validate = v => v.Vars("v1").Count != v.Vars("v2").Count
                ? Loc.T("Both lists need the same number of variables; they are paired in order.", "İki listede aynı sayıda değişken olmalı; sırayla eşleştirilirler.") : null,
        };

        // ================= Missing Value Analysis =================
        yield return new DialogDef(Cmd.AnalyzeMva, "Missing Value Analysis", "Eksik Değer Analizi",
        [
            new VarBox("vars", "Quantitative Variables", "Nicel Değişkenler", NumericOnly: true, Min: 1),
            new VarBox("cat", "Categorical Variables", "Kategorik Değişkenler"),
            new Group("Estimation", "Kestirim",
            [
                new Check("listwise", "Listwise", "Liste bazında"), new Check("pairwise", "Pairwise", "Çift bazında"), new Check("em", "EM", "EM"),
            ], Horizontal: true),
            new Field("emiter", "EM maximum iterations", "EM en fazla yineleme", "25", Width: 60),
            new Sub("Descriptives...", "Tanımlayıcılar...",
            [
                new Check("univ", "Univariate statistics", "Tek değişkenli istatistikler", true),
                new Check("ttest", "t tests with groups formed by indicator variables", "Gösterge değişkenleriyle oluşturulan gruplarla t testleri"),
                new Field("tpct", "Omit variables missing less than (%)", "Şundan az eksik olan değişkenleri atla (%)", "5", Width: 60),
                new Check("mismatch", "Percent mismatch", "Uyumsuzluk yüzdesi"),
            ]),
            new Sub("Patterns...", "Örüntüler...",
            [
                new Check("tpattern", "Tabulated cases, grouped by missing value patterns", "Eksik değer örüntülerine göre gruplanmış vakalar"),
                new Field("ppct", "Omit patterns with less than (% of cases)", "Şundan az vakalı örüntüleri atla (%)", "1", Width: 60),
            ]),
        ], v =>
        {
            string vars = string.Join(" ", new[] { v.VarText("vars"), v.VarText("cat") }.Where(x => x != ""));
            return Join($"MVA VARIABLES={vars}",
                If(v.VarText("cat") != "", Sub($"CATEGORICAL={v.VarText("cat")}")),
                If(!v.B("univ"), Sub("NOUNIVARIATE")),
                If(v.B("ttest"), Sub($"TTEST PROB PERCENT={Num(v.S("tpct"), "5")}")),
                If(v.B("mismatch"), Sub("MISMATCH")),
                If(v.B("tpattern"), Sub($"TPATTERN PERCENT={Num(v.S("ppct"), "1")}")),
                If(v.B("listwise"), Sub("LISTWISE")),
                If(v.B("pairwise"), Sub("PAIRWISE")),
                If(v.B("em"), Sub($"EM (ITERATIONS={Num(v.S("emiter"), "25")})")));
        })
        {
            Validate = v => v.Vars("cat").Any(c => v.Vars("vars").Contains(c))
                ? Loc.T("A variable cannot be both quantitative and categorical.", "Bir değişken hem nicel hem kategorik olamaz.") : null,
        };
    }

    /// <summary>A group value for SELECT=LEVEL: numbers as typed, other text quoted.</summary>
    private static string Val(Values v, string id)
    {
        string t = v.S(id).Trim();
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _) ? t : $"'{t.Trim('\'', '"')}'";
    }
}

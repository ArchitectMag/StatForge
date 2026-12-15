using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Dimension Reduction > Multiple Correspondence, Loglinear > Logit (LOGLINEAR), Analyze > Bootstrapping.</summary>
    private static IEnumerable<DialogDef> CategoriesDialogs()
    {
        static bool IsNum(string s, out double d) =>
            double.TryParse(s.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);

        // ================= Analyze > Dimension Reduction > Multiple Correspondence =================
        yield return new DialogDef(Cmd.AnalyzeMca, "Multiple Correspondence Analysis", "Çoklu Uyum Analizi",
        [
            new VarBox("vars", "Analysis Variables", "Analiz Değişkenleri", Min: 2),
            new VarBox("supp", "Supplementary Variables", "Ek Değişkenler"),
            new Field("dim", "Dimensions in solution", "Çözümdeki boyut sayısı", "2", Width: 50),
            new Radio("norm", "Normalization Method", "Normalleştirme Yöntemi",
            [
                new("VPRINCIPAL", "Variable principal", "Değişken temelli"), new("OPRINCIPAL", "Object principal", "Nesne temelli"),
                new("SYMMETRICAL", "Symmetrical", "Simetrik"), new("INDEPENDENT", "Independent", "Bağımsız"),
            ], "VPRINCIPAL"),
            new Sub("Missing...", "Eksik Değerler...",
            [
                new Radio("missing", "Missing values in analysis variables", "Analiz değişkenlerindeki eksik değerler",
                [
                    new("PASSIVE", "Exclude (passive treatment)", "Dışla (pasif işlem)"),
                    new("MODE", "Impute with the mode", "Mod ile doldur"),
                    new("EXTRACAT", "Impute with an extra category", "Ek kategoriyle doldur"),
                    new("LISTWISE", "Exclude objects with missing values", "Eksik değerli nesneleri dışla"),
                ], "PASSIVE"),
            ]),
            new Sub("Output...", "Çıktı...",
            [
                new Check("descrip", "Descriptive statistics", "Betimleyici istatistikler", true),
                new Check("discrim", "Discrimination measures", "Ayırt etme ölçüleri", true),
                new Check("corr", "Correlations of transformed variables", "Dönüştürülmüş değişkenlerin korelasyonları", true),
                new Check("quant", "Category quantifications", "Kategori nicelleştirmeleri"),
                new Check("object", "Object scores", "Nesne puanları"),
                new Check("ocorr", "Correlations of original variables", "Özgün değişkenlerin korelasyonları"),
                new Check("history", "Iteration history", "Yineleme geçmişi"),
            ]),
            new Sub("Plots...", "Grafikler...",
            [
                new Check("pobject", "Object points", "Nesne noktaları", true),
                new Check("pdiscrim", "Discrimination measures", "Ayırt etme ölçüleri", true),
                new Check("pjoint", "Joint category points", "Ortak kategori noktaları"),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("saveobj", "Object scores", "Nesne puanları"),
                new Check("savetr", "Transformed variables", "Dönüştürülmüş değişkenler"),
            ]),
        ], v =>
        {
            var vars = v.Vars("vars").Concat(v.Vars("supp").Where(x => !v.Vars("vars").Contains(x))).ToList();
            string all = string.Join(" ", vars);
            string miss = v.S("missing") switch { "MODE" => "ACTIVE MODEIMPU", "EXTRACAT" => "ACTIVE EXTRACAT", "LISTWISE" => "LISTWISE", _ => "PASSIVE MODEIMPU" };
            string print = Words(v, ("descrip", "DESCRIP"), ("discrim", "DISCRIM"), ("corr", "CORR"), ("quant", "QUANT"), ("object", "OBJECT"), ("ocorr", "OCORR"), ("history", "HISTORY"));
            string plot = Words(v, ("pobject", "OBJECT"), ("pdiscrim", "DISCRIM"), ("pjoint", "JOINTCAT"));
            string save = Words(v, ("saveobj", "OBJECT"), ("savetr", "TRDATA"));
            return Join("MULTIPLE CORRESPONDENCE",
                Sub("VARIABLES=" + all),
                Sub("ANALYSIS=" + all),
                If(v.Vars("supp").Count > 0, Sub($"SUPPLEMENTARY=VARIABLE({string.Join(" ", v.Vars("supp"))})")),
                Sub($"MISSING=ALL({miss})"),
                Sub($"DIMENSION={v.S("dim").Trim()}"),
                Sub("NORMALIZATION=" + v.S("norm")),
                Sub("MAXITER=100"),
                Sub("CRITITER=.00001"),
                Sub("PRINT=" + (print == "" ? "NONE" : print)),
                Sub("PLOT=" + (plot == "" ? "NONE" : plot)),
                If(save != "", Sub("SAVE=" + save)));
        })
        {
            Validate = v =>
            {
                if (v.Vars("vars").Count(x => !v.Vars("supp").Contains(x)) < 2) return Loc.T("At least two analysis variables must be active (not supplementary).", "En az iki analiz değişkeni etkin (ek olmayan) olmalıdır.");
                return int.TryParse(v.S("dim").Trim(), out int d) && d >= 1 ? null : Loc.T("The number of dimensions must be a positive integer.", "Boyut sayısı pozitif bir tam sayı olmalıdır.");
            },
        };

        // ================= Analyze > Loglinear > Logit =================
        yield return new DialogDef(Cmd.AnalyzeLoglinLogit, "Logit Loglinear Analysis", "Logit Loglineer Analiz",
        [
            new VarBox("dep", "Dependent", "Bağımlı", NumericOnly: true, Min: 1),
            new VarBox("factors", "Factor(s)", "Faktör(ler)", NumericOnly: true, Min: 1),
            new VarBox("covs", "Cell Covariate(s)", "Hücre Ortak Değişken(ler)i", NumericOnly: true),
            new Group("Category range (all factors)", "Kategori aralığı (tüm faktörler)",
            [
                new Field("min", "Minimum", "En küçük", "1", Width: 60),
                new Field("max", "Maximum", "En büyük", "2", Width: 60),
            ], Horizontal: true),
            new Radio("model", "Model", "Model",
                [new("SATURATED", "Saturated", "Doymuş"), new("MAIN", "Dependent by each factor", "Bağımlı × her faktör")], "SATURATED"),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Display", "Göster",
                [
                    new Check("freq", "Frequencies", "Frekanslar", true), new Check("resid", "Residuals", "Artıklar", true),
                    new Check("estim", "Estimates", "Kestirimler", true), new Check("cor", "Correlations of estimates", "Kestirim korelasyonları"),
                    new Check("design", "Design matrix", "Tasarım matrisi"),
                ]),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "20", Width: 60),
                new Field("conv", "Convergence", "Yakınsama", "0.001", Width: 60),
                new Field("delta", "Delta", "Delta", "0.5", Width: 60),
            ]),
        ], v =>
        {
            string range = $"({Num(v.S("min"), "1")},{Num(v.S("max"), "2")})";
            string head = $"LOGLINEAR {v.VarText("dep")}{range} BY {v.VarText("factors")}{range}" + (v.Vars("covs").Count > 0 ? " WITH " + v.VarText("covs") : "");
            string print = Words(v, ("freq", "FREQ"), ("resid", "RESID"), ("estim", "ESTIM"), ("cor", "COR"), ("design", "DESIGN"));
            string design = "";
            if (v.S("model") == "MAIN")
            {
                var terms = new List<string> { v.VarText("dep") };
                foreach (var d in v.Vars("dep"))
                    foreach (var f in v.Vars("factors").Concat(v.Vars("covs"))) terms.Add($"{d} BY {f}");
                design = "=" + string.Join(", ", terms);
            }
            return Join(head,
                Sub($"CRITERIA=ITERATE({Num(v.S("iter"), "20")}) CONVERGE({Num(v.S("conv"), "0.001")}) DELTA({Num(v.S("delta"), "0.5")})"),
                Sub("PRINT=" + (print == "" ? "NONE" : print)),
                Sub("DESIGN" + design));
        })
        {
            Validate = v =>
            {
                if (v.Vars("dep").Any(v.Vars("factors").Contains)) return Loc.T("A variable cannot be both dependent and a factor.", "Bir değişken hem bağımlı hem faktör olamaz.");
                if (v.Vars("covs").Any(x => v.Vars("dep").Contains(x) || v.Vars("factors").Contains(x))) return Loc.T("A cell covariate cannot also be a factor.", "Hücre ortak değişkeni faktör olamaz.");
                return IsNum(Num(v.S("min"), "x"), out var a) && IsNum(Num(v.S("max"), "x"), out var b) && a <= b
                    ? null : Loc.T("Enter a category range with minimum ≤ maximum.", "En küçük ≤ en büyük olacak şekilde bir kategori aralığı girin.");
            },
        };

        // ================= Analyze > Bootstrapping =================
        yield return new DialogDef(Cmd.AnalyzeBootstrap, "Bootstrap", "Bootstrap",
        [
            new Radio("method", "Sampling", "Örnekleme",
                [new("SIMPLE", "Simple", "Basit"), new("STRATIFIED", "Stratified", "Tabakalı")], "SIMPLE"),
            new VarBox("strata", "Strata Variables", "Tabaka Değişkenleri"),
            new Group("", "",
            [
                new Field("samples", "Number of samples", "Örneklem sayısı", "1000", Width: 70),
                new Field("level", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 50),
            ], Horizontal: true),
            new Radio("citype", "Confidence Intervals", "Güven Aralıkları",
                [new("PERCENTILE", "Percentile", "Yüzdelik"), new("BCA", "Bias corrected accelerated (BCa)", "Yanlılık düzeltmeli ivmeli (BCa)")], "PERCENTILE"),
            new Check("setseed", "Set seed for Mersenne Twister", "Rastgele sayı tohumunu ayarla"),
            new Field("seed", "Seed", "Tohum", "2000000", Width: 90),
        ], v => (v.B("setseed") ? $"SET SEED={Num(v.S("seed"), "2000000")}.\n" : "") + Join("BOOTSTRAP",
            Sub(v.S("method") == "STRATIFIED" ? $"SAMPLING METHOD=STRATIFIED(STRATA={v.VarText("strata")})" : "SAMPLING METHOD=SIMPLE"),
            Sub($"CRITERIA CILEVEL={Num(v.S("level"), "95")} CITYPE={v.S("citype")} NSAMPLES={Num(v.S("samples"), "1000")}"),
            Sub("MISSING USERMISSING=EXCLUDE")))
        {
            Validate = v =>
            {
                if (v.S("method") == "STRATIFIED" && v.Vars("strata").Count == 0) return Loc.T("Select at least one strata variable for stratified sampling.", "Tabakalı örnekleme için en az bir tabaka değişkeni seçin.");
                if (!int.TryParse(v.S("samples").Trim(), out int n) || n < 1) return Loc.T("The number of samples must be a positive integer.", "Örneklem sayısı pozitif bir tam sayı olmalıdır.");
                if (!IsNum(v.S("level"), out double l) || l <= 0 || l >= 100) return Loc.T("The confidence level must be between 0 and 100.", "Güven düzeyi 0 ile 100 arasında olmalıdır.");
                if (v.B("setseed") && !int.TryParse(v.S("seed").Trim(), out _)) return Loc.T("The seed must be an integer.", "Tohum bir tam sayı olmalıdır.");
                return null;
            },
        };
    }
}

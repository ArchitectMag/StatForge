using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Classify, Survival, P-P / Q-Q plots, Curve Estimation, Replace Missing Values, Shift Values and multiple response sets.</summary>
    private static IEnumerable<DialogDef> ClassifyAndCurveDialogs()
    {
        // ================= Analyze > Classify > K-Means Cluster =================
        yield return new DialogDef(Cmd.AnalyzeKMeans, "K-Means Cluster Analysis", "K-Ortalamalar Kümeleme Analizi",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new VarBox("label", "Label Cases by", "Vakaları Etiketle", Multi: false),
            new Field("k", "Number of Clusters", "Küme Sayısı", "2", Width: 60),
            new Radio("method", "Method", "Yöntem", [new("NOUPDATE", "Iterate and classify", "Yinele ve sınıflandır"), new("UPDATE", "Iterate with running means", "Ortalamaları sürekli güncelleyerek yinele")], "NOUPDATE"),
            new Sub("Iterate...", "Yinele...",
            [
                new Field("iter", "Maximum Iterations", "En fazla yineleme", "10", Width: 60),
                new Field("conv", "Convergence Criterion", "Yakınsama ölçütü", "0", Width: 60),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("saveclus", "Cluster membership", "Küme üyeliği"),
                new Check("savedist", "Distance from cluster center", "Küme merkezine uzaklık"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Statistics", "İstatistikler",
                [
                    new Check("initial", "Initial cluster centers", "Başlangıç küme merkezleri", true),
                    new Check("anova", "ANOVA table", "ANOVA tablosu"),
                    new Check("member", "Cluster information for each case", "Her vaka için küme bilgisi"),
                    new Check("distan", "Distances between final centers", "Son merkezler arasındaki uzaklıklar"),
                ]),
                new Radio("miss", "Missing Values", "Eksik Değerler", [new("LISTWISE", "Exclude cases listwise", "Vakaları liste bazında dışla"), new("PAIRWISE", "Exclude cases pairwise", "Vakaları çift bazında dışla")], "LISTWISE"),
            ]),
        ], v =>
        {
            string print = Words(v, ("initial", "INITIAL"), ("anova", "ANOVA"), ("member", "CLUSTER"), ("distan", "DISTAN"));
            if (v.Var("label") is { } id) print = $"ID({id}) " + print;
            string save = Words(v, ("saveclus", "CLUSTER"), ("savedist", "DISTANCE"));
            return Join($"QUICK CLUSTER {v.VarText("vars")}",
                Sub($"MISSING={v.S("miss")}"),
                Sub($"CRITERIA=CLUSTER({Num(v.S("k"), "2")}) MXITER({Num(v.S("iter"), "10")}) CONVERGE({Num(v.S("conv"), "0")})"),
                Sub($"METHOD=KMEANS({v.S("method")})"),
                If(save != "", Sub($"SAVE {save}")),
                Sub($"PRINT {(print.Trim() == "" ? "INITIAL" : print.Trim())}"));
        })
        {
            Validate = v => int.TryParse(v.S("k"), out int k) && k >= 2 ? null : Loc.T("The number of clusters must be at least 2.", "Küme sayısı en az 2 olmalıdır."),
        };

        // ================= Analyze > Classify > Hierarchical Cluster =================
        yield return new DialogDef(Cmd.AnalyzeHierarchical, "Hierarchical Cluster Analysis", "Hiyerarşik Kümeleme Analizi",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new VarBox("label", "Label Cases by", "Vakaları Etiketle", Multi: false),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("schedule", "Agglomeration schedule", "Birleştirme çizelgesi", true),
                new Check("prox", "Proximity matrix", "Yakınlık matrisi"),
                new Radio("member", "Cluster Membership", "Küme Üyeliği",
                    [new("NONE", "None", "Hiçbiri"), new("SINGLE", "Single solution", "Tek çözüm"), new("RANGE", "Range of solutions", "Çözüm aralığı")], "NONE"),
                new Field("mfrom", "Number of clusters (or minimum)", "Küme sayısı (veya en az)", "2", Width: 60),
                new Field("mto", "Maximum number of clusters", "En fazla küme sayısı", "4", Width: 60),
            ]),
            new Sub("Plots...", "Grafikler...", [new Check("dendro", "Dendrogram", "Dendrogram")]),
            new Sub("Method...", "Yöntem...",
            [
                new Radio("method", "Cluster Method", "Kümeleme Yöntemi",
                [
                    new("BAVERAGE", "Between-groups linkage", "Gruplar arası bağlantı"), new("WAVERAGE", "Within-groups linkage", "Grup içi bağlantı"),
                    new("SINGLE", "Nearest neighbor", "En yakın komşu"), new("COMPLETE", "Furthest neighbor", "En uzak komşu"),
                    new("CENTROID", "Centroid clustering", "Merkez kümeleme"), new("MEDIAN", "Median clustering", "Ortanca kümeleme"), new("WARD", "Ward's method", "Ward yöntemi"),
                ], "BAVERAGE"),
                new Radio("measure", "Measure (Interval)", "Ölçü (Aralık)",
                [
                    new("SEUCLID", "Squared Euclidean distance", "Kareli Öklid uzaklığı"), new("EUCLID", "Euclidean distance", "Öklid uzaklığı"),
                    new("BLOCK", "Block", "Blok"), new("CHEBYCHEV", "Chebychev", "Chebychev"),
                    new("COSINE", "Cosine", "Kosinüs"), new("CORRELATION", "Pearson correlation", "Pearson korelasyonu"),
                ], "SEUCLID"),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Radio("save", "Cluster Membership", "Küme Üyeliği",
                    [new("NONE", "None", "Hiçbiri"), new("SINGLE", "Single solution", "Tek çözüm"), new("RANGE", "Range of solutions", "Çözüm aralığı")], "NONE"),
                new Field("sfrom", "Number of clusters (or minimum)", "Küme sayısı (veya en az)", "2", Width: 60),
                new Field("sto", "Maximum number of clusters", "En fazla küme sayısı", "4", Width: 60),
            ]),
        ], v =>
        {
            string Range(string mode, string from, string to) => mode == "RANGE" ? $"CLUSTER({Num(v.S(from), "2")},{Num(v.S(to), "4")})" : $"CLUSTER({Num(v.S(from), "2")})";
            var print = new List<string>();
            if (v.B("schedule")) print.Add("SCHEDULE");
            if (v.B("prox")) print.Add("DISTANCE");
            if (v.S("member") != "NONE") print.Add(Range(v.S("member"), "mfrom", "mto"));
            bool similarity = v.S("measure") is "COSINE" or "CORRELATION";
            string method = similarity && v.S("method") is "CENTROID" or "MEDIAN" or "WARD" ? "BAVERAGE" : v.S("method");
            return Join($"CLUSTER {v.VarText("vars")}",
                Sub($"METHOD {method}"),
                Sub($"MEASURE={v.S("measure")}"),
                If(v.Var("label") != null, Sub($"ID={v.Var("label")}")),
                Sub($"PRINT {(print.Count == 0 ? "NONE" : string.Join(" ", print))}"),
                Sub($"PLOT {(v.B("dendro") ? "DENDROGRAM" : "NONE")}"),
                If(v.S("save") != "NONE", Sub($"SAVE {Range(v.S("save"), "sfrom", "sto")}")));
        });

        // ================= Analyze > Classify > Discriminant =================
        yield return new DialogDef(Cmd.AnalyzeDiscriminant, "Discriminant Analysis", "Diskriminant Analizi",
        [
            new VarBox("group", "Grouping Variable", "Gruplama Değişkeni", Multi: false, NumericOnly: true, Min: 1),
            new Field("gmin", "Minimum", "En küçük", "1", Required: true, Width: 60),
            new Field("gmax", "Maximum", "En büyük", "2", Required: true, Width: 60),
            new VarBox("ind", "Independents", "Bağımsızlar", NumericOnly: true, Min: 1),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Descriptives", "Tanımlayıcılar",
                    [new Check("mean", "Means", "Ortalamalar"), new Check("univf", "Univariate ANOVAs", "Tek değişkenli ANOVA'lar"), new Check("boxm", "Box's M", "Box'ın M'si")]),
                new Group("Function Coefficients", "Fonksiyon Katsayıları",
                    [new Check("coeff", "Fisher's", "Fisher"), new Check("raw", "Unstandardized", "Standartlaştırılmamış")]),
                new Group("Matrices", "Matrisler",
                    [new Check("corr", "Within-groups correlation", "Grup içi korelasyon"), new Check("cov", "Within-groups covariance", "Grup içi kovaryans")]),
            ]),
            new Sub("Classify...", "Sınıflandır...",
            [
                new Radio("priors", "Prior Probabilities", "Önsel Olasılıklar",
                    [new("EQUAL", "All groups equal", "Tüm gruplar eşit"), new("SIZE", "Compute from group sizes", "Grup büyüklüklerinden hesapla")], "EQUAL"),
                new Check("table", "Summary table", "Özet tablo", true),
            ]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("sclass", "Predicted group membership", "Tahmin edilen grup üyeliği"),
                new Check("sscores", "Discriminant scores", "Diskriminant puanları"),
                new Check("sprobs", "Probabilities of group membership", "Grup üyeliği olasılıkları"),
            ]),
        ], v =>
        {
            string stats = Words(v, ("mean", "MEAN STDDEV"), ("univf", "UNIVF"), ("boxm", "BOXM"), ("coeff", "COEFF"), ("raw", "RAW"), ("corr", "CORR"), ("cov", "COV"), ("table", "TABLE"));
            string save = Words(v, ("sclass", "CLASS"), ("sscores", "SCORES"), ("sprobs", "PROBS"));
            return Join("DISCRIMINANT",
                Sub($"GROUPS={v.Var("group")}({Num(v.S("gmin"), "1")} {Num(v.S("gmax"), "2")})"),
                Sub($"VARIABLES={v.VarText("ind")}"),
                Sub("ANALYSIS ALL"),
                If(save != "", Sub($"SAVE={save}")),
                Sub($"PRIORS {v.S("priors")}"),
                If(stats != "", Sub($"STATISTICS={stats}")),
                Sub("CLASSIFY=NONMISSING POOLED"));
        })
        {
            Validate = v => double.TryParse(v.S("gmin"), out double a) && double.TryParse(v.S("gmax"), out double b) && b > a
                ? null : Loc.T("Define the range of the grouping variable (Maximum must be larger than Minimum).", "Gruplama değişkeninin aralığını tanımlayın (En büyük, En küçük'ten büyük olmalıdır)."),
        };

        // ================= Analyze > Classify > ROC Curve =================
        yield return new DialogDef(Cmd.AnalyzeRoc, "ROC Curve", "ROC Eğrisi",
        [
            new VarBox("vars", "Test Variable", "Test Değişkeni", NumericOnly: true, Min: 1),
            new VarBox("var", "State Variable", "Durum Değişkeni", Multi: false, Min: 1),
            new Field("value", "Value of State Variable", "Durum Değişkeninin Değeri", "1", Required: true, Width: 80),
            new Group("Display", "Görüntüle",
            [
                new Check("curve", "ROC Curve", "ROC Eğrisi", true), new Check("ref", "With diagonal reference line", "Köşegen başvuru çizgisiyle"),
                new Check("se", "Standard error and confidence interval", "Standart hata ve güven aralığı"), new Check("coord", "Coordinate points of the ROC Curve", "ROC eğrisinin koordinat noktaları"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Radio("testpos", "Test Direction", "Test Yönü",
                    [new("LARGE", "Larger test result indicates more positive test", "Büyük test sonucu daha pozitif testi gösterir"), new("SMALL", "Smaller test result indicates more positive test", "Küçük test sonucu daha pozitif testi gösterir")], "LARGE"),
                new Radio("cutoff", "Classification", "Sınıflandırma",
                    [new("INCLUDE", "Include cutoff value for positive classification", "Pozitif sınıflandırma için kesim değerini dahil et"), new("EXCLUDE", "Exclude cutoff value for positive classification", "Pozitif sınıflandırma için kesim değerini dışla")], "INCLUDE"),
                new Field("ci", "Confidence Level (%)", "Güven Düzeyi (%)", "95", Width: 60),
            ]),
        ], v =>
        {
            string plot = v.B("curve") ? (v.B("ref") ? "CURVE(REFERENCE)" : "CURVE") : "NONE";
            string print = Words(v, ("se", "SE"), ("coord", "COORDINATES"));
            return Join($"ROC {v.VarText("vars")} BY {v.Var("var")} ({v.Lit(v.Var("var"), v.S("value"))})",
                Sub($"PLOT={plot}"),
                If(print != "", Sub($"PRINT={print}")),
                Sub($"CRITERIA=CUTOFF({v.S("cutoff")}) TESTPOS({v.S("testpos")}) DISTRIBUTION(FREE) CI({Percent(v.S("ci"))})"),
                Sub("MISSING=EXCLUDE"));
        });

        // ================= Analyze > Survival > Kaplan-Meier =================
        yield return new DialogDef(Cmd.AnalyzeKaplanMeier, "Kaplan-Meier", "Kaplan-Meier",
        [
            new VarBox("var", "Time", "Zaman", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("status", "Status", "Durum", Multi: false, NumericOnly: true, Min: 1),
            new Field("event", "Value indicating event has occurred", "Olayın gerçekleştiğini gösteren değer", "1", Required: true, Width: 80),
            new VarBox("factor", "Factor", "Faktör", Multi: false),
            new Sub("Compare Factor...", "Faktörü Karşılaştır...",
            [
                new Group("Test Statistics", "Test İstatistikleri",
                    [new Check("logrank", "Log rank", "Log sıra", true), new Check("breslow", "Breslow", "Breslow"), new Check("tarone", "Tarone-Ware", "Tarone-Ware")]),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Statistics", "İstatistikler",
                [
                    new Check("table", "Survival table(s)", "Sağkalım tablo(lar)ı", true), new Check("mean", "Mean and median survival", "Ortalama ve ortanca sağkalım", true),
                    new Check("quart", "Quartiles", "Çeyrekler"),
                ]),
                new Group("Plots", "Grafikler",
                [
                    new Check("psurv", "Survival", "Sağkalım"), new Check("phaz", "Hazard", "Tehlike"),
                    new Check("plog", "Log survival", "Log sağkalım"), new Check("poms", "One minus survival", "Bir eksi sağkalım"),
                ]),
            ]),
        ], v =>
        {
            string print = Words(v, ("table", "TABLE"), ("mean", "MEAN"));
            string plot = Words(v, ("psurv", "SURVIVAL"), ("phaz", "HAZARD"), ("plog", "LOGSURV"), ("poms", "OMS"));
            string test = Words(v, ("logrank", "LOGRANK"), ("breslow", "BRESLOW"), ("tarone", "TARONE"));
            bool hasFactor = v.Var("factor") != null;
            return Join($"KM {v.Var("var")}{(hasFactor ? $" BY {v.Var("factor")}" : "")}",
                Sub($"STATUS={v.Var("status")}({Num(v.S("event"), "1")})"),
                Sub($"PRINT {(print == "" ? "NONE" : print)}"),
                If(v.B("quart"), Sub("PERCENTILES")),
                If(plot != "", Sub($"PLOT {plot}")),
                If(hasFactor && test != "", Sub($"TEST {test}")),
                If(hasFactor && test != "", Sub("COMPARE OVERALL POOLED")));
        });

        // ================= Analyze > Descriptive Statistics > P-P / Q-Q Plots =================
        foreach (var (cmd, type, en, tr) in new[] { (Cmd.AnalyzePPlot, "P-P", "P-P Plots", "P-P Çizimleri"), (Cmd.AnalyzeQQPlot, "Q-Q", "Q-Q Plots", "Q-Q Çizimleri") })
        {
            yield return new DialogDef(cmd, en, tr,
            [
                new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
                new Radio("dist", "Test Distribution", "Test Dağılımı",
                [
                    new("NORMAL", "Normal", "Normal"), new("EXPONENTIAL", "Exponential", "Üstel"), new("UNIFORM", "Uniform", "Tekdüze"),
                    new("LOGISTIC", "Logistic", "Lojistik"), new("LAPLACE", "Laplace", "Laplace"),
                ], "NORMAL"),
                new Radio("fraction", "Proportion Estimation Formula", "Oran Tahmin Formülü",
                    [new("BLOM", "Blom's", "Blom"), new("RANKIT", "Rankit", "Rankit"), new("TUKEY", "Tukey's", "Tukey"), new("VW", "Van der Waerden's", "Van der Waerden")], "BLOM"),
                new Radio("ties", "Rank Assigned to Ties", "Bağlara Atanan Sıra",
                    [new("MEAN", "Mean", "Ortalama"), new("HIGH", "High", "Yüksek"), new("LOW", "Low", "Düşük"), new("BREAK", "Break ties arbitrarily", "Bağları rastgele çöz")], "MEAN"),
            ], v => Join($"PPLOT {v.VarText("vars")}",
                Sub($"TYPE={type}"),
                Sub($"DIST={v.S("dist")}"),
                Sub($"FRACTION={v.S("fraction")}"),
                Sub($"TIES={v.S("ties")}")));
        }

        // ================= Analyze > Regression > Curve Estimation =================
        yield return new DialogDef(Cmd.AnalyzeCurveEstimation, "Curve Estimation", "Eğri Tahmini",
        [
            new VarBox("dep", "Dependent(s)", "Bağımlı(lar)", NumericOnly: true, Min: 1),
            new VarBox("ind", "Independent Variable", "Bağımsız Değişken", Multi: false, NumericOnly: true, Min: 1),
            new Group("Models", "Modeller",
            [
                new Check("lin", "Linear", "Doğrusal", true), new Check("qua", "Quadratic", "Karesel"), new Check("cub", "Cubic", "Kübik"),
                new Check("log", "Logarithmic", "Logaritmik"), new Check("inv", "Inverse", "Ters"), new Check("pow", "Power", "Kuvvet"),
                new Check("com", "Compound", "Bileşik"), new Check("s", "S", "S"), new Check("gro", "Growth", "Büyüme"), new Check("exp", "Exponential", "Üstel"),
            ], Horizontal: false),
            new Check("const", "Include constant in equation", "Denkleme sabit ekle", true),
            new Check("plot", "Plot models", "Modelleri çiz", true),
            new Check("anova", "Display ANOVA table", "ANOVA tablosunu göster"),
        ], v =>
        {
            string models = Words(v, ("lin", "LINEAR"), ("log", "LOGARITHMIC"), ("inv", "INVERSE"), ("qua", "QUADRATIC"), ("cub", "CUBIC"),
                ("com", "COMPOUND"), ("pow", "POWER"), ("s", "S"), ("gro", "GROWTH"), ("exp", "EXPONENTIAL"));
            return Join("CURVEFIT",
                Sub($"VARIABLES={v.VarText("dep")} WITH {v.Var("ind")}"),
                Sub(v.B("const") ? "CONSTANT" : "NOCONSTANT"),
                Sub($"MODEL={(models == "" ? "LINEAR" : models)}"),
                If(v.B("anova"), Sub("PRINT ANOVA")),
                Sub($"PLOT {(v.B("plot") ? "FIT" : "NONE")}"));
        });

        // ================= Transform > Replace Missing Values =================
        yield return new DialogDef(Cmd.TransformReplaceMissing, "Replace Missing Values", "Eksik Değerleri Değiştir",
        [
            new VarBox("vars", "New Variable(s)", "Yeni Değişken(ler)", NumericOnly: true, Min: 1),
            new Radio("method", "Method", "Yöntem",
            [
                new("SMEAN", "Series mean", "Seri ortalaması"), new("MEAN", "Mean of nearby points", "Yakın noktaların ortalaması"),
                new("MEDIAN", "Median of nearby points", "Yakın noktaların ortancası"), new("LINT", "Linear interpolation", "Doğrusal ara değer"),
                new("TREND", "Linear trend at point", "Noktadaki doğrusal eğilim"),
            ], "SMEAN"),
            new Radio("spanall", "Span of Nearby Points", "Yakın Noktaların Aralığı", [new("NUM", "Number", "Sayı"), new("ALL", "All", "Tümü")], "NUM"),
            new Field("span", "Number", "Sayı", "2", Width: 60),
        ], v =>
        {
            string m = v.S("method");
            string span = m is "MEAN" or "MEDIAN" ? "," + (v.S("spanall") == "ALL" ? "ALL" : Num(v.S("span"), "2")) : "";
            var taken = new HashSet<string>(v.Dataset.Variables.Select(x => x.Name), StringComparer.OrdinalIgnoreCase);
            var lines = v.Vars("vars").Select(n =>
            {
                string name = n.Length > 60 ? n[..60] : n;
                string target = name + "_1";
                for (int k = 2; taken.Contains(target); k++) target = $"{name}_{k}";
                taken.Add(target);
                return Sub($"{target}={m}({n}{span})");
            });
            return Join(["RMV", .. lines]);
        });

        // ================= Transform > Shift Values =================
        yield return new DialogDef(Cmd.TransformShiftValues, "Shift Values", "Değerleri Kaydır",
        [
            new VarBox("var", "Variable", "Değişken", Multi: false, Min: 1),
            new Field("name", "Name", "Ad", "", Required: true, Width: 160),
            new Radio("dir", "Shift", "Kaydırma", [new("LAG", "Get value from earlier case (lag)", "Önceki vakadan değer al (gecikme)"), new("LEAD", "Get value from following case (lead)", "Sonraki vakadan değer al (öncül)")], "LAG"),
            new Field("n", "Number of cases to shift", "Kaydırılacak vaka sayısı", "1", Width: 60),
        ], v => Join($"SHIFT VALUES VARIABLE={v.Var("var")} RESULT={v.S("name").Trim()} {v.S("dir")}={Num(v.S("n"), "1")}"))
        {
            Validate = v => v.Dataset.Find(v.S("name").Trim()) != null
                ? Loc.T("A variable with this name already exists.", "Bu adda bir değişken zaten var.") : null,
        };

        // ================= Data > Define Multiple Response Sets =================
        yield return new DialogDef(Cmd.DataDefineMrSets, "Define Multiple Response Sets", "Birden Çok Yanıt Kümesi Tanımla",
        [
            new VarBox("vars", "Variables in Set", "Kümedeki Değişkenler", Min: 2),
            new Field("name", "Set Name ($ is added)", "Küme Adı ($ eklenir)", "", Required: true, Width: 160),
            new Field("label", "Set Label", "Küme Etiketi", "", Width: 220),
            new Radio("coding", "Variable Coding", "Değişken Kodlaması", [new("MD", "Dichotomies", "İkili"), new("MC", "Categories", "Kategoriler")], "MD"),
            new Field("value", "Counted value", "Sayılan değer", "1", Width: 80),
        ], v =>
        {
            string name = "$" + v.S("name").Trim().TrimStart('$');
            string label = v.S("label").Trim() is { Length: > 0 } l ? $" LABEL={Quote(l)}" : "";
            string vars = v.VarText("vars");
            return v.S("coding") == "MD"
                ? Join("MRSETS", Sub($"MDGROUP NAME={name}{label} VARIABLES={vars} VALUE={v.Lit(v.Var("vars"), v.S("value"))}"), Sub($"DISPLAY NAME=[{name}]"))
                : Join("MRSETS", Sub($"MCGROUP NAME={name}{label} VARIABLES={vars}"), Sub($"DISPLAY NAME=[{name}]"));
        });
    }
}

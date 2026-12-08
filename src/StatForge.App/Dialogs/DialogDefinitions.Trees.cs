using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Classify > TwoStep Cluster and Tree; Transform > Create Time Series.</summary>
    private static IEnumerable<DialogDef> TreeClusterDialogs()
    {
        static bool IsInt(string s, int min) => int.TryParse(s.Trim(), out int v) && v >= min;

        // ================= Analyze > Classify > TwoStep Cluster =================
        yield return new DialogDef(Cmd.AnalyzeTwoStep, "TwoStep Cluster Analysis", "İki Aşamalı Kümeleme Analizi",
        [
            new VarBox("cats", "Categorical Variables", "Kategorik Değişkenler"),
            new VarBox("conts", "Continuous Variables", "Sürekli Değişkenler", NumericOnly: true),
            new Radio("distance", "Distance Measure", "Uzaklık Ölçüsü", [new("LIKELIHOOD", "Log-likelihood", "Log-olabilirlik"), new("EUCLIDEAN", "Euclidean", "Öklid")], "LIKELIHOOD"),
            new Radio("number", "Number of Clusters", "Küme Sayısı", [new("AUTO", "Determine automatically", "Otomatik belirle"), new("FIXED", "Specify fixed", "Sabit belirt")], "AUTO"),
            new Group("", "",
            [
                new Field("max", "Maximum", "En fazla", "15", Width: 50),
                new Field("fixed", "Number", "Sayı", "3", Width: 50),
            ], Horizontal: true),
            new Radio("criterion", "Clustering Criterion", "Kümeleme Ölçütü", [new("BIC", "Schwarz's Bayesian Criterion (BIC)", "Schwarz Bayes Ölçütü (BIC)"), new("AIC", "Akaike's Information Criterion (AIC)", "Akaike Bilgi Ölçütü (AIC)")], "BIC"),
            new Check("save", "Create cluster membership variable", "Küme üyeliği değişkeni oluştur", true),
        ], v => Join("TWOSTEP CLUSTER",
            If(v.Vars("cats").Count > 0, Sub($"CATEGORICAL VARIABLES={v.VarText("cats")}")),
            If(v.Vars("conts").Count > 0, Sub($"CONTINUOUS VARIABLES={v.VarText("conts")}")),
            Sub($"DISTANCE {v.S("distance")}"),
            Sub(v.S("number") == "FIXED" ? $"NUMCLUSTERS FIXED={v.S("fixed").Trim()}" : $"NUMCLUSTERS AUTO {v.S("max").Trim()} {v.S("criterion")}"),
            Sub("HANDLENOISE 0"),
            Sub("CRITERIA INITHRESHOLD(0) MXBRANCH(8) MXLEVEL(3)"),
            Sub("PRINT IC COUNT SUMMARY"),
            If(v.B("save"), Sub("SAVE VARIABLE=TSC_" + DateTime.Now.ToString("HHmmss")))))
        {
            Validate = v =>
            {
                if (v.Vars("cats").Count + v.Vars("conts").Count == 0) return Loc.T("Select at least one variable.", "En az bir değişken seçin.");
                if (v.S("distance") == "EUCLIDEAN" && v.Vars("cats").Count > 0) return Loc.T("The Euclidean distance can be used only with continuous variables.", "Öklid uzaklığı yalnızca sürekli değişkenlerle kullanılabilir.");
                if (v.S("number") == "FIXED" ? !IsInt(v.S("fixed"), 1) : !IsInt(v.S("max"), 2)) return Loc.T("Enter a valid number of clusters.", "Geçerli bir küme sayısı girin.");
                return null;
            },
        };

        // ================= Analyze > Classify > Tree =================
        yield return new DialogDef(Cmd.AnalyzeTree, "Decision Tree", "Karar Ağacı",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            new VarBox("indep", "Independent Variables", "Bağımsız Değişkenler", Min: 1),
            new Radio("method", "Growing Method", "Büyütme Yöntemi", [new("CHAID", "CHAID", "CHAID"), new("EXHAUSTIVECHAID", "Exhaustive CHAID", "Kapsamlı CHAID"), new("CRT", "CRT", "CRT")], "CHAID"),
            new Group("Growth Limits", "Büyüme Sınırları",
            [
                new Field("depth", "Maximum depth (blank: automatic)", "En fazla derinlik (boş: otomatik)", "", Width: 50),
                new Field("parent", "Minimum cases in parent node", "Üst düğümde en az vaka", "100", Width: 50),
                new Field("child", "Minimum cases in child node", "Alt düğümde en az vaka", "50", Width: 50),
            ]),
            new Group("Save", "Kaydet",
            [
                new Check("nodeid", "Terminal node number", "Uç düğüm numarası"),
                new Check("predval", "Predicted value", "Tahmin edilen değer"),
                new Check("predprob", "Predicted probabilities", "Tahmin edilen olasılıklar"),
            ]),
        ], v =>
        {
            string save = Words(v, ("nodeid", "NODEID"), ("predval", "PREDVAL"), ("predprob", "PREDPROB"));
            string depth = IsInt(v.S("depth"), 1) ? v.S("depth").Trim() : "AUTO";
            return Join($"TREE {v.VarText("dep")} BY {v.VarText("indep")}",
                Sub("TREE DISPLAY=TOPDOWN NODES=STATISTICS"),
                Sub("PRINT MODELSUMMARY CLASSIFICATION RISK"),
                Sub($"METHOD TYPE={v.S("method")}"),
                Sub($"GROWTHLIMIT MAXDEPTH={depth} MINPARENTSIZE={v.S("parent").Trim()} MINCHILDSIZE={v.S("child").Trim()}"),
                Sub("VALIDATION TYPE=NONE"),
                If(v.S("method") != "CRT", Sub("CHAID ALPHASPLIT=0.05 ALPHAMERGE=0.05 SPLITMERGED=NO CHISQUARE=PEARSON CONVERGE=0.001 MAXITERATIONS=100 ADJUST=BONFERRONI INTERVALS=10")),
                If(v.S("method") == "CRT", Sub("CRT IMPURITY=GINI MINIMPROVEMENT=0.0001")),
                If(save.Length > 0, Sub($"SAVE {save}")));
        })
        {
            Validate = v =>
            {
                if (v.Vars("indep").Any(x => v.Vars("dep").Contains(x))) return Loc.T("The dependent variable cannot also be an independent variable.", "Bağımlı değişken aynı zamanda bağımsız değişken olamaz.");
                if (!IsInt(v.S("parent"), 2) || !IsInt(v.S("child"), 1)) return Loc.T("Enter valid minimum node sizes.", "Geçerli en az düğüm büyüklükleri girin.");
                if (int.Parse(v.S("child").Trim()) >= int.Parse(v.S("parent").Trim())) return Loc.T("The child node minimum must be less than the parent node minimum.", "Alt düğüm en azı, üst düğüm en azından küçük olmalıdır.");
                if (v.S("depth").Trim().Length > 0 && !IsInt(v.S("depth"), 1)) return Loc.T("The maximum depth must be a positive integer.", "En fazla derinlik pozitif bir tamsayı olmalıdır.");
                return null;
            },
        };

        // ================= Transform > Create Time Series =================
        yield return new DialogDef(Cmd.TransformCreateTs, "Create Time Series", "Zaman Serisi Oluştur",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new Radio("func", "Function", "İşlev",
            [
                new("DIFF", "Difference", "Fark"), new("SDIFF", "Seasonal difference", "Mevsimsel fark"), new("MA", "Centered moving average", "Merkezi hareketli ortalama"),
                new("PMA", "Prior moving average", "Önceki hareketli ortalama"), new("RMED", "Running median", "Hareketli medyan"), new("CSUM", "Cumulative sum", "Kümülatif toplam"),
                new("LAG", "Lag", "Gecikme"), new("LEAD", "Lead", "Öncü"),
            ], "DIFF"),
            new Field("order", "Order / span", "Derece / aralık", "1", Width: 50),
            new Field("period", "Periodicity (seasonal difference)", "Periyot (mevsimsel fark)", "12", Width: 50),
            new Field("suffix", "Suffix for new names", "Yeni adlar için sonek", "_1", Width: 60),
        ], v =>
        {
            string f = v.S("func");
            string arg(string name) => f switch
            {
                "CSUM" => name,
                "SDIFF" => $"{name} {v.S("order").Trim()} {v.S("period").Trim()}",
                _ => $"{name} {v.S("order").Trim()}",
            };
            var specs = v.Vars("vars").Select((name, i) => (i == 0 ? "CREATE " : "  /") + $"{name}{v.S("suffix").Trim()}={f}({arg(name)})").ToArray();
            return Join(specs);
        })
        {
            Validate = v =>
            {
                if (v.S("func") != "CSUM" && !IsInt(v.S("order"), 1)) return Loc.T("The order or span must be a positive integer.", "Derece veya aralık pozitif bir tamsayı olmalıdır.");
                if (v.S("func") == "SDIFF" && !IsInt(v.S("period"), 2)) return Loc.T("The periodicity must be at least 2.", "Periyot en az 2 olmalıdır.");
                if (!System.Text.RegularExpressions.Regex.IsMatch(v.S("suffix").Trim(), @"^[\w.@#$]+$")) return Loc.T("Enter a valid suffix.", "Geçerli bir sonek girin.");
                return null;
            },
        };
    }
}

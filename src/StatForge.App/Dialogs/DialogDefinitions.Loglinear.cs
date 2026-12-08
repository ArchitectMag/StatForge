using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Loglinear > General / Model Selection, Dimension Reduction > Correspondence Analysis, Reports > OLAP Cubes.</summary>
    private static IEnumerable<DialogDef> LoglinearAndCubesDialogs()
    {
        // ================= Analyze > Loglinear > Model Selection (HILOGLINEAR) =================
        yield return new DialogDef(Cmd.AnalyzeLoglinModelSelection, "Model Selection Loglinear Analysis", "Model Seçimli Loglineer Analiz",
        [
            new VarBox("factors", "Factors", "Faktörler", NumericOnly: true, Min: 2),
            new Field("min", "Factor range: minimum", "Faktör aralığı: en küçük", "1", Width: 60),
            new Field("max", "Factor range: maximum", "Faktör aralığı: en büyük", "2", Width: 60),
            new Radio("method", "Model Building", "Model Oluşturma",
                [new("BACKWARD", "Use backward elimination", "Geriye doğru eleme kullan"), new("ENTER", "Enter in single step", "Tek adımda gir")], "BACKWARD"),
            new Field("maxsteps", "Maximum steps", "En fazla adım", "10", Width: 60),
            new Field("prob", "Probability for removal", "Çıkarma olasılığı", "0.05", Width: 60),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Display", "Göster", [new Check("freq", "Frequencies", "Frekanslar", true), new Check("resid", "Residuals", "Artıklar", true)]),
                new Group("Display for Saturated Model", "Doymuş Model İçin Göster",
                    [new Check("estim", "Parameter estimates", "Parametre kestirimleri"), new Check("assoc", "Association table", "İlişki tablosu")]),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "20", Width: 60),
                new Field("delta", "Delta", "Delta", "0.5", Width: 60),
            ]),
        ], v =>
        {
            string range = $"({Num(v.S("min"), "1")},{Num(v.S("max"), "2")})";
            string print = Words(v, ("freq", "FREQ"), ("resid", "RESID"), ("estim", "ESTIM"), ("assoc", "ASSOCIATION"));
            return Join($"HILOGLINEAR {v.VarText("factors")}{range}",
                If(v.S("method") == "BACKWARD", Sub("METHOD=BACKWARD")),
                Sub($"CRITERIA MAXSTEPS({Num(v.S("maxsteps"), "10")}) P({Num(v.S("prob"), "0.05")}) ITERATE({Num(v.S("iter"), "20")}) DELTA({Num(v.S("delta"), "0.5")})"),
                Sub($"PRINT={(print == "" ? "NONE" : print)}"),
                Sub("DESIGN"));
        })
        {
            Validate = v => double.TryParse(Num(v.S("min"), "x"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a)
                && double.TryParse(Num(v.S("max"), "x"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b) && a <= b
                ? null : Loc.T("Enter a factor range with minimum ≤ maximum.", "En küçük ≤ en büyük olacak şekilde bir faktör aralığı girin."),
        };

        // ================= Analyze > Loglinear > General (GENLOG) =================
        yield return new DialogDef(Cmd.AnalyzeLoglinGeneral, "General Loglinear Analysis", "Genel Loglineer Analiz",
        [
            new VarBox("factors", "Factors", "Faktörler", Min: 1),
            new VarBox("covs", "Cell Covariates", "Hücre Ortak Değişkenleri", NumericOnly: true),
            new Radio("model", "Distribution of Cell Counts", "Hücre Sayılarının Dağılımı",
                [new("POISSON", "Poisson", "Poisson"), new("MULTINOMIAL", "Multinomial", "Çok terimli")], "POISSON"),
            new Sub("Options...", "Seçenekler...",
            [
                new Group("Display", "Göster",
                [
                    new Check("freq", "Frequencies", "Frekanslar", true), new Check("resid", "Residuals", "Artıklar", true),
                    new Check("estim", "Estimates", "Kestirimler"),
                ]),
                new Field("level", "Confidence interval (%)", "Güven aralığı (%)", "95", Width: 60),
                new Field("iter", "Maximum iterations", "En fazla yineleme", "20", Width: 60),
                new Field("delta", "Delta", "Delta", "0.5", Width: 60),
            ]),
        ], v =>
        {
            string spec = v.VarText("factors") + (v.VarText("covs") != "" ? " WITH " + v.VarText("covs") : "");
            string print = Words(v, ("freq", "FREQ"), ("resid", "RESID"), ("estim", "ESTIM"));
            return Join($"GENLOG {spec}",
                Sub($"MODEL={v.S("model")}"),
                Sub($"PRINT={(print == "" ? "NONE" : print)}"),
                Sub($"CRITERIA ITERATE({Num(v.S("iter"), "20")}) DELTA({Num(v.S("delta"), "0.5")}) CIN({Num(v.S("level"), "95")})"),
                Sub("DESIGN"));
        })
        {
            Validate = v => v.Vars("covs").Any(c => v.Vars("factors").Contains(c))
                ? Loc.T("A variable cannot be both a factor and a cell covariate.", "Bir değişken hem faktör hem hücre ortak değişkeni olamaz.") : null,
        };

        // ================= Analyze > Dimension Reduction > Correspondence Analysis =================
        yield return new DialogDef(Cmd.AnalyzeCorrespondence, "Correspondence Analysis", "Uyum Analizi",
        [
            new VarBox("row", "Row", "Satır", Multi: false, Min: 1),
            new Field("rmin", "Row range: minimum (empty = all values)", "Satır aralığı: en küçük (boş = tüm değerler)", "", Width: 60),
            new Field("rmax", "Row range: maximum", "Satır aralığı: en büyük", "", Width: 60),
            new VarBox("col", "Column", "Sütun", Multi: false, Min: 1),
            new Field("cmin", "Column range: minimum (empty = all values)", "Sütun aralığı: en küçük (boş = tüm değerler)", "", Width: 60),
            new Field("cmax", "Column range: maximum", "Sütun aralığı: en büyük", "", Width: 60),
            new Sub("Model...", "Model...",
            [
                new Field("dims", "Dimensions in solution", "Çözümdeki boyut sayısı", "2", Width: 60),
                new Radio("norm", "Normalization Method", "Normalleştirme Yöntemi",
                [
                    new("SYMMETRICAL", "Symmetrical", "Simetrik"), new("PRINCIPAL", "Principal", "Temel"),
                    new("RPRINCIPAL", "Row principal", "Satır temel"), new("CPRINCIPAL", "Column principal", "Sütun temel"),
                ], "SYMMETRICAL"),
            ]),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("table", "Correspondence table", "Uyum tablosu", true),
                new Check("rpoints", "Overview of row points", "Satır noktalarına genel bakış", true),
                new Check("cpoints", "Overview of column points", "Sütun noktalarına genel bakış", true),
                new Check("rprof", "Row profiles", "Satır profilleri"), new Check("cprof", "Column profiles", "Sütun profilleri"),
            ]),
            new Sub("Plots...", "Grafikler...", [new Check("biplot", "Biplot", "İkili grafik", true)]),
        ], v =>
        {
            string R(string lo, string hi) => v.S(lo).Trim() != "" && v.S(hi).Trim() != "" ? $"({Num(v.S(lo), "1")},{Num(v.S(hi), "1")})" : "";
            string print = Words(v, ("table", "TABLE"), ("rpoints", "RPOINTS"), ("cpoints", "CPOINTS"), ("rprof", "RPROF"), ("cprof", "CPROF"));
            return Join($"CORRESPONDENCE TABLE={v.Var("row")}{R("rmin", "rmax")} BY {v.Var("col")}{R("cmin", "cmax")}",
                Sub($"DIMENSIONS={Num(v.S("dims"), "2")}"),
                Sub("MEASURE=CHISQ"),
                Sub($"NORMALIZATION={v.S("norm")}"),
                Sub($"PRINT={(print == "" ? "NONE" : print)}"),
                Sub($"PLOT={(v.B("biplot") ? "BIPLOT" : "NONE")}"));
        })
        {
            Validate = v => v.Var("row") != null && v.Var("row") == v.Var("col")
                ? Loc.T("Choose different row and column variables.", "Farklı satır ve sütun değişkenleri seçin.") : null,
        };

        // ================= Analyze > Reports > OLAP Cubes =================
        yield return new DialogDef(Cmd.AnalyzeOlap, "OLAP Cubes", "OLAP Küpleri",
        [
            new VarBox("vars", "Summary Variable(s)", "Özet Değişken(ler)", NumericOnly: true, Min: 1),
            new VarBox("groups", "Grouping Variable(s)", "Gruplama Değişken(ler)i", Min: 1),
            new Sub("Statistics...", "İstatistikler...",
            [
                new Group("Cell Statistics", "Hücre İstatistikleri",
                [
                    new Check("sum", "Sum", "Toplam", true), new Check("count", "Number of Cases", "Vaka Sayısı", true), new Check("mean", "Mean", "Ortalama", true),
                    new Check("sd", "Standard Deviation", "Standart Sapma", true), new Check("npct", "Percent of Total N", "Toplam N Yüzdesi", true),
                    new Check("spct", "Percent of Total Sum", "Toplam Toplamın Yüzdesi", true), new Check("median", "Median", "Ortanca"),
                    new Check("gmedian", "Grouped Median", "Gruplanmış Ortanca"), new Check("min", "Minimum", "En Küçük"), new Check("max", "Maximum", "En Büyük"),
                    new Check("var", "Variance", "Varyans"), new Check("harm", "Harmonic Mean", "Harmonik Ortalama"), new Check("geo", "Geometric Mean", "Geometrik Ortalama"),
                ]),
            ]),
            new Field("title", "Title", "Başlık", "OLAP Cubes", Width: 220),
        ], v =>
        {
            string cells = Words(v, ("sum", "SUM"), ("count", "COUNT"), ("mean", "MEAN"), ("sd", "STDDEV"), ("npct", "NPCT"), ("spct", "SPCT"), ("median", "MEDIAN"),
                ("gmedian", "GMEDIAN"), ("min", "MIN"), ("max", "MAX"), ("var", "VARIANCE"), ("harm", "HARMONIC"), ("geo", "GEOMETRIC"));
            string title = v.S("title").Trim();
            return Join($"OLAP CUBES {v.VarText("vars")} BY {v.VarText("groups")}",
                Sub($"CELLS={(cells == "" ? "NONE" : cells)}"),
                If(title != "", Sub($"TITLE={Quote(title)}")));
        })
        {
            Validate = v => v.Vars("groups").Any(g => v.Vars("vars").Contains(g))
                ? Loc.T("A variable cannot be both a summary and a grouping variable.", "Bir değişken hem özet hem gruplama değişkeni olamaz.") : null,
        };
    }
}

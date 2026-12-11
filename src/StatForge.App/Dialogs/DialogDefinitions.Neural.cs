using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Neural Networks > Multilayer Perceptron and Radial Basis Function.</summary>
    private static IEnumerable<DialogDef> NeuralNetworkDialogs()
    {
        static bool IsInt(string s, int min) => int.TryParse(s.Trim(), out int v) && v >= min;
        static bool IsNum(string s, out double d) => double.TryParse(s.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out d);

        static Ctl[] Common() =>
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            new VarBox("factors", "Factors", "Faktörler"),
            new VarBox("covs", "Covariates", "Ortak Değişkenler", NumericOnly: true),
            new Radio("rescale", "Rescaling of Covariates", "Ortak Değişkenlerin Yeniden Ölçeklenmesi",
                [new("STANDARDIZED", "Standardized", "Standartlaştırılmış"), new("NORMALIZED", "Normalized", "Normalleştirilmiş"),
                 new("ADJNORMALIZED", "Adjusted normalized", "Düzeltilmiş normalleştirilmiş"), new("NONE", "None", "Yok")], "STANDARDIZED"),
            new Group("Partitions (relative number of cases)", "Bölümlendirme (göreli vaka sayısı)",
            [
                new Field("training", "Training", "Eğitim", "7", Width: 40),
                new Field("testing", "Testing", "Sınama", "3", Width: 40),
                new Field("holdout", "Holdout", "Ayrılan", "0", Width: 40),
            ], Horizontal: true),
        ];

        static Ctl[] Output() =>
        [
            new Group("Output", "Çıktı",
            [
                new Check("solution", "Parameter estimates", "Parametre tahminleri"),
                new Check("importance", "Independent variable importance", "Bağımsız değişken önemi"),
            ]),
            new Group("Save", "Kaydet",
            [
                new Check("savepred", "Predicted value or category", "Tahmin edilen değer veya kategori", true),
                new Check("saveprob", "Predicted pseudo-probability (categorical dependent)", "Tahmini sözde olasılık (kategorik bağımlı)"),
            ]),
        ];

        static string Head(Values v, string proc) => proc + " " + string.Join(" ", new[]
        {
            v.VarText("dep"),
            v.Vars("factors").Count > 0 ? "BY " + v.VarText("factors") : "",
            v.Vars("covs").Count > 0 ? "WITH " + v.VarText("covs") : "",
        }.Where(x => x.Length > 0));

        static void Tail(Values v, out string print, out string save)
        {
            print = "PRINT CPS NETWORKINFO SUMMARY CLASSIFICATION" + (v.B("solution") ? " SOLUTION" : "") + (v.B("importance") ? " IMPORTANCE" : "");
            save = string.Join(" ", new[] { v.B("savepred") ? "PREDVAL" : "", v.B("saveprob") ? "PSEUDOPROB" : "" }.Where(x => x.Length > 0));
        }

        static string? CheckCommon(Values v)
        {
            if (v.Vars("factors").Count + v.Vars("covs").Count == 0) return Loc.T("Select at least one factor or covariate.", "En az bir faktör veya ortak değişken seçin.");
            if (!IsNum(v.S("training"), out double tr) || !IsNum(v.S("testing"), out double te) || !IsNum(v.S("holdout"), out double ho) || tr <= 0 || te < 0 || ho < 0)
                return Loc.T("Enter valid relative partition sizes (training > 0).", "Geçerli göreli bölüm büyüklükleri girin (eğitim > 0).");
            return null;
        }

        // ================= Multilayer Perceptron =================
        yield return new DialogDef(Cmd.AnalyzeMlp, "Multilayer Perceptron", "Çok Katmanlı Algılayıcı",
        [
            .. Common(),
            new Radio("arch", "Architecture", "Mimari", [new("AUTO", "Automatic architecture selection", "Otomatik mimari seçimi"), new("CUSTOM", "Custom architecture", "Özel mimari")], "AUTO"),
            new Group("", "",
            [
                new Field("maxunits", "Maximum hidden units (automatic)", "En fazla gizli birim (otomatik)", "12", Width: 40),
                new Field("layers", "Hidden layers", "Gizli katman", "1", Width: 30),
                new Field("units", "Units per layer", "Katman başına birim", "4", Width: 50),
            ], Horizontal: true),
            new Radio("hidden", "Hidden Layer Activation", "Gizli Katman Etkinleştirme", [new("TANH", "Hyperbolic tangent", "Hiperbolik tanjant"), new("SIGMOID", "Sigmoid", "Sigmoid")], "TANH"),
            new Radio("trainmode", "Type of Training", "Eğitim Türü", [new("BATCH", "Batch", "Toplu"), new("ONLINE", "Online", "Çevrimiçi"), new("MINIBATCH", "Mini-batch", "Mini toplu")], "BATCH"),
            new Field("maxepochs", "Maximum training epochs", "En fazla eğitim dönemi", "1000", Width: 60),
            .. Output(),
        ], v =>
        {
            Tail(v, out var print, out var save);
            bool custom = v.S("arch") == "CUSTOM";
            string units = string.Join(" ", v.S("units").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries));
            return Join(Head(v, "MLP"),
                Sub($"RESCALE COVARIATE={v.S("rescale")}"),
                Sub($"PARTITION TRAINING={v.S("training").Trim()} TESTING={v.S("testing").Trim()} HOLDOUT={v.S("holdout").Trim()}"),
                custom ? Sub($"ARCHITECTURE AUTOMATIC=NO HIDDENLAYERS={v.S("layers").Trim()} (NUMUNITS={units}) HIDDENFUNCTION={v.S("hidden")}")
                       : Sub($"ARCHITECTURE AUTOMATIC=YES (MINUNITS=1 MAXUNITS={v.S("maxunits").Trim()})"),
                Sub($"CRITERIA TRAINING={v.S("trainmode")}"),
                Sub($"STOPPINGRULES MAXEPOCHS={v.S("maxepochs").Trim()}"),
                Sub("MISSING USERMISSING=EXCLUDE"),
                Sub(print),
                If(save.Length > 0, Sub("SAVE " + save)));
        })
        {
            Validate = v =>
            {
                if (CheckCommon(v) is { } e) return e;
                if (!IsInt(v.S("maxunits"), 1)) return Loc.T("Enter a valid maximum number of hidden units.", "Geçerli bir en fazla gizli birim sayısı girin.");
                if (v.S("arch") == "CUSTOM")
                {
                    if (!IsInt(v.S("layers"), 1) || int.Parse(v.S("layers").Trim()) > 2) return Loc.T("The number of hidden layers must be 1 or 2.", "Gizli katman sayısı 1 veya 2 olmalıdır.");
                    var u = v.S("units").Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
                    if (u.Length == 0 || u.Any(x => !IsInt(x, 1))) return Loc.T("Enter positive numbers of units.", "Pozitif birim sayıları girin.");
                }
                if (!IsInt(v.S("maxepochs"), 1)) return Loc.T("Enter a valid maximum number of epochs.", "Geçerli bir en fazla dönem sayısı girin.");
                return null;
            },
        };

        // ================= Radial Basis Function =================
        yield return new DialogDef(Cmd.AnalyzeRbf, "Radial Basis Function", "Radyal Tabanlı Fonksiyon",
        [
            .. Common(),
            new Group("Number of Hidden Units", "Gizli Birim Sayısı",
            [
                new Field("minunits", "Minimum", "En az", "2", Width: 40),
                new Field("maxunits", "Maximum", "En fazla", "10", Width: 40),
            ], Horizontal: true),
            new Radio("hidden", "Hidden Layer Activation", "Gizli Katman Etkinleştirme", [new("NRBF", "Normalized radial basis function", "Normalleştirilmiş radyal tabanlı fonksiyon"), new("ORBF", "Ordinary radial basis function", "Sıradan radyal tabanlı fonksiyon")], "NRBF"),
            .. Output(),
        ], v =>
        {
            Tail(v, out var print, out var save);
            return Join(Head(v, "RBF"),
                Sub($"RESCALE COVARIATE={v.S("rescale")}"),
                Sub($"PARTITION TRAINING={v.S("training").Trim()} TESTING={v.S("testing").Trim()} HOLDOUT={v.S("holdout").Trim()}"),
                Sub($"ARCHITECTURE MINUNITS={v.S("minunits").Trim()} MAXUNITS={v.S("maxunits").Trim()} HIDDENFUNCTION={v.S("hidden")}"),
                Sub("MISSING USERMISSING=EXCLUDE"),
                Sub(print),
                If(save.Length > 0, Sub("SAVE " + save)));
        })
        {
            Validate = v =>
            {
                if (CheckCommon(v) is { } e) return e;
                if (!IsInt(v.S("minunits"), 1) || !IsInt(v.S("maxunits"), 1) || int.Parse(v.S("maxunits").Trim()) < int.Parse(v.S("minunits").Trim()))
                    return Loc.T("Enter valid numbers of hidden units (minimum ≤ maximum).", "Geçerli gizli birim sayıları girin (en az ≤ en fazla).");
                return null;
            },
        };
    }
}

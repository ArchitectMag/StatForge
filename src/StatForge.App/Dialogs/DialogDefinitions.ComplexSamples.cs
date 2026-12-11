using System.Globalization;
using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Complex Samples: Select a Sample (CSPLAN SAMPLE + CSSELECT), Prepare for Analysis (CSPLAN ANALYSIS),
    /// Frequencies and Crosstabs (CSTABULATE), Descriptives and Ratios (CSDESCRIPTIVES).</summary>
    private static IEnumerable<DialogDef> ComplexSamplesDialogs()
    {
        static string Q(string path) => "'" + path.Trim().Trim('\'', '"').Replace("'", "''") + "'";
        static bool Num(string s, out double d) => double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        Field PlanField(bool sample) => new("plan", sample ? "Plan file to create (.csplan)" : "Analysis plan file (.csplan / .csaplan)",
            sample ? "Oluşturulacak plan dosyası (.csplan)" : "Analiz plan dosyası (.csplan / .csaplan)",
            System.IO.Path.Combine(docs, sample ? "sample.csplan" : "analysis.csaplan"), Required: true, Width: 420);
        string? PlanError(Values v) => v.S("plan").Trim().Length == 0 ? Loc.T("Enter the plan file.", "Plan dosyasını girin.") : null;

        Ctl[] StatisticsSub(bool table) =>
        [
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("se", "Standard error", "Standart hata", true),
                new Check("ci", "Confidence interval", "Güven aralığı"),
                new Field("level", "Level (%)", "Düzey (%)", "95", Width: 60),
                new Check("cv", "Coefficient of variation", "Değişim katsayısı"),
                new Check("deff", "Design effect", "Tasarım etkisi"),
                new Check("deffsqrt", "Square root of design effect", "Tasarım etkisinin karekökü"),
                new Check("count", "Unweighted count", "Ağırlıksız sayı"),
                .. (Ctl[])(table ? [] : [new Check("popsize", "Population size", "Kitle büyüklüğü")]),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Radio("scope", "Missing values in analysis variables", "Analiz değişkenlerindeki eksik değerler",
                [new(table ? "TABLE" : "ANALYSIS", "Use all available data", "Mevcut tüm verileri kullan"), new("LISTWISE", "Use the same cases for all", "Hepsi için aynı vakaları kullan")], table ? "TABLE" : "ANALYSIS"),
                new Check("include", "Treat user-missing values of categorical variables as valid", "Kategorik değişkenlerin kullanıcı eksik değerlerini geçerli say"),
                new Check("separate", "Display subpopulations in separate tables", "Alt kitleleri ayrı tablolarda göster"),
            ]),
        ];
        string StatsLine(Values v, bool table, string extra = "")
        {
            var w = new List<string>();
            if (v.B("se")) w.Add("SE");
            if (v.B("ci")) w.Add($"CIN({v.S("level").Trim()})");
            if (v.B("cv")) w.Add("CV");
            if (v.B("deff")) w.Add("DEFF");
            if (v.B("deffsqrt")) w.Add("DEFFSQRT");
            if (v.B("count")) w.Add("COUNT");
            if (!table && v.B("popsize")) w.Add("POPSIZE");
            if (extra.Length > 0) w.Add(extra);
            return w.Count == 0 ? "STATISTICS SE" : "STATISTICS " + string.Join(" ", w);
        }
        string? Subpop(Values v) => v.Vars("subpop").Count == 0 ? null
            : Sub($"SUBPOP TABLE={string.Join(" BY ", v.Vars("subpop"))}{(v.B("separate") ? " DISPLAY=SEPARATE" : "")}");
        string Missing(Values v) => Sub($"MISSING SCOPE={v.S("scope")} CLASSMISSING={(v.B("include") ? "INCLUDE" : "EXCLUDE")}");
        string? CommonError(Values v)
        {
            if (PlanError(v) is { } e) return e;
            if (!System.IO.File.Exists(v.S("plan").Trim().Trim('\'', '"'))) return Loc.T("The plan file does not exist. Create it with Prepare for Analysis or Select a Sample.", "Plan dosyası yok. Analize Hazırla veya Örneklem Seç ile oluşturun.");
            if (v.B("ci") && (!Num(v.S("level"), out double l) || l < 0 || l >= 100)) return Loc.T("The confidence level must be at least 0 and less than 100.", "Güven düzeyi 0 ile 100 arasında olmalıdır.");
            return null;
        }

        // ================= Select a Sample =================
        yield return new DialogDef(Cmd.AnalyzeCsSelect, "Complex Samples: Select a Sample", "Karmaşık Örneklemler: Örneklem Seç",
        [
            new VarBox("strata", "Stratify By", "Tabakalandır"),
            new VarBox("cluster", "Clusters", "Kümeler"),
            new VarBox("mos", "Measure of Size (PPS; none: number of cases in each cluster)", "Büyüklük Ölçüsü (PPS; boş: kümedeki vaka sayısı)", Multi: false, NumericOnly: true),
            PlanField(true),
            new Radio("method", "Selection Method", "Seçim Yöntemi",
            [
                new("SIMPLE_WOR", "Simple random sampling without replacement", "Yerine koymadan basit rastgele"),
                new("SIMPLE_WR", "Simple random sampling with replacement", "Yerine koyarak basit rastgele"),
                new("SIMPLE_SYSTEMATIC", "Simple systematic", "Basit sistematik"),
                new("PPS_WOR", "PPS without replacement", "Yerine koymadan PPS"),
                new("PPS_WR", "PPS with replacement", "Yerine koyarak PPS"),
                new("PPS_SYSTEMATIC", "PPS systematic", "PPS sistematik"),
                new("PPS_SAMPFORD", "PPS Sampford", "PPS Sampford"),
                new("PPS_BREWER", "PPS Brewer (two units per stratum)", "PPS Brewer (tabaka başına iki birim)"),
                new("PPS_MURTHY", "PPS Murthy (two units per stratum)", "PPS Murthy (tabaka başına iki birim)"),
            ], "SIMPLE_WOR"),
            new Radio("units", "Sample Size", "Örneklem Büyüklüğü", [new("COUNT", "Number of units", "Birim sayısı"), new("RATE", "Proportion of units", "Birim oranı")], "COUNT"),
            new Field("size", "Value (applied to every stratum)", "Değer (her tabakaya uygulanır)", "10", Width: 80),
            new Sub("Options...", "Seçenekler...",
            [
                new Field("seed", "Random number seed (blank: random)", "Rastgele sayı tohumu (boş: rastgele)", "", Width: 100),
                new Check("estwr", "Analyze with the with-replacement estimator", "Yerine koyarak tahminci ile analiz et"),
                new Field("outds", "Write the sample to a new dataset (name; required for with-replacement methods)", "Örneklemi yeni veri kümesine yaz (ad; yerine koyarak yöntemlerde gerekli)", "", Width: 160),
                new Check("cps", "Display case processing summary", "Vaka işleme özetini göster", true),
            ]),
        ], v =>
        {
            string m = v.S("method");
            bool pps = m.StartsWith("PPS_", StringComparison.Ordinal);
            bool two = m is "PPS_BREWER" or "PPS_MURTHY";
            string design = "DESIGN" + (v.Vars("strata").Count > 0 ? " STRATA=" + v.VarText("strata") : "") + (v.Vars("cluster").Count > 0 ? " CLUSTER=" + v.VarText("cluster") : "");
            string plan = Join("CSPLAN SAMPLE", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub(design),
                Sub($"METHOD TYPE={m}{(v.B("estwr") ? " ESTIMATION=WR" : "")}"),
                If(pps, Sub(v.Vars("mos").Count > 0 ? $"MOS VARIABLE={v.VarText("mos")}" : "MOS SOURCE=FROMDATA")),
                If(!two, Sub(v.S("units") == "RATE" ? $"RATE VALUE={v.S("size").Trim()}" : $"SIZE VALUE={v.S("size").Trim()}")));
            string select = Join("CSSELECT", Sub($"PLAN FILE={Q(v.S("plan"))}"),
                If(v.S("seed").Trim().Length > 0, Sub($"CRITERIA SEED={v.S("seed").Trim()}")),
                If(v.S("outds").Trim().Length > 0, Sub($"SAMPLEFILE OUTFILE={v.S("outds").Trim()}")),
                Sub("PRINT SELECTION" + (v.B("cps") ? " CPS" : "")));
            return plan + "\n" + select;
        })
        {
            Validate = v =>
            {
                if (PlanError(v) is { } e) return e;
                string m = v.S("method");
                bool pps = m.StartsWith("PPS_", StringComparison.Ordinal);
                if (m is not ("PPS_BREWER" or "PPS_MURTHY"))
                {
                    if (!Num(v.S("size"), out double sz) || sz <= 0) return Loc.T("Enter a positive sample size or proportion.", "Pozitif bir örneklem büyüklüğü veya oranı girin.");
                    if (v.S("units") == "RATE" && sz > 1) return Loc.T("A proportion cannot exceed 1.", "Oran 1'i geçemez.");
                    if (v.S("units") == "COUNT" && sz != Math.Floor(sz)) return Loc.T("The number of units must be an integer.", "Birim sayısı tam sayı olmalıdır.");
                }
                if (pps && v.Vars("cluster").Count == 0) return Loc.T("PPS methods need a cluster variable.", "PPS yöntemleri bir küme değişkeni gerektirir.");
                if (m is "SIMPLE_WR" or "PPS_WR" && v.S("outds").Trim().Length == 0)
                    return Loc.T("With-replacement samples must be written to a new dataset (Options).", "Yerine koyarak örneklemler yeni bir veri kümesine yazılmalıdır (Seçenekler).");
                string sd = v.S("seed").Trim();
                if (sd.Length > 0 && (!long.TryParse(sd, out long s) || s < 1)) return Loc.T("The seed must be a positive integer.", "Tohum pozitif bir tam sayı olmalıdır.");
                string ds = v.S("outds").Trim();
                if (ds.Length > 0 && !StatForge.Core.Data.Variable.IsValidName(ds, out _)) return Loc.T("Enter a valid dataset name.", "Geçerli bir veri kümesi adı girin.");
                return null;
            },
        };

        // ================= Prepare for Analysis =================
        yield return new DialogDef(Cmd.AnalyzeCsPrepare, "Complex Samples: Prepare for Analysis", "Karmaşık Örneklemler: Analize Hazırla",
        [
            new VarBox("weight", "Sample Weight", "Örneklem Ağırlığı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("strata", "Strata", "Tabakalar"),
            new VarBox("cluster", "Clusters (primary sampling units)", "Kümeler (birincil örnekleme birimleri)"),
            new VarBox("inclprob", "Inclusion Probabilities (equal probability WOR)", "İçerme Olasılıkları (eşit olasılıklı yerine koymadan)", Multi: false, NumericOnly: true),
            PlanField(false),
            new Radio("est", "Estimator", "Tahminci", [new("WR", "With replacement", "Yerine koyarak"), new("EQUAL_WOR", "Equal probability without replacement", "Eşit olasılıklı, yerine koymadan")], "WR"),
            new Radio("srs", "Design effects compare with simple random sampling", "Tasarım etkileri şununla karşılaştırılır: basit rastgele örnekleme",
                [new("WOR", "Without replacement", "Yerine koymadan"), new("WR", "With replacement", "Yerine koyarak")], "WOR"),
        ], v => Join("CSPLAN ANALYSIS", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub($"PLANVARS ANALYSISWEIGHT={v.VarText("weight")}"), Sub($"SRSESTIMATOR TYPE={v.S("srs")}"),
            Sub("DESIGN" + (v.Vars("strata").Count > 0 ? " STRATA=" + v.VarText("strata") : "") + (v.Vars("cluster").Count > 0 ? " CLUSTER=" + v.VarText("cluster") : "")),
            Sub($"ESTIMATOR TYPE={v.S("est")}"),
            If(v.S("est") == "EQUAL_WOR", Sub($"INCLPROB VARIABLE={v.VarText("inclprob")}"))))
        {
            Validate = v =>
            {
                if (PlanError(v) is { } e) return e;
                if (v.S("est") == "EQUAL_WOR" && v.Vars("inclprob").Count == 0)
                    return Loc.T("Equal probability without-replacement estimation needs the inclusion probabilities.", "Eşit olasılıklı yerine koymadan tahmin, içerme olasılıklarını gerektirir.");
                return null;
            },
        };

        // ================= Frequencies =================
        yield return new DialogDef(Cmd.AnalyzeCsFrequencies, "Complex Samples Frequencies", "Karmaşık Örneklem Frekansları",
        [
            new VarBox("vars", "Frequency Tables", "Frekans Tabloları", Min: 1),
            new VarBox("subpop", "Subpopulations", "Alt Kitleler"),
            PlanField(false),
            new Check("popsize", "Population size", "Kitle büyüklüğü", true),
            new Check("tablepct", "Table percent", "Tablo yüzdesi", true),
            new Check("cum", "Cumulative values", "Birikimli değerler"),
            new Check("homog", "Test of homogeneous proportions", "Eşit oranlar testi"),
            .. StatisticsSub(true),
        ], v => Join("CSTABULATE", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub($"TABLES VARIABLES={v.VarText("vars")}"),
            Sub("CELLS" + (v.B("popsize") || !v.B("tablepct") ? " POPSIZE" : "") + (v.B("tablepct") ? " TABLEPCT" : "")),
            Sub(StatsLine(v, true, v.B("cum") ? "CUMULATIVE" : "")), If(v.B("homog"), Sub("TEST HOMOGENEITY")), Subpop(v), Missing(v)))
        { Validate = CommonError };

        // ================= Descriptives =================
        yield return new DialogDef(Cmd.AnalyzeCsDescriptives, "Complex Samples Descriptives", "Karmaşık Örneklem Betimleyicileri",
        [
            new VarBox("vars", "Measures", "Ölçümler", NumericOnly: true, Min: 1),
            new VarBox("subpop", "Subpopulations", "Alt Kitleler"),
            PlanField(false),
            new Check("mean", "Mean", "Ortalama", true),
            new Check("sum", "Sum", "Toplam"),
            new Field("ttest", "t test value (blank: none)", "t testi değeri (boş: yok)", "", Width: 80),
            .. StatisticsSub(false),
        ], v =>
        {
            string tt = v.S("ttest").Trim().Length > 0 ? $" TTEST={v.S("ttest").Trim()}" : "";
            return Join("CSDESCRIPTIVES", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub($"SUMMARY VARIABLES={v.VarText("vars")}"),
                If(v.B("mean") || !v.B("sum"), Sub("MEAN" + tt)), If(v.B("sum"), Sub("SUM" + tt)), Sub(StatsLine(v, false)), Subpop(v), Missing(v));
        })
        {
            Validate = v => CommonError(v) ?? (v.S("ttest").Trim().Length > 0 && !Num(v.S("ttest"), out _) ? Loc.T("The t test value must be a number.", "t testi değeri bir sayı olmalıdır.") : null),
        };

        // ================= Crosstabs =================
        yield return new DialogDef(Cmd.AnalyzeCsCrosstabs, "Complex Samples Crosstabs", "Karmaşık Örneklem Çapraz Tabloları",
        [
            new VarBox("rows", "Rows", "Satırlar", Min: 1),
            new VarBox("col", "Columns", "Sütunlar", Multi: false, Min: 1),
            new VarBox("subpop", "Subpopulations", "Alt Kitleler"),
            PlanField(false),
            new Sub("Cells...", "Hücreler...",
            [
                new Check("popsize", "Population size", "Kitle büyüklüğü", true),
                new Check("rowpct", "Row percent", "Satır yüzdesi"),
                new Check("colpct", "Column percent", "Sütun yüzdesi"),
                new Check("tablepct", "Table percent", "Tablo yüzdesi"),
                new Check("expected", "Expected values (table percent)", "Beklenen değerler (tablo yüzdesi)"),
                new Check("resid", "Residuals (table percent)", "Artıklar (tablo yüzdesi)"),
                new Check("asresid", "Adjusted residuals (table percent)", "Düzeltilmiş artıklar (tablo yüzdesi)"),
            ]),
            new Sub("Tests...", "Testler...",
            [
                new Check("indep", "Test of independence", "Bağımsızlık testi", true),
                new Check("or", "Odds ratio (2×2 tables)", "Olasılık oranı (2×2 tablolar)"),
                new Check("rr", "Relative risk (2×2 tables)", "Göreli risk (2×2 tablolar)"),
                new Check("rd", "Risk difference (2×2 tables)", "Risk farkı (2×2 tablolar)"),
            ]),
            .. StatisticsSub(true),
        ], v =>
        {
            var cells = new[] { ("popsize", "POPSIZE"), ("rowpct", "ROWPCT"), ("colpct", "COLPCT"), ("tablepct", "TABLEPCT") }.Where(c => v.B(c.Item1)).Select(c => c.Item2).ToList();
            if (cells.Count == 0) cells.Add("POPSIZE");
            string extra = string.Join(" ", new[] { ("expected", "EXPECTED"), ("resid", "RESID"), ("asresid", "ASRESID") }.Where(c => v.B(c.Item1)).Select(c => c.Item2));
            var tests = new[] { ("indep", "INDEPENDENCE"), ("or", "ODDSRATIO"), ("rr", "RELRISK"), ("rd", "RISKDIFF") }.Where(c => v.B(c.Item1)).Select(c => c.Item2).ToList();
            return Join("CSTABULATE", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub($"TABLES VARIABLES={v.VarText("rows")} BY {v.VarText("col")}"),
                Sub("CELLS " + string.Join(" ", cells)), Sub(StatsLine(v, true, extra)), If(tests.Count > 0, Sub("TEST " + string.Join(" ", tests))), Subpop(v), Missing(v));
        })
        {
            Validate = v => CommonError(v) ?? (v.Vars("rows").Contains(v.Vars("col").FirstOrDefault() ?? "") ? Loc.T("The column variable cannot also be a row variable.", "Sütun değişkeni aynı zamanda satır değişkeni olamaz.") : null),
        };

        // ================= Ratios =================
        yield return new DialogDef(Cmd.AnalyzeCsRatios, "Complex Samples Ratios", "Karmaşık Örneklem Oranları",
        [
            new VarBox("num", "Numerators", "Paylar", NumericOnly: true, Min: 1),
            new VarBox("den", "Denominators", "Paydalar", NumericOnly: true, Min: 1),
            new VarBox("subpop", "Subpopulations", "Alt Kitleler"),
            PlanField(false),
            new Field("ttest", "t test value (blank: none)", "t testi değeri (boş: yok)", "", Width: 80),
            .. StatisticsSub(false),
        ], v =>
        {
            string tt = v.S("ttest").Trim().Length > 0 ? $" TTEST={v.S("ttest").Trim()}" : "";
            return Join("CSDESCRIPTIVES", Sub($"PLAN FILE={Q(v.S("plan"))}"), Sub($"RATIO NUMERATOR={v.VarText("num")} DENOMINATOR={v.VarText("den")}{tt}"),
                Sub(StatsLine(v, false)), Subpop(v), Missing(v));
        })
        {
            Validate = v => CommonError(v) ?? (v.S("ttest").Trim().Length > 0 && !Num(v.S("ttest"), out _) ? Loc.T("The t test value must be a number.", "t testi değeri bir sayı olmalıdır.") : null),
        };
    }
}

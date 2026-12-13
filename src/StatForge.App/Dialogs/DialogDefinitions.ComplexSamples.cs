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

        // ================= Regression models (CSGLM, CSLOGISTIC, CSORDINAL, CSCOXREG) =================
        Ctl[] ModelSubs(bool exp, bool iterative, Ctl[] extraPrint) =>
        [
            new Sub("Statistics...", "İstatistikler...",
            [
                new Check("par", "Estimate", "Kestirim", true),
                new Check("se", "Standard error", "Standart hata", true),
                new Check("ci", "Confidence interval", "Güven aralığı", true),
                new Check("ttest", "t test", "t testi", true),
                .. (Ctl[])(exp ? [new Check("exp", "Exponentiated estimate", "Üstel kestirim", true)] : []),
                new Check("deff", "Design effect", "Tasarım etkisi"),
                new Check("deffsqrt", "Square root of design effect", "Tasarım etkisinin karekökü"),
                new Field("level", "Confidence level (%)", "Güven düzeyi (%)", "95", Width: 60),
                .. extraPrint,
                new Check("covb", "Covariances of parameter estimates", "Parametre kestirimlerinin kovaryansları"),
                new Check("corb", "Correlations of parameter estimates", "Parametre kestirimlerinin korelasyonları"),
            ]),
            new Sub("Hypothesis Tests...", "Hipotez Testleri...",
            [
                new Radio("testtype", "Test statistic", "Test istatistiği",
                [
                    new("F", "Wald F", "Wald F"), new("ADJF", "Adjusted Wald F", "Düzeltilmiş Wald F"),
                    new("CHISQUARE", "Wald chi-square", "Wald ki-kare"), new("ADJCHISQUARE", "Adjusted Wald chi-square", "Düzeltilmiş Wald ki-kare"),
                ], "F"),
                new Radio("padjust", "Multiple comparisons", "Çoklu karşılaştırmalar",
                [
                    new("LSD", "Least significant difference", "En küçük anlamlı fark"), new("BONFERRONI", "Bonferroni", "Bonferroni"),
                    new("SEQBONFERRONI", "Sequential Bonferroni", "Ardışık Bonferroni"), new("SIDAK", "Sidak", "Sidak"), new("SEQSIDAK", "Sequential Sidak", "Ardışık Sidak"),
                ], "LSD"),
            ]),
            new Sub("Options...", "Seçenekler...",
            [
                new Field("domval", "Subpopulation value (for the subpopulation variable)", "Alt kitle değeri (alt kitle değişkeni için)", "", Width: 100),
                new Check("include", "Treat user-missing values of categorical variables as valid", "Kategorik değişkenlerin kullanıcı eksik değerlerini geçerli say"),
                .. (Ctl[])(iterative ? [new Field("maxiter", "Maximum iterations", "En fazla yineleme", "100", Width: 60), new Check("history", "Iteration history", "Yineleme geçmişi")] : []),
            ]),
        ];
        string Quote(string val) => Num(val, out _) ? val.Trim() : "'" + val.Trim().Trim('\'', '"').Replace("'", "''") + "'";
        string ModelVars(Values v, string lead) =>
            lead + (v.Vars("factors").Count > 0 ? " BY " + v.VarText("factors") : "") + (v.Vars("covs").Count > 0 ? " WITH " + v.VarText("covs") : "");
        string?[] ModelLines(Values v, bool exp, bool iterative, IEnumerable<string> printExtra, string critExtra = "")
        {
            var st = new[] { ("par", "PARAMETER"), ("se", "SE"), ("ci", "CINTERVAL"), ("ttest", "TTEST"), ("exp", "EXP"), ("deff", "DEFF"), ("deffsqrt", "DEFFSQRT") }
                .Where(x => (x.Item1 != "exp" || exp) && v.B(x.Item1)).Select(x => x.Item2).ToList();
            var print = new List<string> { "SAMPLEINFO" };
            print.AddRange(printExtra);
            if (v.B("covb")) print.Add("COVB");
            if (v.B("corb")) print.Add("CORB");
            if (iterative && v.B("history")) print.Add("HISTORY");
            string crit = $"CRITERIA CILEVEL={v.S("level").Trim()}" + (iterative && v.S("maxiter").Trim().Length > 0 ? $" MXITER={v.S("maxiter").Trim()}" : "") + critExtra;
            return
            [
                Sub($"PLAN FILE={Q(v.S("plan"))}"),
                If(st.Count > 0, Sub("STATISTICS " + string.Join(" ", st))),
                Sub($"TEST TYPE={v.S("testtype")} PADJUST={v.S("padjust")}"),
                Sub(crit),
                If(v.Vars("subpop").Count > 0, Sub($"DOMAIN VARIABLE={v.VarText("subpop")}({Quote(v.S("domval"))})")),
                Sub($"MISSING CLASSMISSING={(v.B("include") ? "INCLUDE" : "EXCLUDE")}"),
                Sub("PRINT " + string.Join(" ", print)),
            ];
        }
        string? ModelError(Values v, bool iterative)
        {
            if (PlanError(v) is { } e) return e;
            if (!System.IO.File.Exists(v.S("plan").Trim().Trim('\'', '"'))) return Loc.T("The plan file does not exist. Create it with Prepare for Analysis or Select a Sample.", "Plan dosyası yok. Analize Hazırla veya Örneklem Seç ile oluşturun.");
            if (!Num(v.S("level"), out double l) || l < 0 || l >= 100) return Loc.T("The confidence level must be at least 0 and less than 100.", "Güven düzeyi 0 ile 100 arasında olmalıdır.");
            if (v.Vars("subpop").Count > 0 && v.S("domval").Trim().Length == 0) return Loc.T("Enter the subpopulation value (Options).", "Alt kitle değerini girin (Seçenekler).");
            if (iterative && (!int.TryParse(v.S("maxiter").Trim(), out int mi) || mi < 1)) return Loc.T("The maximum number of iterations must be a positive integer.", "En fazla yineleme sayısı pozitif bir tam sayı olmalıdır.");
            var used = v.Vars("factors").Concat(v.Vars("covs")).ToList();
            if (used.Distinct().Count() != used.Count) return Loc.T("A variable can be used only once.", "Bir değişken yalnızca bir kez kullanılabilir.");
            if (v.Vars("subpop").Any(used.Contains)) return Loc.T("The subpopulation variable cannot be a predictor.", "Alt kitle değişkeni bir yordayıcı olamaz.");
            return null;
        }
        VarBox Subpopulation() => new("subpop", "Subpopulation (domain; value in Options)", "Alt Kitle (alan; değeri Seçenekler'de)", Multi: false);
        VarBox Factors() => new("factors", "Factors", "Faktörler");
        VarBox Covariates() => new("covs", "Covariates", "Ortak Değişkenler", NumericOnly: true);

        // ---- General Linear Model
        yield return new DialogDef(Cmd.AnalyzeCsGlm, "Complex Samples General Linear Model", "Karmaşık Örneklem Genel Doğrusal Model",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, NumericOnly: true, Min: 1),
            Factors(), Covariates(),
            new VarBox("emm", "Estimated Marginal Means for (factors)", "Tahmini Marjinal Ortalamalar (faktörler)"),
            Subpopulation(),
            PlanField(false),
            new Check("summary", "Model summary (R square)", "Model özeti (R kare)", true),
            .. ModelSubs(false, false, []),
            new Sub("Save...", "Kaydet...",
            [
                new Check("pred", "Predicted values", "Tahmin edilen değerler"),
                new Check("resid", "Residuals", "Artıklar"),
            ]),
        ], v => Join([$"CSGLM {ModelVars(v, v.VarText("dep"))}", .. ModelLines(v, false, false, v.B("summary") ? ["VARIABLEINFO", "SUMMARY"] : ["VARIABLEINFO"]),
            .. v.Vars("emm").Select(f => Sub($"EMMEANS TABLES={f} COMPARE={f} CONTRAST=SIMPLE")),
            If(v.B("pred") || v.B("resid"), Sub("SAVE" + (v.B("pred") ? " PRED" : "") + (v.B("resid") ? " RESID" : "")))]))
        {
            Validate = v => ModelError(v, false) ?? (v.Vars("dep").Any(d => v.Vars("factors").Contains(d) || v.Vars("covs").Contains(d)) ? Loc.T("The dependent variable cannot be a predictor.", "Bağımlı değişken bir yordayıcı olamaz.")
                : v.Vars("emm").Any(f => !v.Vars("factors").Contains(f)) ? Loc.T("Estimated marginal means need variables from the factor list.", "Tahmini marjinal ortalamalar faktör listesindeki değişkenleri gerektirir.") : null),
        };

        // ---- Logistic Regression
        yield return new DialogDef(Cmd.AnalyzeCsLogistic, "Complex Samples Logistic Regression", "Karmaşık Örneklem Lojistik Regresyon",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            Factors(), Covariates(), Subpopulation(),
            PlanField(false),
            new Radio("ref", "Reference category of the dependent variable", "Bağımlı değişkenin referans kategorisi",
                [new("HIGH", "Highest value", "En yüksek değer"), new("LOW", "Lowest value", "En düşük değer")], "HIGH"),
            new Check("or", "Odds ratios", "Olasılık oranları"),
            .. ModelSubs(true, true, [new Check("classtable", "Classification table", "Sınıflandırma tablosu"), new Check("summary", "Pseudo R-square", "Sözde R kare", true)]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("predval", "Predicted category", "Tahmin edilen kategori"),
                new Check("predprob", "Predicted probabilities", "Tahmin edilen olasılıklar"),
            ]),
        ], v =>
        {
            var print = new List<string> { "VARIABLEINFO" };
            if (v.B("summary")) print.Add("SUMMARY");
            if (v.B("classtable")) print.Add("CLASSTABLE");
            return Join([$"CSLOGISTIC {ModelVars(v, $"{v.VarText("dep")}({v.S("ref")})")}", .. ModelLines(v, true, true, print),
                If(v.B("or") && v.Vars("factors").Count > 0, Sub($"ODDSRATIOS FACTOR=[{v.VarText("factors")}]")),
                If(v.B("or") && v.Vars("covs").Count > 0, Sub($"ODDSRATIOS COVARIATE=[{v.VarText("covs")}]")),
                If(v.B("predval") || v.B("predprob"), Sub("SAVE" + (v.B("predval") ? " PREDVAL" : "") + (v.B("predprob") ? " PREDPROB" : "")))]);
        })
        {
            Validate = v => ModelError(v, true) ?? (v.Vars("dep").Any(d => v.Vars("factors").Contains(d) || v.Vars("covs").Contains(d)) ? Loc.T("The dependent variable cannot be a predictor.", "Bağımlı değişken bir yordayıcı olamaz.") : null),
        };

        // ---- Ordinal Regression
        yield return new DialogDef(Cmd.AnalyzeCsOrdinal, "Complex Samples Ordinal Regression", "Karmaşık Örneklem Sıralı Regresyon",
        [
            new VarBox("dep", "Dependent Variable", "Bağımlı Değişken", Multi: false, Min: 1),
            Factors(), Covariates(), Subpopulation(),
            PlanField(false),
            new Radio("order", "Response categories", "Yanıt kategorileri", [new("ASCENDING", "Ascending", "Artan"), new("DESCENDING", "Descending", "Azalan")], "ASCENDING"),
            new Radio("link", "Link function", "Bağlantı işlevi",
            [
                new("LOGIT", "Logit", "Logit"), new("PROBIT", "Probit", "Probit"), new("CLOGLOG", "Complementary log-log", "Tümleyen log-log"),
                new("NLOGLOG", "Negative log-log", "Negatif log-log"), new("CAUCHIT", "Cauchit", "Cauchit"),
            ], "LOGIT"),
            new Check("or", "Odds ratios", "Olasılık oranları"),
            .. ModelSubs(true, true, [new Check("classtable", "Classification table", "Sınıflandırma tablosu"), new Check("summary", "Pseudo R-square", "Sözde R kare", true)]),
            new Sub("Save...", "Kaydet...",
            [
                new Check("predval", "Predicted category", "Tahmin edilen kategori"),
                new Check("predprob", "Predicted probabilities", "Tahmin edilen olasılıklar"),
                new Check("cumprob", "Cumulative probabilities", "Birikimli olasılıklar"),
            ]),
        ], v =>
        {
            var print = new List<string> { "VARIABLEINFO" };
            if (v.B("summary")) print.Add("SUMMARY");
            if (v.B("classtable")) print.Add("CLASSTABLE");
            return Join([$"CSORDINAL {ModelVars(v, $"{v.VarText("dep")}({v.S("order")})")}", .. ModelLines(v, true, true, print),
                Sub($"LINK FUNCTION={v.S("link")}"),
                If(v.B("or") && v.Vars("factors").Count > 0, Sub($"ODDSRATIOS FACTOR=[{v.VarText("factors")}]")),
                If(v.B("or") && v.Vars("covs").Count > 0, Sub($"ODDSRATIOS COVARIATE=[{v.VarText("covs")}]")),
                If(v.B("predval") || v.B("predprob") || v.B("cumprob"),
                    Sub("SAVE" + (v.B("predval") ? " PREDVAL" : "") + (v.B("predprob") ? " PREDPROB" : "") + (v.B("cumprob") ? " CUMPROB" : "")))]);
        })
        {
            Validate = v => ModelError(v, true) ?? (v.Vars("dep").Any(d => v.Vars("factors").Contains(d) || v.Vars("covs").Contains(d)) ? Loc.T("The dependent variable cannot be a predictor.", "Bağımlı değişken bir yordayıcı olamaz.") : null),
        };

        // ---- Cox Regression
        yield return new DialogDef(Cmd.AnalyzeCsCox, "Complex Samples Cox Regression", "Karmaşık Örneklem Cox Regresyonu",
        [
            new VarBox("time", "Time (end of the interval)", "Zaman (aralık sonu)", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("start", "Start time (optional)", "Başlangıç zamanı (isteğe bağlı)", Multi: false, NumericOnly: true),
            new VarBox("status", "Status", "Durum", Multi: false, Min: 1),
            Factors(), Covariates(), Subpopulation(),
            PlanField(false),
            new Field("event", "Values indicating the event (e.g. 1 or 1 THRU 3)", "Olayı gösteren değerler (ör. 1 veya 1 THRU 3)", "1", Width: 140),
            new Radio("ties", "Ties", "Eşitlikler", [new("EFRON", "Efron", "Efron"), new("BRESLOW", "Breslow", "Breslow")], "EFRON"),
            .. ModelSubs(true, true, []),
            new Sub("Save...", "Kaydet...",
            [
                new Check("xbeta", "Linear predictor", "Doğrusal yordayıcı"),
                new Check("martingale", "Martingale residuals", "Martingale artıkları"),
                new Check("coxsnell", "Cox-Snell residuals", "Cox-Snell artıkları"),
                new Check("score", "Score residuals", "Skor artıkları"),
                new Check("dfbeta", "DFBETA", "DFBETA"),
            ]),
        ], v =>
        {
            var save = new[] { ("xbeta", "XBETA"), ("martingale", "MARTINGALE"), ("coxsnell", "COXSNELL"), ("score", "SCORE"), ("dfbeta", "DFBETA") }
                .Where(x => v.B(x.Item1)).Select(x => x.Item2).ToList();
            string times = (v.Vars("start").Count > 0 ? v.VarText("start") + " " : "") + v.VarText("time");
            string ev = v.S("event").Trim();
            return Join([$"CSCOXREG {ModelVars(v, times)}", Sub($"VARIABLES STATUS={v.VarText("status")}({ev})"), .. ModelLines(v, true, true, ["EVENTINFO"], $" TIES={v.S("ties")}"),
                If(save.Count > 0, Sub("SAVE " + string.Join(" ", save)))]);
        })
        {
            Validate = v =>
            {
                if (ModelError(v, true) is { } e) return e;
                if (v.S("event").Trim().Length == 0) return Loc.T("Enter the values that indicate the event.", "Olayı gösteren değerleri girin.");
                var lead = v.Vars("time").Concat(v.Vars("start")).Concat(v.Vars("status")).ToList();
                if (lead.Distinct().Count() != lead.Count || lead.Any(x => v.Vars("factors").Contains(x) || v.Vars("covs").Contains(x)))
                    return Loc.T("Time, start time, status and predictors must be different variables.", "Zaman, başlangıç zamanı, durum ve yordayıcılar farklı değişkenler olmalıdır.");
                return null;
            },
        };
    }
}

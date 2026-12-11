using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;
using StatForge.Stats.Commands.ComplexSamples;
using Xunit.Abstractions;

namespace StatForge.Tests.Stats;

/// <summary>
/// Complex samples procedures. Reference values come from the R survey package (4.5; svydesign / svymean / svytotal / svyratio /
/// svychisq(statistic="F") / svycontrast) on TestData/cs.csv: 3 strata, 15 clusters, 93 cases, analyzed as a one-stage
/// with-replacement design and as a two-stage equal-probability without-replacement design (inclusion probabilities fpc1, fpc2).
/// </summary>
public class ComplexSamplesTests(ITestOutputHelper log) : StatsTestBase, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sfcs").FullName.Replace('\\', '/');

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static Dataset Data() => CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "cs.csv"));

    private (Session S, OutputDocument Doc) Go(Dataset ds, string syntax, bool allowWarnings = false)
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds), doc);
        s.Run(syntax);
        foreach (var t in doc.Procedures.SelectMany(p => p.Items))
            log.WriteLine(t is PivotTable pt ? pt.ToText() : t is OutputText ot ? $"[{ot.Kind}] {ot.Text}" : t.Title);
        var bad = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error || (!allowWarnings && t.Kind == OutputTextKind.Warning));
        Assert.Empty(bad);
        return (s, doc);
    }

    /// <summary>R printed 10 significant digits.</summary>
    private static void Rel(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= 1e-8 * Math.Max(1, Math.Abs(expected)), $"Expected {expected:R}, actual {actual:R}");

    private string Plans() => $"""
        CSPLAN ANALYSIS /PLAN FILE='{_dir}/wr.csaplan' /PLANVARS ANALYSISWEIGHT=w /PRINT
          /DESIGN STRATA=stratum CLUSTER=psu /ESTIMATOR TYPE=WR.
        CSPLAN ANALYSIS /PLAN FILE='{_dir}/wor.csaplan' /PLANVARS ANALYSISWEIGHT=w
          /DESIGN STRATA=stratum CLUSTER=psu /ESTIMATOR TYPE=EQUAL_WOR /INCLPROB VARIABLE=fpc1
          /DESIGN /ESTIMATOR TYPE=EQUAL_WOR /INCLPROB VARIABLE=fpc2.
        """;

    private sealed record Ref(double MeanSe, double MeanDeff, double TotalSe, double TotalDeff, double PopSe, double RatioSe, double RatioDeff,
        double Sub1MeanSe, double Sub1TotalSe, double Sub2RatioSe, double[] GTotalSe, double[] GPctSe, double[] GPctDeff,
        double[] RowPctSe, double[] TablePctSe, double ChiF, double ChiNdf, double ChiDdf, double ChiP, double LogOrSe, double LogRrSe, double RdSe);

    private static readonly Ref Wr = new(0.4157345375, 1.39533103, 3845.700169, 24.18522936, 191.1557846, 0.1882214938, 1.354733042,
        0.610336301, 2431.476873, 0.2492034108, [123.7013107, 108.1946151, 166.2321377], [0.04182232489, 0.04669853063, 0.06890516201],
        [0.8175491652, 0.9817261068, 1.89531301], [0.1270122523, 0.07105622178, 0.05668336821],
        [0.0546311491, 0.03213056831, 0.05408718488, 0.02899299382, 0.03188580248, 0.0302619294],
        1.836362702, 1.840173783, 22.08208539, 0.1848040441, 0.3895646124, 0.1515483982, 0.08826837681);

    private static readonly Ref Wor = new(0.3916309407, 1.238223475, 3614.133003, 21.36031385, 178.6879691, 0.185206819, 1.311684048,
        0.5845160046, 2388.554453, 0.2457702901, [122.280791, 106.4819986, 160.0515193], [0.04236214423, 0.04640241474, 0.06702470427],
        [0.8387903115, 0.9693153087, 1.79327643], [0.1233229154, 0.07157987998, 0.05800639528],
        [0.05262193569, 0.03204889925, 0.05320617048, 0.02984274228, 0.03198069512, 0.03025008972],
        1.91526133, 1.866372597, 22.39647116, 0.1725574876, 0.3886726634, 0.150238847, 0.08780206786);

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Descriptives_match_R_survey(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""

            CSDESCRIPTIVES /PLAN FILE='{_dir}/{design}.csaplan'
              /SUMMARY VARIABLES=y /MEAN TTEST=18 /SUM
              /RATIO NUMERATOR=y DENOMINATOR=x
              /STATISTICS SE DEFF CIN COUNT.
            CSDESCRIPTIVES /PLAN FILE='{_dir}/{design}.csaplan'
              /SUMMARY VARIABLES=y /MEAN /SUM /RATIO NUMERATOR=y DENOMINATOR=x
              /SUBPOP TABLE=sub.
            """);
        var pop = Table(doc, "Population Size");
        Rel(2221.891446, Value(pop, "Total", "Estimate"));
        Rel(r.PopSe, Value(pop, "Total", "Standard Error"));
        var uni = Table(doc, "Univariate Statistics");
        Rel(18.80575359, Value(uni, ["Mean", "y"], "Estimate"));
        Rel(r.MeanSe, Value(uni, ["Mean", "y"], "Standard Error"));
        Rel(r.MeanDeff, Value(uni, ["Mean", "y"], "Design Effect"));
        Rel(41784.34303, Value(uni, ["Sum", "y"], "Estimate"));
        Rel(r.TotalSe, Value(uni, ["Sum", "y"], "Standard Error"));
        Rel(r.TotalDeff, Value(uni, ["Sum", "y"], "Design Effect"));
        Assert.Equal(93, Value(uni, ["Mean", "y"], "Unweighted Count"));
        double tq = MathNet.Numerics.Distributions.StudentT.InvCDF(0, 1, 12, .975);
        Rel(18.80575359 - tq * r.MeanSe, Value(uni, ["Mean", "y"], "95% CI Lower"));
        var rat = Table(doc, "Ratios");
        Rel(3.582843362, Value(rat, "y / x", "Estimate"));
        Rel(r.RatioSe, Value(rat, "y / x", "Standard Error"));
        Rel(r.RatioDeff, Value(rat, "y / x", "Design Effect"));
        var tt = Table(doc, "Hypothesis Tests");
        Rel((18.80575359 - 18) / r.MeanSe, Value(tt, ["Mean", "y"], "t"));
        Assert.Equal(12, Value(tt, ["Mean", "y"], "df"));

        var uniSub = Table(doc, "Univariate Statistics", last: true);
        Rel(19.34622606, Value(uniSub, ["sub = 1", "Mean", "y"], "Estimate"));
        Rel(r.Sub1MeanSe, Value(uniSub, ["sub = 1", "Mean", "y"], "Standard Error"));
        Rel(16796.04005, Value(uniSub, ["sub = 1", "Sum", "y"], "Estimate"));
        Rel(r.Sub1TotalSe, Value(uniSub, ["sub = 1", "Sum", "y"], "Standard Error"));
        var ratSub = Table(doc, "Ratios", last: true);
        Rel(3.661213905, Value(ratSub, ["sub = 2", "y / x"], "Estimate"));
        Rel(r.Sub2RatioSe, Value(ratSub, ["sub = 2", "y / x"], "Standard Error"));
    }

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Tabulate_matches_R_survey(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""

            CSTABULATE /PLAN FILE='{_dir}/{design}.csaplan' /TABLES VARIABLES=g
              /CELLS POPSIZE TABLEPCT /STATISTICS SE DEFF CIN /TEST HOMOGENEITY.
            CSTABULATE /PLAN FILE='{_dir}/{design}.csaplan' /TABLES VARIABLES=g BY b
              /CELLS ROWPCT TABLEPCT /STATISTICS SE /TEST INDEPENDENCE.
            COMPUTE g2 = 1 + (g = 3).
            CSTABULATE /PLAN FILE='{_dir}/{design}.csaplan' /TABLES VARIABLES=g2 BY b
              /TEST INDEPENDENCE ODDSRATIO RELRISK RISKDIFF.
            """);
        var one = Table(doc, "g");
        double[] tot = [641.858115, 685.242384, 894.790947], pct = [0.2888791512, 0.3084049787, 0.4027158701];
        for (int k = 0; k < 3; k++)
        {
            string c = (k + 1).ToString();
            Rel(tot[k], Value(one, [c, "Estimate"], "Population Size"));
            Rel(r.GTotalSe[k], Value(one, [c, "Standard Error"], "Population Size"));
            Rel(100 * pct[k], Value(one, [c, "Estimate"], "% of Total"));
            Rel(100 * r.GPctSe[k], Value(one, [c, "Standard Error"], "% of Total"));
            Rel(r.GPctDeff[k], Value(one, [c, "Design Effect"], "% of Total"));
        }
        double lo = Value(one, ["1", "95% CI Lower"], "% of Total"), hi = Value(one, ["1", "95% CI Upper"], "% of Total");
        Assert.True(lo < 100 * pct[0] && hi > 100 * pct[0]);

        var two = Table(doc, "g * b");
        double[] row1 = [0.5634836789, 0.4832225133, 0.7165592725];
        for (int k = 0; k < 3; k++)
        {
            string c = (k + 1).ToString();
            Rel(100 * row1[k], Value(two, [c, "% within g", "Estimate"], "1"));
            Rel(100 * r.RowPctSe[k], Value(two, [c, "% within g", "Standard Error"], "1"));
        }
        double[] cellPct = [0.1627786869, 0.1490282289, 0.2885697909, 0.1261004643, 0.1593767498, 0.1141460792];
        for (int k = 0; k < 6; k++)
        {
            string g = (k % 3 + 1).ToString(), b = (k / 3 + 1).ToString();
            Rel(100 * cellPct[k], Value(two, [g, "% of Total", "Estimate"], b));
            Rel(100 * r.TablePctSe[k], Value(two, [g, "% of Total", "Standard Error"], b));
        }
        var ind = Table(doc, "Tests of Independence — g * b");
        Rel(r.ChiF, Value(ind, "Adjusted F", "Value"));
        Rel(r.ChiNdf, Value(ind, "Adjusted F", "df1"));
        Rel(r.ChiDdf, Value(ind, "Adjusted F", "df2"));
        Rel(r.ChiP, Value(ind, "Adjusted F", "Sig."));
        Assert.NotNull(Table(doc, "Tests of Homogeneity — g"));

        var risk = Table(doc, "Risk Estimate — g2 * b");
        double or = Math.Exp(-0.8392360203);
        Rel(or, Value(risk, "Odds Ratio", "Estimate"));
        Rel(or * r.LogOrSe, Value(risk, "Odds Ratio", "Standard Error"));
        string rrLabel = "Relative Risk (b = 1): g2 1.00 vs. 2.00", rdLabel = "Risk Difference (b = 1): g2 1.00 vs. 2.00";
        double rr = Math.Exp(-0.3167144829);
        Rel(rr, Value(risk, rrLabel, "Estimate"));
        Rel(rr * r.LogRrSe, Value(risk, rrLabel, "Standard Error"));
        Rel(-0.1945180861, Value(risk, rdLabel, "Estimate"));
        Rel(r.RdSe, Value(risk, rdLabel, "Standard Error"));
    }

    [Fact]
    public void Plan_files_round_trip()
    {
        var (_, doc) = Go(Data(), $"""
            CSPLAN SAMPLE /PLAN FILE='{_dir}/s.csplan' /PLANVARS SAMPLEWEIGHT=FinalWt
              /DESIGN STAGELABEL='Schools' STRATA=stratum CLUSTER=psu
              /METHOD TYPE=PPS_WOR ESTIMATION=WR /MOS VARIABLE=x MIN=2
              /RATE MATRIX=stratum; 1 0.5; 2 0.4; 3 0.3 MINSIZE=2
              /STAGEVARS POPSIZE WEIGHT(StageWt)
              /DESIGN /METHOD TYPE=SIMPLE_WOR /SIZE VALUE=3.
            CSPLAN VIEW /PLAN FILE='{_dir}/s.csplan' /PRINT PLAN MATRIX.
            """);
        var plan = CsPlan.Load($"{_dir}/s.csplan");
        Assert.Equal(2, plan.SampleStages.Count);
        var s1 = plan.SampleStages[0];
        Assert.Equal("pps_wor", s1.Method);
        Assert.Equal("Schools", s1.Label);
        Assert.Equal(["stratum"], s1.Strata);
        Assert.Equal("x", s1.MosVariable);
        Assert.Equal(2, s1.MosMin);
        Assert.Equal(3, s1.Rate!.Matrix.Count);
        Assert.Equal(0.4, s1.Rate.Matrix[1].Value);
        Assert.Equal(2, s1.MinSize);
        Assert.Equal("PopulationSize_1_", s1.PopSizeVar);
        Assert.Equal("StageWt", s1.WeightVar);
        Assert.Equal(3, plan.SampleStages[1].Size!.Single);
        Assert.True(plan.WrEstimation);
        Assert.Equal("FinalWt", plan.AnalysisWeight);
        Assert.Single(plan.AnalysisStages); // WR estimation in stage 1 ends the analysis design
        Assert.Equal("wr", plan.AnalysisStages[0].Estimator);
        Assert.NotNull(Table(doc, "Sample Design Summary"));
        Assert.NotNull(Table(doc, "Rate — Stage 1"));
    }

    [Fact]
    public void Select_simple_random_sample_by_stratum()
    {
        var ds = Data();
        var syntax = $"""
            CSPLAN SAMPLE /PLAN FILE='{_dir}/srs.csplan' /DESIGN STRATA=stratum /METHOD TYPE=SIMPLE_WOR /SIZE VALUE=5
              /STAGEVARS POPSIZE SAMPSIZE.
            CSSELECT /PLAN FILE='{_dir}/srs.csplan' /CRITERIA SEED=4321 /PRINT SELECTION CPS.
            """;
        var (s, doc) = Go(ds, syntax);
        var w = ds.GetNumeric(ds.Find("SampleWeight_Final_")!);
        var pr = ds.GetNumeric(ds.Find("InclusionProbability_1_")!);
        var strat = ds.GetNumeric(ds.Find("stratum")!);
        Assert.Equal(15, Enumerable.Range(0, ds.CaseCount).Count(i => !double.IsNaN(w[i])));
        foreach (int h in new[] { 1, 2, 3 })
        {
            var rows = Enumerable.Range(0, ds.CaseCount).Where(i => strat[i] == h).ToList();
            Assert.Equal(rows.Count, rows.Where(i => !double.IsNaN(w[i])).Sum(i => w[i]), 9); // weights add up to the stratum size
            Assert.All(rows.Where(i => !double.IsNaN(w[i])), i => Assert.Equal(5.0 / rows.Count, pr[i], 12));
        }
        Assert.Equal(15, Value(Table(doc, "Case Processing Summary"), "Cases Selected", "N"));

        // The same seed draws the same sample.
        var ds2 = Data();
        Go(ds2, syntax);
        var w2 = ds2.GetNumeric(ds2.Find("SampleWeight_Final_")!);
        Assert.Equal(Enumerable.Range(0, ds.CaseCount).Select(i => double.IsNaN(w[i])), Enumerable.Range(0, ds.CaseCount).Select(i => double.IsNaN(w2[i])));
    }

    [Fact]
    public void Select_pps_clusters_and_sample_file()
    {
        var ds = Data();
        var (s, _) = Go(ds, $"""
            CSPLAN SAMPLE /PLAN FILE='{_dir}/pps.csplan' /DESIGN STRATA=stratum CLUSTER=psu
              /METHOD TYPE=PPS_SAMPFORD /MOS SOURCE=FROMDATA /SIZE VALUE=2
              /DESIGN /METHOD TYPE=SIMPLE_WOR /SIZE VALUE=2.
            CSSELECT /PLAN FILE='{_dir}/pps.csplan' /CRITERIA SEED=77.
            CSPLAN SAMPLE /PLAN FILE='{_dir}/ppswr.csplan' /DESIGN STRATA=stratum CLUSTER=psu
              /METHOD TYPE=PPS_WR /MOS SOURCE=FROMDATA /SIZE VALUE=3.
            CSSELECT /PLAN FILE='{_dir}/ppswr.csplan' /CRITERIA SEED=78 /SAMPLEFILE OUTFILE=wrsample KEEP=id stratum psu /PRINT CPS.
            """, allowWarnings: true);
        var strat = ds.GetNumeric(ds.Find("stratum")!);
        var psu = ds.GetNumeric(ds.Find("psu")!);
        var p1 = ds.GetNumeric(ds.Find("InclusionProbability_1_")!);
        var p2 = ds.GetNumeric(ds.Find("InclusionProbability_2_")!);
        var w = ds.GetNumeric(ds.Find("SampleWeight_Final_")!);
        foreach (int h in new[] { 1, 2, 3 })
        {
            var rows = Enumerable.Range(0, ds.CaseCount).Where(i => strat[i] == h).ToList();
            int nh = rows.Count;
            var chosen = rows.Where(i => !double.IsNaN(p1[i])).Select(i => psu[i]).Distinct().ToList();
            Assert.Equal(2, chosen.Count);
            foreach (var c in chosen)
            {
                var members = rows.Where(i => psu[i] == c).ToList();
                double expected = Math.Min(1, 2.0 * members.Count / nh);
                Assert.All(members.Where(i => !double.IsNaN(p1[i])), i => Assert.Equal(expected, p1[i], 12));
                var picked = members.Where(i => !double.IsNaN(p2[i])).ToList();
                Assert.Equal(2, picked.Count); // two cases in each selected cluster
                Assert.All(picked, i => Assert.Equal(p1[i] * 2.0 / members.Count, 1 / w[i], 12));
            }
        }
        var sample = s.NamedDatasets["wrsample"];
        var idx = sample.GetNumeric(sample.Find("Index_1_")!);
        var sStrat = sample.GetNumeric(sample.Find("stratum")!);
        var sPsu = sample.GetNumeric(sample.Find("psu")!);
        foreach (int h in new[] { 1, 2, 3 }) // three draws (cluster, duplication index) in each stratum; all cases of a drawn cluster are written
            Assert.Equal(3, Enumerable.Range(0, sample.CaseCount).Where(i => sStrat[i] == h).Select(i => (sPsu[i], idx[i])).Distinct().Count());
        Assert.Null(sample.Find("y"));
    }

    [Fact]
    public void Reads_spss_sample_plans_when_installed()
    {
        var dir = @"C:\Program Files\IBM\SPSS\Statistics\27\Samples\English";
        if (!Directory.Exists(dir)) return; // local check only; IBM files are not part of the repository
        foreach (var f in Directory.GetFiles(dir, "*.cs*plan"))
        {
            var plan = CsPlan.Load(f);
            Assert.True(plan.AnalysisStages.Count > 0 || plan.HasSample, f);
            Go(Data(), $"CSPLAN VIEW /PLAN FILE='{f.Replace('\\', '/')}'.");
        }
    }

    [Fact]
    public void Unequal_wor_estimation_is_refused_with_advice()
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(Data()), doc);
        s.Run($"""
            CSPLAN ANALYSIS /PLAN FILE='{_dir}/u.csaplan' /PLANVARS ANALYSISWEIGHT=w /DESIGN STRATA=stratum CLUSTER=psu /ESTIMATOR TYPE=UNEQUAL_WOR.
            CSDESCRIPTIVES /PLAN FILE='{_dir}/u.csaplan' /SUMMARY VARIABLES=y /MEAN.
            """);
        var err = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Single(t => t.Kind == OutputTextKind.Error);
        Assert.Contains("UNEQUAL_WOR", err.Text);
    }
}

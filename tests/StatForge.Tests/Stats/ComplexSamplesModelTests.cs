using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;
using Xunit.Abstractions;

namespace StatForge.Tests.Stats;

/// <summary>
/// Complex samples regression models (CSGLM, CSLOGISTIC, CSORDINAL, CSCOXREG). Reference values come from R 4.6 with survey 4.5
/// (svyglm gaussian / quasibinomial, svyolr, svycoxph) and svyVGAM (svy_vglm multinomial) on TestData/cs.csv, analyzed as a
/// one-stage with-replacement design and as a two-stage equal-probability without-replacement design. Wald statistics were
/// computed in R from coef() and vcov() with the design degrees of freedom (12). The R fits were run with tight convergence
/// (glm epsilon 1e-15, optim reltol 1e-16 with ndeps 1e-5, coxph eps 1e-14).
/// </summary>
public class ComplexSamplesModelTests(ITestOutputHelper log) : StatsTestBase, IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sfcsm").FullName.Replace('\\', '/');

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

    /// <summary>R printed 12 significant digits; iterative fits converge to about 1e-9.</summary>
    private static void Rel(double expected, double actual, double tol = 1e-7) =>
        Assert.True(Math.Abs(expected - actual) <= tol * Math.Max(1, Math.Abs(expected)), $"Expected {expected:R}, actual {actual:R}");

    private string Plans() => $"""
        CSPLAN ANALYSIS /PLAN FILE='{_dir}/wr.csaplan' /PLANVARS ANALYSISWEIGHT=w
          /DESIGN STRATA=stratum CLUSTER=psu /ESTIMATOR TYPE=WR.
        CSPLAN ANALYSIS /PLAN FILE='{_dir}/wor.csaplan' /PLANVARS ANALYSISWEIGHT=w
          /DESIGN STRATA=stratum CLUSTER=psu /ESTIMATOR TYPE=EQUAL_WOR /INCLPROB VARIABLE=fpc1
          /DESIGN /ESTIMATOR TYPE=EQUAL_WOR /INCLPROB VARIABLE=fpc2.

        """;

    private sealed record Ref(double[] GlmSe, double GlmGF, double GlmGP, double GlmGAdjF, double GlmXF, double[] DomSe, double DomGF,
        double[] LogitSe, double LogitGF, double[] MlogitSe, double[] OlrSe, double[] ProbitSe, double[] CoxSe, double[] BreslowSe);

    private static readonly Ref Wr = new([0.941948015426, 0.882312760182, 0.740738811629, 0.146325093124], 0.196517416657, 0.824178828209, 0.180140965269, 17.2474011694,
        [1.3808099931, 1.25669029272, 1.32569284767, 0.228457793308], 0.795029875563,
        [0.703008928389, 0.54294368311, 0.483511909812, 0.112021923979], 2.86025248751,
        [0.978481060065, 0.60114973868, 0.150166049054, 0.110196042142, 0.664758788215, 0.422093555533],
        [0.0723900917923, 0.386934334939, 0.506213158798, 0.610524479717], [0.0413159980174, 0.227431215799, 0.292146645657, 0.365445001806],
        [0.0559429996254, 0.257453042936], [0.0559201155189, 0.257498383211]);

    private static readonly Ref Wor = new([0.912878855613, 0.859145542662, 0.755274776329, 0.142963543198], 0.157394325705, 0.856102370295, 0.144278131896, 18.0680247625,
        [1.33170241515, 1.24099173839, 1.29541309162, 0.222866877642], 0.813370158737,
        [0.681806117322, 0.539009194101, 0.478553797526, 0.105729999414], 2.80531577228,
        [0.963874168431, 0.603237895284, 0.148316588685, 0.107797207993, 0.656194577906, 0.417114142616],
        [0.0734970022964, 0.379654106009, 0.519489292494, 0.60004504406], [0.0419595573703, 0.223428179344, 0.297271449115, 0.357560221359],
        [0.0549673757777, 0.252479657165], [0.0549359491484, 0.252499612565]);

    private static PivotTable Nth(OutputDocument doc, string title, int k) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Where(t => t.Title == title).ElementAt(k);

    private static readonly string[] GlmRows = ["(Intercept)", "[g=1]", "[g=2]", "x"];

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Glm_matches_svyglm(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""
            CSGLM y BY g WITH x /PLAN FILE='{_dir}/{design}.csaplan' /STATISTICS PARAMETER SE TTEST CINTERVAL DEFF.
            CSGLM y BY g WITH x /PLAN FILE='{_dir}/{design}.csaplan' /TEST TYPE=ADJF /PRINT SUMMARY.
            CSGLM y BY g WITH x /PLAN FILE='{_dir}/{design}.csaplan' /DOMAIN VARIABLE=sub(1).
            """);
        var pe = Table(doc, "Parameter Estimates");
        double[] coef = [15.6165778645, 0.157509675911, -0.149087852799, 0.607687973796];
        for (int i = 0; i < 4; i++)
        {
            Rel(coef[i], Value(pe, GlmRows[i], "Estimate"));
            Rel(r.GlmSe[i], Value(pe, GlmRows[i], "Std. Error"));
        }
        Assert.Equal(0, Value(pe, "[g=3]", "Estimate"));
        Assert.Equal(12, Value(pe, "x", "df"));
        double t = coef[3] / r.GlmSe[3];
        Rel(2 * (1 - MathNet.Numerics.Distributions.StudentT.CDF(0, 1, 12, t)), Value(pe, "x", "Sig."), 1e-6);
        Rel(coef[3] - MathNet.Numerics.Distributions.StudentT.InvCDF(0, 1, 12, 0.975) * r.GlmSe[3], Value(pe, "x", "Lower"));

        var te = Table(doc, "Tests of Model Effects");
        Rel(r.GlmGF, Value(te, "g", "Wald F"));
        Rel(r.GlmGP, Value(te, "g", "Sig."), 1e-6);
        Rel(r.GlmXF, Value(te, "x", "Wald F"));
        Assert.Equal(2, Value(te, "g", "df1"));
        Assert.Equal(12, Value(te, "g", "df2"));
        var adj = Nth(doc, "Tests of Model Effects", 1);
        Rel(r.GlmGAdjF, Value(adj, "g", "Adjusted Wald F"));
        Assert.Equal(11, Value(adj, "g", "df2"));
        Rel(0.208231062743, Value(Table(doc, "Model Summary"), "", "R Square"));

        var dom = Nth(doc, "Parameter Estimates", 2);
        double[] dcoef = [16.0658954199, 1.47982158397, 1.25906578301, 0.438697907524];
        for (int i = 0; i < 4; i++)
        {
            Rel(dcoef[i], Value(dom, GlmRows[i], "Estimate"));
            Rel(r.DomSe[i], Value(dom, GlmRows[i], "Std. Error"));
        }
        var dte = Nth(doc, "Tests of Model Effects", 2);
        Rel(r.DomGF, Value(dte, "g", "Wald F"));
    }

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Logistic_matches_svyglm_and_svy_vglm(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""
            CSLOGISTIC b BY g WITH x /PLAN FILE='{_dir}/{design}.csaplan' /PRINT SUMMARY CLASSTABLE.
            CSLOGISTIC o(HIGH) BY b WITH x /PLAN FILE='{_dir}/{design}.csaplan'.
            """);
        var pe = Table(doc, "Parameter Estimates");
        double[] coef = [1.83532309014, -0.755790930238, -1.01692276394, -0.163524444628];
        for (int i = 0; i < 4; i++)
        {
            Rel(coef[i], Value(pe, GlmRows[i], "Estimate"));
            Rel(r.LogitSe[i], Value(pe, GlmRows[i], "Std. Error"));
        }
        Rel(Math.Exp(coef[3]), Value(pe, "x", "Exp(B)"));
        Rel(r.LogitGF, Value(Table(doc, "Tests of Model Effects"), "g", "Wald F"));
        Assert.NotNull(Table(doc, "Classification"));
        Assert.NotNull(Table(doc, "Pseudo R Squares"));

        var mpe = Nth(doc, "Parameter Estimates", 1);
        // Logit 1 (o = 1 vs 3) and logit 2 (o = 2 vs 3): intercept, [b=1], x.
        double[][] mc = [[-0.396298516432, 0.0430748430617, -0.184365524249], [-0.206860285092, -0.110846351038, 0.0676051128195]];
        double[][] ms = [[r.MlogitSe[0], r.MlogitSe[4], r.MlogitSe[2]], [r.MlogitSe[1], r.MlogitSe[5], r.MlogitSe[3]]];
        string[] rows = ["(Intercept)", "[b=1]", "x"];
        for (int k = 0; k < 2; k++)
            for (int i = 0; i < 3; i++)
            {
                Rel(mc[k][i], Value(mpe, [(k + 1).ToString(), rows[i]], "Estimate"));
                Rel(ms[k][i], Value(mpe, [(k + 1).ToString(), rows[i]], "Std. Error"));
            }
    }

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Ordinal_matches_svyolr(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""
            CSORDINAL o BY b WITH x /PLAN FILE='{_dir}/{design}.csaplan' /PRINT SUMMARY CLASSTABLE.
            CSORDINAL o BY b WITH x /PLAN FILE='{_dir}/{design}.csaplan' /LINK FUNCTION=PROBIT.
            """);
        var pe = Table(doc, "Parameter Estimates");
        Rel(-1.74125451323, Value(pe, "Threshold [o=1]", "Estimate"));
        Rel(0.549814080373, Value(pe, "Threshold [o=2]", "Estimate"));
        Rel(0.0562639723273, Value(pe, "[b=1]", "Estimate"));
        Rel(0.0340497586911, Value(pe, "x", "Estimate"));
        Rel(r.OlrSe[2], Value(pe, "Threshold [o=1]", "Std. Error"));
        Rel(r.OlrSe[3], Value(pe, "Threshold [o=2]", "Std. Error"));
        Rel(r.OlrSe[1], Value(pe, "[b=1]", "Std. Error"));
        Rel(r.OlrSe[0], Value(pe, "x", "Std. Error"));

        var pp = Nth(doc, "Parameter Estimates", 1);
        Rel(-0.998491926508, Value(pp, "Threshold [o=1]", "Estimate"));
        Rel(0.0229358076791, Value(pp, "[b=1]", "Estimate"));
        Rel(0.0279086792783, Value(pp, "x", "Estimate"));
        Rel(r.ProbitSe[2], Value(pp, "Threshold [o=1]", "Std. Error"));
        Rel(r.ProbitSe[3], Value(pp, "Threshold [o=2]", "Std. Error"));
        Rel(r.ProbitSe[1], Value(pp, "[b=1]", "Std. Error"));
        Rel(r.ProbitSe[0], Value(pp, "x", "Std. Error"));
    }

    [Theory]
    [InlineData("wr")]
    [InlineData("wor")]
    public void Cox_matches_svycoxph(string design)
    {
        var r = design == "wr" ? Wr : Wor;
        var (_, doc) = Go(Data(), Plans() + $"""
            CSCOXREG t BY b WITH x /VARIABLES STATUS=d(1) /PLAN FILE='{_dir}/{design}.csaplan'.
            CSCOXREG t BY b WITH x /VARIABLES STATUS=d(1) /PLAN FILE='{_dir}/{design}.csaplan' /CRITERIA TIES=BRESLOW.
            """);
        var pe = Table(doc, "Parameter Estimates");
        Rel(0.193769313017, Value(pe, "x", "Estimate"));
        Rel(-0.327293111011, Value(pe, "[b=1]", "Estimate"));
        Rel(r.CoxSe[0], Value(pe, "x", "Std. Error"));
        Rel(r.CoxSe[1], Value(pe, "[b=1]", "Std. Error"));
        Assert.Equal(0, Value(pe, "[b=2]", "Estimate"));
        var ev = Table(doc, "Event Information");
        Assert.Equal(81, Value(ev, "Event", "Unweighted Count"));

        var br = Nth(doc, "Parameter Estimates", 1);
        Rel(0.193502785917, Value(br, "x", "Estimate"));
        Rel(-0.329008871076, Value(br, "[b=1]", "Estimate"));
        Rel(r.BreslowSe[0], Value(br, "x", "Std. Error"));
        Rel(r.BreslowSe[1], Value(br, "[b=1]", "Std. Error"));
    }

    [Fact]
    public void Custom_tests_emmeans_odds_ratios_and_save()
    {
        var (s, doc) = Go(Data(), Plans() + $"""
            CSGLM y BY g b WITH x /PLAN FILE='{_dir}/wr.csaplan' /MODEL g b g*b x
              /CUSTOM LABEL='g1 vs g3' LMATRIX=g 1 0 -1 g*b 1/2 1/2 0 0 -1/2 -1/2
              /EMMEANS TABLES=g COMPARE=g CONTRAST=SIMPLE(3) /EMMEANS
              /TEST PADJUST=BONFERRONI /SAVE PRED RESID(res).
            CSLOGISTIC b BY g WITH x /PLAN FILE='{_dir}/wr.csaplan' /ODDSRATIOS FACTOR=[g] /ODDSRATIOS COVARIATE=[x(1 2)]
              /SAVE PREDPROB PREDVAL.
            CSORDINAL o BY b WITH x /PLAN FILE='{_dir}/wr.csaplan' /SAVE CUMPROB PREDPROB PREDVAL.
            CSCOXREG t BY b WITH x /VARIABLES STATUS=d(1) /PLAN FILE='{_dir}/wr.csaplan' /SAVE XBETA MARTINGALE SCORE DFBETA
              /PRINT COVB CORB HISTORY.
            """);
        // The custom contrast equals the EMMEANS g1 - g3 comparison.
        var custom = Table(doc, "Custom Hypothesis Test 1: g1 vs g3 — Individual Test Results");
        var cmp = Table(doc, "Estimated Marginal Means 1: g comparisons — Individual Test Results");
        Rel(Value(cmp, "1 vs. 3", "Contrast Estimate"), Value(custom, "L1", "Contrast Estimate"));
        Rel(Value(cmp, "1 vs. 3", "Std. Error"), Value(custom, "L1", "Std. Error"));
        var emm = Table(doc, "Estimated Marginal Means 1: g");
        Rel(Value(emm, "1", "Mean") - Value(emm, "3", "Mean"), Value(cmp, "1 vs. 3", "Contrast Estimate"));
        Assert.NotNull(Table(doc, "Estimated Marginal Means 2: Overall"));
        // Odds ratio of g = 1 vs 3 is exp(B[g=1]) in a main-effects model.
        var pe = Nth(doc, "Parameter Estimates", 1);
        Rel(Math.Exp(Value(pe, "[g=1]", "Estimate")), Value(Table(doc, "Odds Ratios 1"), "g (1 vs. 3)", "Odds Ratio"));
        Rel(Math.Exp(2 * Value(pe, "x", "Estimate")), Value(Table(doc, "Odds Ratios 2"), "x (unit change 2)", "Odds Ratio"));
        var ds = s.Dataset;
        foreach (var name in new[] { "Predicted", "res", "PredictedProbability_1", "PredictedValue", "CumulativeProbability_1", "XBeta", "Martingale", "Score_1", "DFBeta_1" })
            Assert.NotNull(ds.Find(name));
        // Martingale residuals sum to zero with the weights; predicted + residual = observed.
        var w = ds.GetNumeric(ds.Find("w")!);
        var m = ds.GetNumeric(ds.Find("Martingale")!);
        Assert.True(Math.Abs(Enumerable.Range(0, ds.CaseCount).Sum(i => w[i] * m[i])) < 1e-8);
        var y = ds.GetNumeric(ds.Find("y")!);
        Assert.True(Math.Abs(ds.GetNumeric(ds.Find("Predicted")!)[5] + ds.GetNumeric(ds.Find("res")!)[5] - y[5]) < 1e-9);
        Assert.NotNull(Table(doc, "Correlations of Parameter Estimates"));
        Assert.NotNull(Table(doc, "Iteration History"));
    }
}

using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;
using Xunit.Abstractions;

namespace StatForge.Tests.Stats;

/// <summary>
/// GENLINMIXED against an independent residual pseudo-likelihood implementation (numpy / scipy, REML of the linearized model
/// optimized by L-BFGS-B) on simulated clustered data: 30 subjects × 8 cases, covariate x, factor a (3 levels, last reference).
/// </summary>
public class GenlinMixedTests(ITestOutputHelper log) : StatsTestBase
{
    private static Dataset Data()
    {
        var ds = CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "glmm.csv"));
        ds.Find("a")!.Measure = MeasureLevel.Nominal;
        ds.Find("subj")!.Measure = MeasureLevel.Nominal;
        foreach (var name in new[] { "x", "yb", "yc", "yn" }) ds.Find(name)!.Measure = MeasureLevel.Scale;
        return ds;
    }

    private (Session S, OutputDocument Doc) Go(Dataset ds, string syntax)
    {
        var doc = new OutputDocument();
        var s = new Session(new DataEditor(ds), doc);
        s.Run(syntax);
        foreach (var t in doc.Procedures.SelectMany(p => p.Items))
            log.WriteLine(t is PivotTable pt ? pt.ToText() : t is OutputText ot ? $"[{ot.Kind}] {ot.Text}" : t.Title);
        Assert.DoesNotContain(doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Kind is OutputTextKind.Error or OutputTextKind.Warning);
        return (s, doc);
    }

    private static PivotTable Table(OutputDocument doc, string title) =>
        doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Last(t => t.Title.StartsWith(title));

    private static void Coefficients(OutputDocument doc, double[] beta, double[] se, int digits)
    {
        var fc = Table(doc, "Fixed Coefficients");
        string[] terms = ["Intercept", "x", "a=1", "a=2"];
        for (int k = 0; k < 4; k++)
        {
            Assert.Equal(beta[k], Value(fc, terms[k], "Coefficient"), digits);
            Assert.Equal(se[k], Value(fc, terms[k], "Std. Error"), digits);
        }
    }

    [Fact]
    public void Binomial_random_intercept_matches_reference()
    {
        var (s, doc) = Go(Data(), """
            GENLINMIXED
              /DATA_STRUCTURE SUBJECTS=subj
              /FIELDS TARGET=yb
              /TARGET_OPTIONS DISTRIBUTION=BINOMIAL LINK=LOGIT REFERENCE=0
              /FIXED EFFECTS=x a USE_INTERCEPT=TRUE
              /RANDOM USE_INTERCEPT=TRUE SUBJECTS=subj COVARIANCE_TYPE=VARIANCE_COMPONENTS SOLUTION=TRUE
              /BUILD_OPTIONS PCONVERGE=1E-9
              /SAVE PREDICTED_VALUES PREDICTED_PROBABILITY PEARSON_RESIDUALS.
            """);
        Coefficients(doc, [-0.5924132588652197, 0.8236302830719174, 0.014849732243887965, 0.9532979104774302],
            [0.3054707485882877, 0.1663880656260742, 0.3865206379611814, 0.36316113394427857], 4);
        Assert.Equal(0.8683381110454569, Value(Table(doc, "Random Effect Covariance"), "Var(Intercept)", "Estimate"), 4);
        Assert.Equal(1085.640201371336, Value(Table(doc, "Model Summary"), "-2 Log Pseudo Likelihood", "Value"), 2);
        Assert.Equal(1, Value(Table(doc, "Fixed Effects"), "x", "df1"));
        Assert.Equal(240 - 4, Value(Table(doc, "Fixed Effects"), "x", "df2"));
        var ds = s.Dataset;
        var p1 = ds.GetNumeric(ds.Find("PredictedProbability_1")!);
        var p2 = ds.GetNumeric(ds.Find("PredictedProbability_2")!);
        for (int r = 0; r < ds.CaseCount; r++) Assert.Equal(1, p1[r] + p2[r], 9);
        Assert.NotNull(ds.Find("PredictedValue"));
        Assert.NotNull(ds.Find("PearsonResidual"));
        Assert.NotNull(Table(doc, "Classification"));
        Assert.NotNull(Table(doc, "Empirical Best Linear Unbiased Predictions"));
    }

    [Fact]
    public void Poisson_random_intercept_matches_reference()
    {
        var (_, doc) = Go(Data(), """
            GENLINMIXED
              /DATA_STRUCTURE SUBJECTS=subj
              /FIELDS TARGET=yc
              /TARGET_OPTIONS DISTRIBUTION=POISSON
              /FIXED EFFECTS=x a
              /RANDOM USE_INTERCEPT=TRUE SUBJECTS=subj
              /BUILD_OPTIONS PCONVERGE=1E-9
              /EMMEANS TABLES=a.
            """);
        Coefficients(doc, [0.4217199145045904, 0.33359749292298796, 0.3086680970878681, 0.4128227478215753],
            [0.11917737678024054, 0.04458173691097287, 0.12108183943562474, 0.11322115985093549], 4);
        Assert.Equal(0.19829208358513623, Value(Table(doc, "Random Effect Covariance"), "Var(Intercept)", "Estimate"), 4);
        Assert.Equal(571.1419726745664, Value(Table(doc, "Model Summary"), "-2 Log Pseudo Likelihood", "Value"), 2);
        var em = Table(doc, "Estimated Means: a");
        Assert.Equal(3, em.Rows.Count);
    }

    [Fact]
    public void Normal_identity_equals_linear_mixed_model()
    {
        var (_, doc) = Go(Data(), """
            GENLINMIXED
              /DATA_STRUCTURE SUBJECTS=subj
              /FIELDS TARGET=yn
              /FIXED EFFECTS=x a
              /RANDOM USE_INTERCEPT=TRUE SUBJECTS=subj.
            """);
        Coefficients(doc, [1.8792152145347718, 1.4735348582856949, 0.4846191522336335, 1.4462091580454812],
            [0.28459427744042076, 0.07566336237183922, 0.19730079386670732, 0.18485196809744342], 5);
        Assert.Equal(1.9354125808842206, Value(Table(doc, "Random Effect Covariance"), "Var(Intercept)", "Estimate"), 4);
        Assert.Equal(1.2959369071780982, Value(Table(doc, "Residual Effect"), "Residual (variance)", "Estimate"), 4);
        Assert.Equal(823.482138120128, Value(Table(doc, "Model Summary"), "-2 Log Pseudo Likelihood", "Value"), 3);

        // The same model through MIXED (REML).
        var (_, mdoc) = Go(Data(), "MIXED yn BY a WITH x /FIXED=x a /RANDOM=INTERCEPT | SUBJECT(subj) COVTYPE(VC) /PRINT=SOLUTION.");
        var mf = Table(mdoc, "Estimates of Fixed Effects");
        Assert.Equal(Value(mf, "x", "Estimate"), Value(Table(doc, "Fixed Coefficients"), "x", "Coefficient"), 5);
    }

    [Fact]
    public void Without_random_effects_binomial_equals_logistic_regression()
    {
        var (_, doc) = Go(Data(), "GENLINMIXED /FIELDS TARGET=yb /TARGET_OPTIONS DISTRIBUTION=BINOMIAL REFERENCE=0 /FIXED EFFECTS=x a.");
        var (_, gdoc) = Go(Data(), "GENLIN yb (REFERENCE=FIRST) BY a WITH x /MODEL x a DISTRIBUTION=BINOMIAL LINK=LOGIT /PRINT SOLUTION.");
        var ge = gdoc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>().Last(t => t.Title.StartsWith("Parameter Estimates"));
        var fc = Table(doc, "Fixed Coefficients");
        Assert.Equal(Value(ge, "x", "B"), Value(fc, "x", "Coefficient"), 6);
        Assert.Equal(Value(ge, "[a=1]", "B"), Value(fc, "a=1", "Coefficient"), 6);
        Assert.Equal(Value(ge, "x", "Std. Error"), Value(fc, "x", "Std. Error"), 6);
    }

    [Fact]
    public void Events_trials_and_errors()
    {
        var ds = Data();
        var (_, doc) = Go(ds, "COMPUTE n = 3.\nCOMPUTE ev = MIN(yc, 3).\nEXECUTE.\nGENLINMIXED /FIELDS TARGET=ev TRIALS=FIELD(n) /FIXED EFFECTS=x /RANDOM USE_INTERCEPT=TRUE SUBJECTS=subj.");
        Assert.Contains("Binomial", Table(doc, "Model Summary").ToText());
        var doc2 = new OutputDocument();
        var s2 = new Session(new DataEditor(Data()), doc2);
        s2.Run("GENLINMIXED /FIELDS TARGET=a /FIXED EFFECTS=x.");
        Assert.Contains(doc2.Procedures.SelectMany(p => p.Items).OfType<OutputText>(), t => t.Text.Contains("exactly two categories"));
    }
}

using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>BAYES procedures and ROC ANALYSIS (references: scipy.integrate.quad for the Bayes factors, scipy.stats for the
/// posteriors, numpy DeLong covariance).</summary>
public class BayesRocTests : StatsTestBase
{
    private static readonly double[] X = [5.1, 4.8, 6.2, 5.9, 5.5, 6.8, 4.9, 5.7, 6.1, 5.3, 5.8, 6.4];
    private static readonly double[] Y = [4.9, 4.7, 5.6, 5.8, 5.1, 6.1, 5.0, 5.2, 5.9, 5.0, 5.6, 5.8];
    private static readonly double[] State = [1, 1, 0, 1, 0, 0, 1, 0, 1, 1, 0, 0];

    private static Dataset Data()
    {
        var ds = new Dataset();
        ds.AddVariable("x"); ds.AddVariable("y"); ds.AddVariable("g"); ds.AddVariable("state");
        for (int i = 0; i < X.Length; i++) ds.AddCase([X[i], Y[i], i < 6 ? 1.0 : 2.0, State[i]]);
        return ds;
    }

    [Fact]
    public void Bayes_one_sample_normal()
    {
        var doc = Run("BAYES ONESAMPLE: Normal\n /CRITERIA CILEVEL=95\n /INFERENCE DISTRIBUTION=NORMAL VARIABLES=x ANALYSIS=BOTH NULLVALUE=5\n /PRIOR VARDIST=DIFFUSE MEANDIST=DIFFUSE.", Data());
        var bf = Table(doc, "Bayes Factor for One-Sample T-Test");
        Assert.Equal(3.9856578777873954, Value(bf, "x", "t"), 6);
        Assert.Equal(0.0473139191715457, Value(bf, "x", "Bayes Factor(a)"), 5);
        var post = Table(doc, "Posterior Distribution Characterization for One-Sample Mean");
        Assert.Equal(0.038603395061728406, Value(post, "x", "Variance"), 8);
        Assert.Equal(5.317173027338782, Value(post, "x", "Lower Bound"), 8);
        Assert.Equal(6.099493639327884, Value(post, "x", "Upper Bound"), 8);
    }

    [Fact]
    public void Bayes_binomial()
    {
        var doc = Run("BAYES ONESAMPLE: Binomial\n /INFERENCE DISTRIBUTION=BINOMIAL VARIABLES=state ANALYSIS=BOTH SUCCESS=LEVEL(1) NULLVALUE=0.5.", Data());
        var post = Table(doc, "Posterior Distribution Characterization for Binomial Inference");
        // 6 successes in 12 with a Beta(1, 1) prior: posterior Beta(7, 7).
        Assert.Equal(0.5, Value(post, "state", "Mean"), 10);
        Assert.Equal(49.0 / (196 * 15), Value(post, "state", "Variance"), 10);
        // BF01 = 0.5^12 / B(7,7) · B(1,1).
        double bf01 = Math.Pow(0.5, 12) / Math.Exp(MathNet.Numerics.SpecialFunctions.BetaLn(7, 7));
        Assert.Equal(bf01, Value(Table(doc, "Bayes Factor for Binomial Inference"), "state", "Bayes Factor(a)"), 8);
    }

    [Fact]
    public void Bayes_related_and_independent()
    {
        var rel = Run("BAYES RELATED: Normal\n /INFERENCE VARIABLES=x WITH y (PAIRED) ANALYSIS=BOTH.", Data());
        Assert.Equal(0.023185117412321918, Value(Table(rel, "Bayes Factor for Related-Sample T-Test"), "x - y", "Bayes Factor(a)"), 5);
        Assert.Equal(0.16142702396624403, Value(Table(rel, "Posterior Distribution Characterization for Related-Sample Mean Difference"), "x - y", "Lower Bound"), 8);
        var ind = Run("BAYES INDEPENDENT: Normal\n /INFERENCE VARIABLES=x ANALYSIS=BOTH GROUP=g SELECT=LEVEL(1 2)\n /PRIOR EQUALDATAVAR=TRUE VARDIST=DIFFUSE\n /ESTBF COMPUTATION=ROUDER.", Data());
        var bt = Table(ind, "Bayes Factor Independent Sample Test");
        Assert.Equal(0.044712417960470714, Value(bt, "x", "t"), 8);
        Assert.Equal(2.1391960408493422, Value(bt, "x", "Bayes Factor(a)"), 5);
        Assert.Equal(-0.8138777151185754, Value(Table(ind, "Posterior Distribution Characterization for Independent Sample Mean"), "x", "Lower Bound"), 8);
    }

    [Fact]
    public void Bayes_correlation()
    {
        var doc = Run("BAYES CORRELATION\n /CRITERIA CILEVEL=95\n /INFERENCE VARIABLES=x y ANALYSIS=BOTH.", Data());
        var bt = Table(doc, "Bayes Factor Inference on Pairwise Correlations");
        Assert.Equal(0.9373070093052812, Value(bt, ["x", "Pearson Correlation"], "y"), 10);
        Assert.Equal(0.0004268617993400249, Value(bt, ["x", "Bayes Factor(a)"], "y"), 6);
        Assert.Equal(0.8833573016170473, Value(Table(doc, "Posterior Distribution Characterization for Pairwise Correlations"), ["x", "Posterior Mean"], "y"), 5);
    }

    [Fact]
    public void Bayes_regression()
    {
        var doc = Run("BAYES REGRESSION y WITH x\n /CRITERIA CILEVEL=95\n /INFERENCE ANALYSIS=BOTH\n /PRIOR TYPE=REFERENCE\n /ESTBF COMPUTATION=JZS.", Data());
        Assert.Equal(0.000256972029933353, Value(Table(doc, "Bayes Factor Model Summary"), "", "Bayes Factor(a)"), 7);
        var co = Table(doc, "Bayesian Estimates of Coefficients");
        Assert.Equal(0.70057965, Value(co, "x", "Mean"), 6);
        Assert.Equal(0.008481619003812613, Value(co, "x", "Variance"), 9);
        Assert.Equal(0.5170413859476974, Value(co, "x", "Lower Bound"), 8);
        var ev = Table(doc, "Bayesian Estimates of Error Variance");
        Assert.Equal(0.023574188820041284, Value(ev, "Error variance", "Mode"), 9);
        Assert.Equal(0.08712431085420456, Value(ev, "Error variance", "Upper Bound"), 8);
    }

    [Fact]
    public void Bayes_anova_runs()
    {
        var doc = Run("BAYES ANOVA x BY g\n /INFERENCE ANALYSIS=BOTH.", Data());
        Assert.NotNull(Table(doc, "Bayes Factor Model Summary"));
        var means = Table(doc, "Bayesian Estimates of Group Means");
        Assert.Equal(X.Take(6).Average(), Value(means, "g = 1.00", "Mean"), 10);
    }

    [Fact]
    public void Roc_analysis_paired_delong()
    {
        var doc = Run("ROC ANALYSIS x y BY state (1)\n /PLOT CURVE=ROC(REFERENCE) PR\n /PRINT SE=TRUE COORDINATES=ROC PR CLASSIFIER=TRUE\n /CRITERIA CUTOFF=INCLUDE TESTPOS=LARGE CI=95 DISTRIBUTION=FREE\n /DESIGN PAIR=TRUE.", Data());
        var a = Table(doc, "Area Under the ROC Curve");
        Assert.Equal(0.16666666666666666, Value(a, "x", "Area"), 10);
        Assert.Equal(0.2638888888888889, Value(a, "y", "Area"), 10);
        var pr = Table(doc, "Paired-Sample Area Difference Under the ROC Curves");
        Assert.Equal(-0.09722222222222224, Value(pr, "x - y", "AUC Difference"), 10);
        Assert.Equal(0.08827915878928166, Value(pr, "x - y", "Std. Error Difference(b)"), 10);
        Assert.Equal(-1.1013043571732175, Value(pr, "x - y", "Asymptotic z"), 8);
        var cm = Table(doc, "Classifier Evaluation Metrics");
        Assert.Equal(2 * 0.16666666666666666 - 1, Value(cm, "x", "Gini Index"), 10);
        Assert.NotNull(Table(doc, "Coordinates of the Precision-Recall Curve"));
    }

    [Fact]
    public void Roc_analysis_matches_roc_and_compares_groups()
    {
        var a = Table(Run("ROC ANALYSIS x BY state (1) /CRITERIA TESTPOS=SMALL.", Data()), "Area Under the ROC Curve");
        var b = Table(Run("ROC x BY state (1) /CRITERIA TESTPOS(SMALL).", Data()), "Area Under the Curve");
        Assert.Equal(Value(b, "x", "Area"), Value(a, "x", "Area"), 12);
        Assert.Equal(Value(b, "x", "Std. Error(a)"), Value(a, "x", "Std. Error(a)"), 12);
        var g = Run("ROC ANALYSIS x BY state (1) /DESIGN GROUP=g.", Data());
        Assert.NotNull(Table(g, "Independent-Group Area Difference Under the ROC Curves"));
    }
}

using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>GENLIN against statsmodels GLM (Newton fits, observed information), with ML scale estimates from scipy.</summary>
public class GenlinTests : StatsTestBase
{
    private static readonly double[] G = [1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 2, 3];
    private static readonly double[] X = [0.51, 2.0, 2.41, 0.11, 0.59, 3.71, 0.28, 0.52, 3.79, 2.49, 1.48, 2.05, 2.65, 1.1, 0.55, 3.15, 2.68, 2.05, 3.27, 2.2, 3.92, 0.82, 2.21, 1.93, 1.41, 2.37, 0.94, 3.21, 3.47, 0.52];
    private static readonly double[] Cnt = [2, 3, 3, 1, 3, 3, 1, 0, 5, 3, 2, 2, 3, 2, 1, 8, 2, 7, 6, 3, 5, 1, 2, 2, 3, 3, 0, 8, 6, 1];
    private static readonly double[] Yb = [0, 1, 1, 0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 0, 1, 0, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 1, 1, 1];
    private static readonly double[] Trials = [9, 12, 6, 8, 6, 6, 11, 13, 6, 11, 11, 12, 12, 10, 6, 12, 6, 9, 14, 10, 7, 5, 7, 10, 13, 13, 7, 12, 11, 13];
    private static readonly double[] Ev = [2, 8, 5, 3, 1, 6, 2, 3, 5, 5, 3, 6, 8, 3, 1, 10, 4, 3, 12, 9, 7, 1, 1, 2, 9, 7, 1, 9, 10, 4];
    private static readonly double[] Yg = [1.275, 2.819, 3.388, 0.956, 0.576, 7.117, 1.569, 1.451, 5.001, 2.35, 3.183, 0.924, 2.844, 3.536, 1.324, 6.387, 5.856, 4.134, 6.165, 0.547, 6.747, 2.33, 6.467, 3.507, 0.968, 3.666, 2.75, 0.878, 4.857, 1.893];
    private static readonly double[] Yn = [3.235, 4.789, 5.792, 2.314, 3.179, 7.106, 1.363, 2.071, 8.214, 6.07, 3.937, 4.416, 5.493, 3.929, 1.159, 7.001, 4.442, 5.406, 6.392, 3.719, 6.656, 2.859, 5.467, 2.75, 4.512, 9.179, 1.131, 7.153, 6.894, 1.973];

    private static Dataset Data()
    {
        var ds = new Dataset();
        string[] names = ["g", "x", "cnt", "yb", "trials", "ev", "yg", "yn"];
        foreach (var n in names) ds.AddVariable(n);
        ds.Find("g")!.Decimals = 0;
        ds.Find("yb")!.Decimals = 0;
        for (int i = 0; i < G.Length; i++) ds.AddCase([G[i], X[i], Cnt[i], Yb[i], Trials[i], Ev[i], Yg[i], Yn[i]]);
        return ds;
    }

    private static void Params(StatForge.Core.Output.OutputDocument doc, string[] names, double[] b, double[] se, double tolB = 1e-7, double tolSe = 1e-6)
    {
        var pe = Table(doc, "Parameter Estimates");
        for (int j = 0; j < names.Length; j++)
        {
            Near(b[j], Value(pe, names[j], "B"), tolB);
            Near(se[j], Value(pe, names[j], "Std. Error"), tolSe);
        }
    }

    [Fact]
    public void Poisson_log_with_factor_and_covariate()
    {
        var doc = Run("GENLIN cnt BY g WITH x /MODEL g x INTERCEPT=YES DISTRIBUTION=POISSON LINK=LOG /PRINT CPS DESCRIPTIVES MODELINFO FIT SUMMARY SOLUTION.", Data());
        Params(doc, ["(Intercept)", "[g=1]", "[g=2]", "x"],
            [-0.17690554719609244, 0.41698093880415754, 0.13203008967312077, 0.4874492998853356],
            [0.3500081702411636, 0.2536341629600001, 0.27819908355524875, 0.1027627341045091]);
        var gf = Table(doc, "Goodness of Fit");
        Near(18.87872183395304, Value(gf, "Deviance", "Value"), 1e-7);
        Near(20.103565895744147, Value(gf, "Pearson Chi-Square", "Value"), 1e-7);
        Near(-50.030558692868425, Value(gf, "Log Likelihood(a)", "Value"), 1e-7);
        Near(108.06111738573685, Value(gf, "Akaike's Information Criterion (AIC)", "Value"), 1e-6);
        Near(113.66590691238547, Value(gf, "Bayesian Information Criterion (BIC)", "Value"), 1e-6);
        Near(26.871813016933373, Value(Table(doc, "Omnibus Test(a)"), "", "Likelihood Ratio Chi-Square"), 1e-6);
        Near(2.9253840084095373, Value(Table(doc, "Tests of Model Effects"), "g", "Wald Chi-Square"), 1e-5);
    }

    [Fact]
    public void Binary_response_models_the_first_category_by_default()
    {
        var doc = Run("GENLIN yb BY g WITH x /MODEL g x DISTRIBUTION=BINOMIAL LINK=LOGIT.", Data());
        Params(doc, ["(Intercept)", "[g=1]", "[g=2]", "x"],
            [2.348875718273598, 0.04525940390783812, 2.3576257496643427, -1.840861157607156],
            [1.3506462877751768, 1.349622823259242, 1.3432177890943917, 0.6705381592309767], 1e-6, 1e-5);
        Near(-11.677241263566186, Value(Table(doc, "Goodness of Fit"), "Log Likelihood(a)", "Value"), 1e-7);
        Assert.Contains(Table(doc, "Model Information").Footnotes, f => f.Contains("models 0 as the response"));
    }

    [Fact]
    public void Events_trials_probit_uses_observed_information()
    {
        var doc = Run("GENLIN ev OF trials WITH x /MODEL x DISTRIBUTION=BINOMIAL LINK=PROBIT.", Data());
        Params(doc, ["(Intercept)", "x"], [-1.082085366389669, 0.5891405391972172], [0.16774974750066285, 0.0775207369489874]);
        var gf = Table(doc, "Goodness of Fit");
        Near(35.62918095672337, Value(gf, "Deviance", "Value"), 1e-6);
        Near(-51.42793633785071, Value(gf, "Log Likelihood(a)", "Value"), 1e-6);
    }

    [Fact]
    public void Gamma_and_normal_with_maximum_likelihood_scale()
    {
        var doc = Run("GENLIN yg WITH x /MODEL x DISTRIBUTION=GAMMA LINK=LOG.", Data());
        Params(doc, ["(Intercept)", "x"], [0.24279941318711293, 0.4149946813359805], [0.18966782244148392, 0.08449427863941739]);
        var pe = Table(doc, "Parameter Estimates");
        Near(0.26786263680675043, Value(pe, "(Scale)", "B"), 1e-8);
        Near(-51.46148476887819, Value(Table(doc, "Goodness of Fit"), "Log Likelihood(a)", "Value"), 1e-6);

        doc = Run("GENLIN yn BY g WITH x /MODEL g x DISTRIBUTION=NORMAL LINK=IDENTITY.", Data());
        Params(doc, ["(Intercept)", "[g=1]", "[g=2]", "x"],
            [0.8088582208921926, 0.841736024831182, 0.8429239497988276, 1.6696121532271637],
            [0.4703426799291736, 0.44742271324067473, 0.44592436069268343, 0.16046571958516417]);
        Near(0.9806438561384699, Value(Table(doc, "Parameter Estimates"), "(Scale)", "B"), 1e-10);
        Near(-42.27496709136091, Value(Table(doc, "Goodness of Fit"), "Log Likelihood(a)", "Value"), 1e-7);
    }

    [Fact]
    public void Negative_binomial_with_fixed_ancillary_and_saved_values()
    {
        var ds = Data();
        var doc = Run("GENLIN cnt BY g WITH x /MODEL g x DISTRIBUTION=NEGBIN(0.5) LINK=LOG /SAVE MEANPRED RESID.", ds);
        Params(doc, ["(Intercept)", "[g=1]", "[g=2]", "x"],
            [-0.1731692277852272, 0.34700730764759413, 0.11511536119958735, 0.4996628716281005],
            [0.49357807797358016, 0.4211479081283314, 0.4345638568633075, 0.16060393903753314]);
        var gf = Table(doc, "Goodness of Fit");
        Near(-58.442455913114316, Value(gf, "Log Likelihood(a)", "Value"), 1e-7);
        Near(9.268915215388931, Value(gf, "Deviance", "Value"), 1e-7);
        var mp = ds.GetNumeric(ds.Find("MeanPredicted")!);
        var rs = ds.GetNumeric(ds.Find("Residual")!);
        for (int i = 0; i < Cnt.Length; i++) Near(Cnt[i], mp[i] + rs[i], 1e-9);
    }
}

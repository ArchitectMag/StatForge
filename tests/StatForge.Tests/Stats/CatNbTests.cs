using StatForge.Core.Data;
using StatForge.IO;

namespace StatForge.Tests.Stats;

/// <summary>NAIVEBAYES, CATREG and CATPCA (references: sklearn CategoricalNB with alpha = 1 on equal-width bins,
/// statsmodels OLS, numpy eigen-decomposition of the correlation matrix).</summary>
public class CatNbTests : StatsTestBase
{
    private static Dataset Data()
    {
        var ds = CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "ml.csv"));
        foreach (var v in ds.Variables) v.Measure = MeasureLevel.Scale;
        foreach (var name in new[] { "f", "cls" }) { ds.Find(name)!.Measure = MeasureLevel.Nominal; ds.Find(name)!.Decimals = 0; }
        return ds;
    }

    [Fact]
    public void Naive_bayes_matches_sklearn_categorical_nb()
    {
        var data = Data();
        var doc = Run("NAIVEBAYES cls BY f WITH x1 x2 /TRAININGSAMPLE VARIABLE=part /SUBSET NOSELECTION /CRITERIA BINS=5 /PRINT CPS SUMMARY CLASSIFICATION /SAVE PREDVAL PREDPROB.", data);
        var ct = Table(doc, "Classification");
        int[][] train = [[11, 0, 2], [1, 7, 3], [1, 3, 13]], test = [[2, 1, 1], [0, 5, 2], [0, 3, 5]];
        for (int a = 0; a < 3; a++)
            for (int b = 0; b < 3; b++)
            {
                Assert.Equal(train[a][b], Value(ct, ["Training", (a + 1).ToString()], (b + 1).ToString()));
                Assert.Equal(test[a][b], Value(ct, ["Test", (a + 1).ToString()], (b + 1).ToString()));
            }
        Assert.Equal(-27.054525247191002, Value(Table(doc, "Model Summary"), "Training Log-Likelihood", "Value"), 6);
        Assert.NotNull(data.Find("PredictedValue"));
        Assert.NotNull(data.Find("PredictedProbability_3"));
        var sel = Run("NAIVEBAYES cls BY f WITH x1 x2 x3 /TRAININGSAMPLE VARIABLE=part /SUBSET MAXSIZE=AUTO BESTSUBSET=PSEUDOBIC.", Data());
        Assert.Equal(4, Table(sel, "Predictor Selection Summary").Rows.Count);
    }

    [Fact]
    public void Catreg_numerical_equals_standardized_ols()
    {
        var doc = Run("CATREG VARIABLES=y x1 x2 x3 /ANALYSIS=y(LEVEL=NUME) WITH x1 x2 x3(LEVEL=NUME) /PRINT=R COEFF ANOVA.", Data());
        Assert.Equal(0.886905174749042, Value(Table(doc, "Model Summary"), "Standardized Data", "R Square"), 8);
        var ct = Table(doc, "Coefficients");
        double k = Math.Sqrt(60.0 / 59.0); // the reference standardized y with n − 1 and the predictors with n
        Assert.Equal(0.78658063 * k, Value(ct, "x1", "Beta"), 6);
        Assert.Equal(-0.54817942 * k, Value(ct, "x2", "Beta"), 6);
        Assert.Equal(-0.02162616 * k, Value(ct, "x3", "Beta"), 6);
    }

    [Fact]
    public void Catreg_nominal_predictor_reaches_dummy_coded_fit()
    {
        var data = Data();
        var doc = Run("CATREG VARIABLES=y x1 x2 f /ANALYSIS=y(LEVEL=NUME) WITH x1 x2(LEVEL=NUME) f(LEVEL=NOMI) /MAXITER=500 /CRITITER=.0000001 /PRINT=R COEFF QUANT(f) /SAVE=PRED RES.", data);
        Assert.Equal(0.9227142982989489, Value(Table(doc, "Model Summary"), "Standardized Data", "R Square"), 5);
        Assert.NotNull(Table(doc, "Quantifications: f"));
        Assert.NotNull(data.Find("PRE1"));
        // An ordinal dependent variable gets a monotone quantification and can only improve the fit.
        var ord = Run("CATREG VARIABLES=cls x1 x2 /ANALYSIS=cls(LEVEL=ORDI) WITH x1 x2(LEVEL=NUME) /PRINT=R QUANT(cls).", Data());
        var q = Table(ord, "Quantifications: cls");
        double q1 = Value(q, "1", "Quantification"), q2 = Value(q, "2", "Quantification"), q3 = Value(q, "3", "Quantification");
        Assert.True(q1 <= q2 && q2 <= q3 || q1 >= q2 && q2 >= q3);
        var num = Run("CATREG VARIABLES=cls x1 x2 /ANALYSIS=cls(LEVEL=NUME) WITH x1 x2(LEVEL=NUME) /PRINT=R.", Data());
        Assert.True(Value(Table(ord, "Model Summary"), "Standardized Data", "R Square") >= Value(Table(num, "Model Summary"), "Standardized Data", "R Square") - 1e-9);
    }

    [Fact]
    public void Catpca_numerical_equals_pca()
    {
        var doc = Run("CATPCA VARIABLES=x1 x2 x3 y /ANALYSIS=x1 x2 x3 y(WEIGHT=1,LEVEL=NUME) /DIMENSION=2 /PRINT=LOADING CORR VAF.", Data());
        var ms = Table(doc, "Model Summary");
        Assert.Equal(1.93641481, Value(ms, "1", "Total (Eigenvalue)"), 6);
        Assert.Equal(1.06441413, Value(ms, "2", "Total (Eigenvalue)"), 6);
        var lt = Table(doc, "Component Loadings");
        Assert.Equal(0.7942288772319435, Value(lt, "x1", "1"), 6);
        Assert.Equal(0.8096318921903195, Value(lt, "x2", "2"), 6);
        Assert.Equal(0.9742555281745185, Value(lt, "y", "1"), 6);
    }

    [Fact]
    public void Catpca_optimal_scaling_does_not_lower_fit()
    {
        var data = Data();
        var opt = Run("CATPCA VARIABLES=x1 x2 f cls /ANALYSIS=x1 x2(LEVEL=NUME) f(LEVEL=NOMI) cls(LEVEL=ORDI) /DISCRETIZATION=x1(GROUPING NCAT=7) /DIMENSION=2 /PRINT=QUANT(cls) /SAVE=OBJECT.", data);
        var num = Run("CATPCA VARIABLES=x1 x2 f cls /ANALYSIS=x1 x2 f cls(LEVEL=NUME) /DISCRETIZATION=x1(GROUPING NCAT=7) /DIMENSION=2.", Data());
        Assert.True(Value(Table(opt, "Model Summary"), "Total", "Total (Eigenvalue)") >= Value(Table(num, "Model Summary"), "Total", "Total (Eigenvalue)") - 1e-6);
        Assert.NotNull(data.Find("OBSCO1_1"));
        Assert.NotNull(data.Find("OBSCO2_1"));
    }
}

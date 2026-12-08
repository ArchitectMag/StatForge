using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.IO;
using StatForge.Stats;

namespace StatForge.Tests.Stats;

/// <summary>KNN, LINEAR and MULTIPLE IMPUTATION (references: numpy nearest neighbors with adjusted normalization,
/// statsmodels OLS and a forward stepwise AICc search).</summary>
public class KnnLinearMiTests : StatsTestBase
{
    private static Dataset Data()
    {
        var ds = CsvImporter.Import(Path.Combine(AppContext.BaseDirectory, "TestData", "ml.csv"));
        foreach (var v in ds.Variables) v.Measure = MeasureLevel.Scale;
        ds.Find("f")!.Measure = MeasureLevel.Nominal;
        ds.Find("cls")!.Measure = MeasureLevel.Nominal;
        ds.Find("f")!.Decimals = 0;
        ds.Find("cls")!.Decimals = 0;
        return ds;
    }

    private static Session? LastSession;

    private static OutputDocument RunS(string syntax, Dataset ds)
    {
        var doc = new OutputDocument();
        LastSession = new Session(new DataEditor(ds), doc);
        LastSession.Run(syntax);
        var errors = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>().Where(t => t.Kind == OutputTextKind.Error).Select(t => t.Text).ToList();
        Assert.True(errors.Count == 0, string.Join(" | ", errors));
        return doc;
    }

    [Fact]
    public void Knn_classification_matches_numpy()
    {
        var data = WithFocal(Data());
        var doc = Run("KNN cls (MLEVEL=N) WITH x1 x2\n /CASELABELS VARIABLE=x3\n /FOCALCASES VARIABLE=fc\n /PARTITION VARIABLE=part\n /MODEL METRIC=EUCLID NEIGHBORS=FIXED(K=3)\n /SAVE PREDVAL PARTITION.", data);
        var cps = Table(doc, "Case Processing Summary");
        Assert.Equal(41, Value(cps, ["Sample", "Training"], "N"));
        Assert.Equal(19, Value(cps, "Holdout", "N"));
        var ms = Table(doc, "Model Summary");
        Assert.Equal(34.146341463414636, Value(ms, "Training Percent Incorrect", "Value"), 1);
        Assert.Equal(5.263157894736842, Value(ms, "Holdout Percent Incorrect", "Value"), 1);
        var ct = Table(doc, "Classification Table");
        Assert.Equal(11, Value(ct, ["Training", "1"], "1"));
        Assert.Equal(4, Value(ct, ["Training", "2"], "1"));
        Assert.Equal(13, Value(ct, ["Training", "3"], "3"));
        var peers = Table(doc, "Peers");
        // Case 1's nearest training neighbors are cases 57, 3 and 48 (labelled by x3).
        Assert.Equal(0.04639737, Value(peers, peers.Rows[0].Labels[0], "Nearest Distances", "1"), 6);
        Assert.Equal(0.18803958, Value(peers, peers.Rows[0].Labels[0], "Nearest Distances", "3"), 6);
        Assert.NotNull(data.Find("KNN_PredictedValue"));
        Assert.NotNull(data.Find("KNN_Partition"));
    }

    private static Dataset WithFocal(Dataset ds)
    {
        var fc = ds.AddVariable("fc");
        for (int r = 0; r < ds.CaseCount; r++) ds.GetNumeric(fc)[r] = r == 0 ? 1 : 0;
        return ds;
    }

    [Fact]
    public void Knn_regression_with_factor_matches_numpy()
    {
        var doc = Run("KNN y BY f WITH x1 x2 x3 /PARTITION VARIABLE=part /MODEL NEIGHBORS=FIXED(K=4) /CRITERIA PREDICTED=MEAN.", Data());
        var ms = Table(doc, "Model Summary");
        Assert.Equal(245.05601837499998, Value(ms, "Training Sum of Squares Error", "Value"), 3);
        Assert.Equal(76.94999562500001, Value(ms, "Holdout Sum of Squares Error", "Value"), 3);
    }

    [Fact]
    public void Knn_auto_k_and_features_run()
    {
        var doc = Run("SET SEED=12345.\nKNN cls WITH x1 x2 x3 /PARTITION TRAINING=70 HOLDOUT=30 /MODEL NEIGHBORS=AUTO(KMIN=2 KMAX=6) FEATURES=AUTO /CRITERIA NUMFEATURES=ERRORRATIO(MINCHANGE=0.01).", Data());
        Assert.Equal(5, Table(doc, "Error Summary for k Selection").Rows.Count);
        Assert.NotEmpty(Table(doc, "Feature Selection").Rows);
        var cv = Run("SET SEED=12345.\nKNN cls WITH x1 x2 /PARTITION VARIABLE=part /MODEL NEIGHBORS=AUTO(KMIN=1 KMAX=4) /CROSSVALIDATION FOLDS=5 /SAVE FOLD.", Data());
        Assert.Equal(4, Table(cv, "Error Summary for k Selection").Rows.Count);
    }

    [Fact]
    public void Linear_all_effects_matches_statsmodels()
    {
        var data = Data();
        var doc = Run("LINEAR /FIELDS TARGET=y INPUTS=x1 x2 x3 f /BUILD_OPTIONS OBJECTIVE=STANDARD USE_AUTO_DATA_PREPARATION=FALSE MODEL_SELECTION=NONE /SAVE PREDICTED_VALUES(pv).", data);
        var ct = Table(doc, "Coefficients");
        Assert.Equal(0.23932141503886895, Value(ct, "Intercept", "Coefficient"), 8);
        Assert.Equal(0.6405531909755525, Value(ct, "Intercept", "Std. Error"), 8);
        Assert.Equal(1.471754004209565, Value(ct, "x1", "Coefficient"), 8);
        Assert.Equal(0.05100121433761628, Value(ct, "x2", "Std. Error"), 8);
        Assert.Equal(0.864752448597728, Value(ct, "f=1", "Coefficient"), 8);
        Assert.Equal(1.8315243515659507, Value(ct, "f=2", "Coefficient"), 8);
        var ms = Table(doc, "Model Summary");
        Assert.Equal(4.618409338408192, Value(ms, "Information Criterion (AICc)", "Value"), 6);
        Assert.Equal(0.9162557565087679, Value(ms, "Adjusted R Square (Accuracy)", "Value"), 8);
        Assert.NotNull(data.Find("pv"));
    }

    [Fact]
    public void Linear_forward_stepwise_aicc_matches_reference()
    {
        var doc = Run("LINEAR /FIELDS TARGET=y INPUTS=x1 x2 x3 f /BUILD_OPTIONS USE_AUTO_DATA_PREPARATION=FALSE MODEL_SELECTION=FORWARDSTEPWISE CRITERIA_FORWARD_STEPWISE=AICC.", Data());
        var bt = Table(doc, "Model Building Summary");
        Assert.Equal(3, bt.Rows.Count);
        Assert.Equal(97.38872855316026, Value(bt, "1", "AICc"), 6);
        Assert.Equal(21.048827037401757, Value(bt, "2", "AICc"), 6);
        Assert.Equal(2.6423106125307463, Value(Table(doc, "Model Summary"), "Information Criterion (AICc)", "Value"), 6);
        var effects = Table(doc, "Effects").Rows.Select(r => r.Labels[0]).ToList();
        Assert.DoesNotContain("x3", effects);
        // Best subsets finds the same model here; F-based stepwise as well.
        Assert.Equal(2.6423106125307463, Value(Table(Run("LINEAR /FIELDS TARGET=y INPUTS=x1 x2 x3 f /BUILD_OPTIONS USE_AUTO_DATA_PREPARATION=FALSE MODEL_SELECTION=BESTSUBSETS.", Data()), "Model Summary"), "Information Criterion (AICc)", "Value"), 6);
        Assert.DoesNotContain("x3", Table(Run("LINEAR /FIELDS TARGET=y INPUTS=x1 x2 x3 f /BUILD_OPTIONS USE_AUTO_DATA_PREPARATION=FALSE CRITERIA_FORWARD_STEPWISE=F.", Data()), "Effects").Rows.Select(r => r.Labels[0]));
    }

    private static Dataset WithMissing()
    {
        var ds = Data();
        var x1 = ds.GetNumeric(ds.Find("x1")!);
        var x2 = ds.GetNumeric(ds.Find("x2")!);
        var f = ds.GetNumeric(ds.Find("f")!);
        for (int r = 0; r < ds.CaseCount; r++)
        {
            if (r % 5 == 1) x1[r] = double.NaN;
            if (r % 7 == 2) f[r] = double.NaN;
            if (r % 11 == 3) x2[r] = double.NaN;
        }
        return ds;
    }

    [Fact]
    public void Multiple_imputation_patterns_summary()
    {
        var doc = Run("MULTIPLE IMPUTATION x1 x2 f y /IMPUTE METHOD=NONE /MISSINGSUMMARIES OVERALL VARIABLES(MAXVARS=25 MINPCTMISSING=10) PATTERNS.", WithMissing());
        var ot = Table(doc, "Overall Summary of Missing Values");
        Assert.Equal(1, Value(ot, "Variables", "N"));
        Assert.Equal(60 * 4 - 12 - 9 - 6, Value(ot, "Values", "N"));
        int incomplete = Enumerable.Range(0, 60).Count(r => r % 5 == 1 || r % 7 == 2 || r % 11 == 3);
        Assert.Equal(60 - incomplete, Value(ot, "Cases", "N"));
        var vs = Table(doc, "Variable Summary");
        Assert.Equal(12, Value(vs, "x1", "N"));
        Assert.Equal(3, vs.Rows.Count); // x1 20%, f 15% and x2 at exactly 10%
    }

    [Fact]
    public void Multiple_imputation_fcs_fills_all_values_and_respects_constraints()
    {
        string syntax = "SET SEED=20261208.\nMULTIPLE IMPUTATION x1 x2 f y\n /IMPUTE METHOD=FCS NIMPUTATIONS=3 MAXITER=5\n /CONSTRAINTS x1 (MIN=1 MAX=9 RND=0.5)\n /IMPUTATIONSUMMARIES MODELS DESCRIPTIVES\n /OUTFILE IMPUTATIONS=imp FCSITERATIONS=iter.";
        var src = WithMissing();
        var doc = RunS(syntax, src);
        Assert.Equal("Fully Conditional Specification", Table(doc, "Imputation Results").Rows[0].Cells[0].Text);
        Assert.Equal(3, Table(doc, "Imputation Models").Rows.Count);
        var imp = LastSession!.NamedDatasets["imp"];
        var iterCount = LastSession.NamedDatasets["iter"].CaseCount;
        Assert.Equal(60 * 4, imp.CaseCount);
        var impNo = imp.GetNumeric(imp.Find("Imputation_")!);
        var x1 = imp.GetNumeric(imp.Find("x1")!);
        var f = imp.GetNumeric(imp.Find("f")!);
        var srcX1 = src.GetNumeric(src.Find("x1")!);
        for (int r = 60; r < imp.CaseCount; r++)
        {
            Assert.False(double.IsNaN(x1[r]));
            Assert.Contains(f[r], new[] { 1.0, 2.0, 3.0 });
            int o = r % 60;
            if (!double.IsNaN(srcX1[o])) Assert.Equal(srcX1[o], x1[r]);
            else { Assert.InRange(x1[r], 1, 9); Assert.Equal(0, x1[r] * 2 % 1, 10); }
            Assert.Equal(r / 60, impNo[r]);
        }
        Assert.True(double.IsNaN(x1[1])); // the original data keep their missing values
        Assert.Equal(3 * 5 * 2, iterCount);
        // The same seed reproduces the imputations.
        RunS(syntax, WithMissing());
        var x1b = LastSession!.NamedDatasets["imp"].GetNumeric(LastSession.NamedDatasets["imp"].Find("x1")!);
        for (int r = 0; r < imp.CaseCount; r++) Assert.Equal(x1[r], x1b[r]);
    }

    [Fact]
    public void Multiple_imputation_monotone_auto()
    {
        var ds = Data();
        var x1 = ds.GetNumeric(ds.Find("x1")!);
        var x2 = ds.GetNumeric(ds.Find("x2")!);
        for (int r = 40; r < 60; r++) { x2[r] = double.NaN; if (r >= 50) x1[r] = double.NaN; }
        var doc = RunS("SET SEED=7.\nMULTIPLE IMPUTATION y x2 x1 /IMPUTE METHOD=AUTO NIMPUTATIONS=2 SCALEMODEL=PMM /OUTFILE IMPUTATIONS=mono.", ds);
        Assert.Equal("Monotone", Table(doc, "Imputation Results").Rows[0].Cells[0].Text);
        var imp = LastSession!.NamedDatasets["mono"];
        var ix1 = imp.GetNumeric(imp.Find("x1")!);
        // Predictive mean matching imputes observed values.
        var observed = Enumerable.Range(0, 50).Select(r => x1[r]).ToHashSet();
        for (int r = 60; r < imp.CaseCount; r++) Assert.Contains(ix1[r], observed);
    }
}

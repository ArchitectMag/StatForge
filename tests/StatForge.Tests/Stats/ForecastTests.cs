using StatForge.Core.Data;

namespace StatForge.Tests.Stats;

/// <summary>ARIMA, AREG, EXSMOOTH, PREDICT and FIT (references: statsmodels SARIMAX on the differenced series with a mean
/// regressor, statsmodels Holt / SimpleExpSmoothing with known initial values, numpy Prais-Winsten / Cochrane-Orcutt).</summary>
public class ForecastTests : StatsTestBase
{
    private static readonly double[] Y = [11.278, 9.339, 10.038, 10.577, 9.984, 10.73, 10.167, 10.787, 11.711, 9.919, 10.357, 9.69, 10.08, 8.823, 9.071, 9.42, 10.61, 11.241, 9.078, 9.049, 10.315, 8.002, 8.936, 9.403, 10.928, 10.869, 9.987, 9.722, 9.694, 11.415, 9.964, 9.803, 10.325, 9.969, 9.82, 8.837, 9.625, 9.335, 10.9, 10.843, 10.286, 10.847, 9.968, 11.135, 10.36, 10.801, 9.015, 10.143, 8.293, 7.447, 8.774, 8.456, 9.508, 11.9, 9.635, 9.407, 10.037, 10.453, 9.948, 9.816];
    private static readonly double[] X = [0.351, 0.36, -0.317, 0.26, 0.418, -0.027, 0.73, 0.271, 1.286, 0.996, 1.045, 0.804, 1.141, 0.301, 0.834, 1.681, 0.536, 2.123, 0.927, 2.278, 1.577, 2.489, 2.265, 1.532, 3.025, 3.221, 2.567, 2.563, 2.72, 2.412, 3.549, 2.829, 3.174, 2.903, 3.087, 2.861, 4.229, 3.623, 4.283, 3.907, 3.653, 3.937, 3.92, 4.304, 4.212, 4.35, 3.911, 4.297, 5.627, 4.564, 4.473, 5.269, 5.904, 4.573, 5.296, 5.184, 4.719, 6.067, 5.788, 5.936];
    private static readonly double[] Y2 = [11.98, 10.059, 9.404, 11.097, 10.82, 10.676, 11.627, 11.329, 14.283, 11.911, 12.447, 11.298, 12.362, 9.425, 10.739, 12.782, 11.682, 15.487, 10.932, 13.605, 13.469, 12.98, 13.466, 12.467, 16.978, 17.311, 15.121, 14.848, 15.134, 16.239, 17.062, 15.461, 16.673, 15.775, 15.994, 14.559, 18.083, 16.581, 19.466, 18.657, 17.592, 18.721, 17.808, 19.743, 18.784, 19.501, 16.837, 18.737, 19.547, 16.575, 17.72, 18.994, 21.316, 21.046, 20.227, 19.775, 19.475, 22.587, 21.524, 21.688];
    private static readonly double[] S = [52.248, 48.902, 45.563, 51.62, 51.712, 46.696, 45.231, 50.924, 52.416, 48.582, 45.341, 51.033, 52.863, 48.761, 45.81, 52.032, 54.409, 51.289, 48.872, 54.508, 54.326, 51.476, 49.642, 55.701, 57.443, 54.425, 52.456, 59.577, 60.322, 58.037, 53.99, 61.052, 62.746, 59.819, 58.898, 66.583, 66.638, 61.149, 59.166, 64.351, 65.538, 62.578, 58.134, 62.224, 63.684, 59.928, 56.882, 63.121];

    private static Dataset Data()
    {
        var ds = new Dataset();
        ds.AddVariable("y"); ds.AddVariable("x"); ds.AddVariable("y2");
        for (int i = 0; i < Y.Length; i++) ds.AddCase([Y[i], X[i], Y2[i]]);
        return ds;
    }

    private static Dataset Seasonal()
    {
        var ds = new Dataset();
        ds.AddVariable("s");
        foreach (var v in S) ds.AddCase([v]);
        return ds;
    }

    private static double Pe(StatForge.Core.Output.PivotTable t, string group, string name, string col) => Value(t, [group, name], col);

    [Fact]
    public void Arima_arma11_with_constant_matches_statsmodels()
    {
        var ds = Data();
        var doc = Run("ARIMA y /MODEL=(1,0,1) CONSTANT.", ds);
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(0.377456, Pe(pe, "Non-Seasonal Lags", "AR1", "Estimates"), 3);
        Assert.Equal(0.102712, Pe(pe, "Non-Seasonal Lags", "MA1", "Estimates"), 3); // Box-Jenkins sign
        Assert.Equal(9.956101, Pe(pe, "Constant", "Constant", "Estimates"), 3);
        Assert.Equal(0.157674, Pe(pe, "Constant", "Constant", "Std Error"), 2);
        Assert.Equal(0.364299, Pe(pe, "Non-Seasonal Lags", "AR1", "Std Error"), 2);
        Assert.Equal(-75.694236, Value(Table(doc, "Residual Diagnostics"), "Log-Likelihood", "Value"), 3);
        Assert.Equal(0.728946, Value(Table(doc, "Residual Diagnostics"), "Residual Variance", "Value"), 2);
        Assert.NotNull(ds.Find("FIT_1"));
        Assert.NotNull(ds.Find("SEP_1"));
    }

    [Fact]
    public void Arima_forecasts_after_predict_append_cases()
    {
        var ds = Data();
        Run("PREDICT THRU 65.\nARIMA y /MODEL=(1,0,1) CONSTANT.", ds);
        Assert.Equal(65, ds.CaseCount);
        var fit = ds.GetNumeric(ds.Find("FIT_1")!);
        var sep = ds.GetNumeric(ds.Find("SEP_1")!);
        double[] fc = [9.918828, 9.942032, 9.950791, 9.954097, 9.955345];
        double[] se = [0.853783, 0.885421, 0.889837, 0.890464, 0.890553];
        for (int h = 0; h < 5; h++)
        {
            Assert.Equal(fc[h], fit[60 + h], 2);
            Assert.Equal(se[h], sep[60 + h], 2);
        }
        Assert.True(double.IsNaN(ds.GetNumeric(ds.Find("ERR_1")!)[62]));
    }

    [Fact]
    public void Arima_differenced_with_seasonal_ma_matches_statsmodels()
    {
        var doc = Run("ARIMA s /MODEL=(1,1,0)(0,0,1) 4 CONSTANT.", Seasonal());
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(-0.029911, Pe(pe, "Non-Seasonal Lags", "AR1", "Estimates"), 3);
        Assert.Equal(-0.785947, Pe(pe, "Seasonal Lags", "Seasonal MA1", "Estimates"), 3);
        Assert.Equal(0.152667, Pe(pe, "Constant", "Constant", "Estimates"), 3);
        Assert.Equal(0.113683, Pe(pe, "Seasonal Lags", "Seasonal MA1", "Std Error"), 2);
        Assert.Equal(-113.128549, Value(Table(doc, "Residual Diagnostics"), "Log-Likelihood", "Value"), 3);
    }

    [Fact]
    public void Arima_ima_with_order_subcommands()
    {
        var doc = Run("ARIMA s /D=1 /Q=1.", Seasonal());
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(0.778076, Pe(pe, "Non-Seasonal Lags", "MA1", "Estimates"), 3);
        Assert.Equal(0.288455, Pe(pe, "Constant", "Constant", "Estimates"), 3);
        Assert.Equal(-123.67325, Value(Table(doc, "Residual Diagnostics"), "Log-Likelihood", "Value"), 3);
    }

    [Fact]
    public void Arima_regression_with_ar1_errors_and_areg_ml_agree()
    {
        var doc = Run("ARIMA y2 WITH x /MODEL=(1,0,0).", Data());
        var pe = Table(doc, "Parameter Estimates");
        Assert.Equal(0.27006, Pe(pe, "Non-Seasonal Lags", "AR1", "Estimates"), 3);
        Assert.Equal(1.934614, Pe(pe, "Regression Coefficients", "x", "Estimates"), 3);
        Near(10.141507, Pe(pe, "Constant", "Constant", "Estimates"), 1e-3);
        Assert.Equal(0.079991, Pe(pe, "Regression Coefficients", "x", "Std Error"), 2);
        Assert.Equal(-75.399457, Value(Table(doc, "Residual Diagnostics"), "Log-Likelihood", "Value"), 3);

        var ml = Table(Run("AREG y2 WITH x /METHOD=ML.", Data()), "Parameter Estimates");
        Assert.Equal(0.27006, Pe(ml, "Non-Seasonal Lags", "AR1", "Estimates"), 3);
    }

    [Fact]
    public void Areg_prais_winsten_and_cochrane_orcutt()
    {
        var pw = Table(Run("AREG y2 WITH x /METHOD=PW.", Data()), "Regression Coefficients");
        Assert.Equal(0.26654106297027025, Value(pw, "Rho (AR1)", "B"), 6);
        Assert.Equal(1.93456757, Value(pw, "x", "B"), 6);
        Assert.Equal(10.14149904, Value(pw, "(Constant)", "B"), 6);
        Assert.Equal(0.08173948, Value(pw, "x", "Std. Error"), 6);
        var co = Run("AREG y2 WITH x /METHOD=CO.", Data());
        var cc = Table(co, "Regression Coefficients");
        Assert.Equal(0.26833282377199796, Value(cc, "Rho (AR1)", "B"), 6);
        Assert.Equal(1.9603823, Value(cc, "x", "B"), 6);
        Assert.Equal(0.28877265, Value(cc, "(Constant)", "Std. Error"), 6);
        Assert.Equal(41.96118711104372, Value(Table(co, "ANOVA"), "Residual", "Sum of Squares"), 6);
    }

    [Fact]
    public void Exsmooth_holt_matches_statsmodels()
    {
        var ds = Data();
        var doc = Run("PREDICT THRU 63.\nEXSMOOTH y2 /MODEL=HOLT /ALPHA=0.3 /GAMMA=0.2.", ds);
        var st = Table(doc, "Initial Smoothing State: y2");
        Assert.Equal(9.81339322033899, Value(st, "Level", "Value"), 6);
        Assert.Equal(0.19107235343150863, Value(st, "Trend", "Value"), 6);
        Assert.Equal(136.25190479926118, Value(Table(doc, "Smoothing Parameters: y2"), "Sums of Squared Errors", "Value"), 6);
        var fit = ds.GetNumeric(ds.Find("FIT_1")!);
        Assert.Equal(21.97905265, fit[60], 6);
        Assert.Equal(22.59932646, fit[62], 6);
    }

    [Fact]
    public void Exsmooth_grid_picks_smallest_sse()
    {
        var doc = Run("EXSMOOTH y /MODEL=NN /ALPHA=GRID(0,1,0.1).", Data());
        var sp = Table(doc, "Smoothing Parameters: y");
        Assert.Equal(0, Value(sp, "Alpha (Level)", "Value"), 6);
        Assert.Equal(47.59080433333333, Value(sp, "Sums of Squared Errors", "Value"), 6);
        Assert.NotNull(Table(doc, "Smallest Sums of Squared Errors: y"));
    }

    [Fact]
    public void Exsmooth_additive_winters_with_known_factors_and_dates()
    {
        var ds = Seasonal();
        var doc = Run("DATE YEAR 2010 QUARTER 1.\nPREDICT THRU YEAR 2022 QUARTER 2.\nEXSMOOTH s /MODEL=LA /ALPHA=0.4 /GAMMA=0.1 /DELTA=0.3 /SEASFACT=(2.5,-1,-3.5,2).", ds);
        Assert.Equal(83.0227175781189, Value(Table(doc, "Smoothing Parameters: s"), "Sums of Squared Errors", "Value"), 6);
        Assert.Equal(50, ds.CaseCount);
        var fit = ds.GetNumeric(ds.Find("FIT_1")!);
        Assert.Equal(64.09959941165663, fit[48], 6);
        Assert.Equal(60.41435074185127, fit[49], 6);
        Assert.Equal(2022, ds.GetNumeric(ds.Find("YEAR_")!)[49]);
        Assert.Equal(2, ds.GetNumeric(ds.Find("QUARTER_")!)[49]);
        Assert.Equal("Q2 2022", ds.FormatValue(49, ds.IndexOf("DATE_")).Trim());
    }

    [Fact]
    public void Fit_reports_error_statistics_of_the_last_model()
    {
        var ds = Data();
        var doc = Run("EXSMOOTH y /MODEL=NN /ALPHA=0.5.\nFIT /OBS=y.", ds);
        var t = Table(doc, "Error Statistics");
        var err = ds.GetNumeric(ds.Find("ERR_1")!);
        double sse = Enumerable.Range(0, 60).Sum(i => err[i] * err[i]);
        Assert.Equal(sse, Value(t, "Sum of Squared Errors", "ERR_1"), 6);
        Assert.Equal(Math.Sqrt(sse / 60), Value(t, "Root Mean Squared Error", "ERR_1"), 6);
        Assert.Equal(Enumerable.Range(0, 60).Average(i => Math.Abs(100 * err[i] / Y[i])), Value(t, "Mean Absolute Percent Error", "ERR_1"), 6);
    }

    [Fact]
    public void Tset_newvar_none_saves_nothing()
    {
        var ds = Data();
        Run("TSET NEWVAR=NONE.\nARIMA y /MODEL=(1,0,0).", ds);
        Assert.Null(ds.Find("FIT_1"));
    }
}

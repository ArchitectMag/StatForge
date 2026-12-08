using StatForge.App.Shell;
using static StatForge.App.Dialogs.Syn;

namespace StatForge.App.Dialogs;

public static partial class DialogDefinitions
{
    /// <summary>Analyze > Forecasting: Exponential Smoothing (EXSMOOTH), ARIMA and Autoregression (AREG).</summary>
    private static IEnumerable<DialogDef> ForecastDialogs()
    {
        static string? Predict(Values v) =>
            int.TryParse(v.S("thru").Trim(), out int n) && n > 0 ? $"PREDICT THRU {n}." : null;
        static string? ValidateThru(Values v) =>
            v.S("thru").Trim().Length == 0 || (int.TryParse(v.S("thru").Trim(), out int n) && n > 0) ? null
                : Loc.T("Forecast through must be a case number.", "Tahmin sonu bir vaka numarası olmalıdır.");
        var thru = new Field("thru", "Forecast through case (blank: end of data)", "Tahmin edilecek son vaka (boş: veri sonu)", "", Width: 80);

        // ================= Analyze > Forecasting > Exponential Smoothing =================
        yield return new DialogDef(Cmd.AnalyzeExsmooth, "Exponential Smoothing", "Üstel Düzeltme",
        [
            new VarBox("vars", "Variables", "Değişkenler", NumericOnly: true, Min: 1),
            new Radio("trend", "Trend Component", "Eğilim Bileşeni",
                [new("N", "None", "Yok"), new("L", "Linear (Holt)", "Doğrusal (Holt)"), new("E", "Exponential", "Üstel"), new("D", "Damped", "Sönümlü")], "N"),
            new Radio("season", "Seasonal Component", "Mevsimsel Bileşen",
                [new("N", "None", "Yok"), new("A", "Additive", "Toplamsal"), new("M", "Multiplicative", "Çarpımsal")], "N"),
            new Field("period", "Periodicity (seasonal models)", "Periyot (mevsimsel modeller)", "12", Width: 60),
            new Check("grid", "Grid search for the parameters", "Parametreler için ızgara araması", true),
            new Group("Parameter values (without grid search)", "Parametre değerleri (ızgara araması yoksa)",
            [
                new Field("alpha", "Alpha", "Alfa", "0.1", Width: 60),
                new Field("gamma", "Gamma", "Gama", "0.1", Width: 60),
                new Field("delta", "Delta", "Delta", "0.1", Width: 60),
                new Field("phi", "Phi", "Fi", "0.1", Width: 60),
            ], Horizontal: true),
            thru,
        ], v =>
        {
            char trend = v.S("trend") is { Length: > 0 } t ? t[0] : 'N', season = v.S("season") is { Length: > 0 } s ? s[0] : 'N';
            bool grid = v.B("grid");
            string P(string id, string gridText) => grid ? $"{id.ToUpperInvariant()}=GRID{gridText}" : $"{id.ToUpperInvariant()}={Num(v.S(id), "0.1")}";
            return Join(Predict(v),
                $"EXSMOOTH /VARIABLES={v.VarText("vars")}",
                Sub($"MODEL={trend}{season}"),
                If(season != 'N', Sub($"PERIOD={Num(v.S("period"), "12")}")),
                Sub(P("alpha", "(0,1,0.1)")),
                If(trend != 'N', Sub(P("gamma", "(0,1,0.2)"))),
                If(season != 'N', Sub(P("delta", "(0,1,0.2)"))),
                If(trend == 'D', Sub(grid ? "PHI=GRID(0.1,0.9,0.2)" : $"PHI={Num(v.S("phi"), "0.1")}")),
                Sub("INITIAL=CALCULATE"));
        })
        {
            Validate = v =>
            {
                if (v.S("season") != "N" && !(int.TryParse(v.S("period"), out int pe) && pe >= 2))
                    return Loc.T("A seasonal model needs a periodicity of at least 2.", "Mevsimsel model en az 2 olan bir periyot gerektirir.");
                if (!v.B("grid") && v.S("trend") == "D" && !(double.TryParse(v.S("phi").Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double phi) && phi > 0 && phi < 1))
                    return Loc.T("Phi must be between 0 and 1.", "Fi 0 ile 1 arasında olmalıdır.");
                return ValidateThru(v);
            },
        };

        // ================= Analyze > Forecasting > ARIMA =================
        yield return new DialogDef(Cmd.AnalyzeArima, "ARIMA", "ARIMA",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("indep", "Independent(s)", "Bağımsız(lar)", NumericOnly: true),
            new Group("Nonseasonal", "Mevsimsel olmayan",
            [
                new Field("p", "Autoregressive p", "Otoregresif p", "1", Width: 40),
                new Field("d", "Difference d", "Fark d", "0", Width: 40),
                new Field("q", "Moving average q", "Hareketli ortalama q", "0", Width: 40),
            ], Horizontal: true),
            new Group("Seasonal", "Mevsimsel",
            [
                new Field("sp", "sp", "sp", "0", Width: 40),
                new Field("sd", "sd", "sd", "0", Width: 40),
                new Field("sq", "sq", "sq", "0", Width: 40),
                new Field("period", "Period", "Periyot", "12", Width: 40),
            ], Horizontal: true),
            new Radio("transform", "Transform", "Dönüştürme", [new("NONE", "None", "Yok"), new("LN", "Natural log", "Doğal logaritma")], "NONE"),
            new Check("constant", "Include constant in model", "Modele sabit ekle", true),
            new Field("cin", "Confidence intervals (%)", "Güven aralıkları (%)", "95", Width: 50),
            thru,
        ], v =>
        {
            string N(string id) => int.TryParse(v.S(id).Trim(), out int k) && k >= 0 ? k.ToString() : "0";
            bool seasonal = N("sp") != "0" || N("sd") != "0" || N("sq") != "0";
            string model = $"({N("p")},{N("d")},{N("q")})" + (seasonal ? $"({N("sp")},{N("sd")},{N("sq")}) {N("period")}" : "");
            string with = v.Vars("indep").Count > 0 ? $" WITH {v.VarText("indep")}" : "";
            return Join(Predict(v),
                $"ARIMA {v.VarText("dep")}{with}",
                Sub($"MODEL={model} {(v.B("constant") ? "CONSTANT" : "NOCONSTANT")}{(v.S("transform") == "LN" ? " LN" : "")}"),
                Sub("MXITER=100"),
                Sub($"CINPCT={Percent(v.S("cin"))}"));
        })
        {
            Validate = v =>
            {
                foreach (var id in new[] { "p", "d", "q", "sp", "sd", "sq" })
                    if (v.S(id).Trim().Length > 0 && !(int.TryParse(v.S(id).Trim(), out int k) && k >= 0 && k <= 13))
                        return Loc.T("Model orders must be integers between 0 and 13.", "Model dereceleri 0 ile 13 arasında tamsayı olmalıdır.");
                bool seasonal = new[] { "sp", "sd", "sq" }.Any(id => int.TryParse(v.S(id).Trim(), out int k) && k > 0);
                if (seasonal && !(int.TryParse(v.S("period"), out int pe) && pe >= 2))
                    return Loc.T("The seasonal part needs a period of at least 2.", "Mevsimsel kısım en az 2 olan bir periyot gerektirir.");
                return ValidateThru(v);
            },
        };

        // ================= Analyze > Forecasting > Autoregression =================
        yield return new DialogDef(Cmd.AnalyzeAreg, "Autoregression", "Otoregresyon",
        [
            new VarBox("dep", "Dependent", "Bağımlı", Multi: false, NumericOnly: true, Min: 1),
            new VarBox("indep", "Independent(s)", "Bağımsız(lar)", NumericOnly: true, Min: 1),
            new Radio("method", "Method", "Yöntem",
                [new("PW", "Prais-Winsten", "Prais-Winsten"), new("CO", "Cochrane-Orcutt", "Cochrane-Orcutt"), new("ML", "Exact maximum likelihood", "Tam en çok olabilirlik")], "PW"),
            new Check("constant", "Include constant in model", "Modele sabit ekle", true),
            new Field("cin", "Confidence intervals (%)", "Güven aralıkları (%)", "95", Width: 50),
            thru,
        ], v => Join(Predict(v),
            $"AREG {v.VarText("dep")} WITH {v.VarText("indep")}",
            Sub($"METHOD={v.S("method")}"),
            Sub(v.B("constant") ? "CONSTANT" : "NOCONSTANT"),
            Sub("RHO=0"),
            Sub("MXITER=10"),
            Sub($"CIN={Percent(v.S("cin"))}")))
        {
            Validate = ValidateThru,
        };
    }
}

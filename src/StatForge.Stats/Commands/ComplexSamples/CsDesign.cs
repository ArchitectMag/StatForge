using System.Globalization;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Stats.Syntax;
using M = System.Math;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// An analysis design bound to the active dataset: the cases with valid design information, their weights, and per stage the
/// stratum and sampling-unit of each case. Variances are estimated by Taylor linearization: the caller supplies, per case, the
/// weighted linearized values z = w·u of one or more estimates, and <see cref="Covariance"/> returns their design covariance
/// (with-replacement formula per stratum, the finite population correction for EQUAL_WOR stages, and the later-stage terms of a
/// multistage EQUAL_WOR design scaled by the inclusion probability of the containing unit).
/// </summary>
internal sealed class CsDesign
{
    private sealed class Stage
    {
        public string Estimator = "wr";
        public int[] Stratum = [];   // per design row, unique across the whole design
        public int[] Unit = [];      // per design row, unique across the whole design
        public double[] Fpc = [];    // per design row: sampling fraction of its unit at this stage (0 for WR)
    }

    public Session S { get; }
    public string Proc { get; }
    /// <summary>Dataset rows that enter the analysis (valid design information, positive weight).</summary>
    public int[] Rows { get; }
    public double[] W { get; }
    public int Df { get; }
    public int StrataCount { get; }
    public int PsuCount { get; }
    public bool SrsWor { get; }
    public CsPlan Plan { get; }
    public List<Variable> DesignVars { get; } = [];
    public int ExcludedDesign { get; }

    private readonly List<Stage> _stages = [];

    public CsDesign(Session s, CsPlan plan, string proc, bool includeUserMissing)
    {
        S = s;
        Proc = proc;
        Plan = plan;
        var ds = s.Dataset;
        if (plan.AnalysisStages.Count == 0) throw new SyntaxException($"{proc}: the plan file has no analysis design.");
        SrsWor = plan.SrsEstimator != "wr";
        Variable Need(string name, string role) => ds.Find(name) ?? throw new SyntaxException($"{proc}: the {role} variable {name} named in the plan does not exist in the active dataset.");
        var weight = Need(plan.AnalysisWeight, "sample weight");
        if (!weight.IsNumeric) throw new SyntaxException($"{proc}: the sample weight {weight.Name} must be numeric.");
        DesignVars.Add(weight);

        // Stages beyond the first WR stage are ignored, as are stages after a UNEQUAL_WOR stage without joint probabilities.
        var stages = new List<AnalysisStage>();
        foreach (var st in plan.AnalysisStages)
        {
            stages.Add(st);
            if (st.Estimator == "unequal_wor")
                throw new SyntaxException($"{proc}: UNEQUAL_WOR estimation needs first-stage joint inclusion probabilities, which are not supported yet. Create the plan with /METHOD ESTIMATION=WR, or an analysis plan with /ESTIMATOR TYPE=WR.");
            if (st.Estimator != "equal_wor") break;
        }
        var strataVars = stages.Select(st => st.Strata.Select(n => Need(n, "stratification")).ToList()).ToList();
        var clusterVars = stages.Select(st => st.Clusters.Select(n => Need(n, "cluster")).ToList()).ToList();
        for (int k = 0; k < stages.Count - 1; k++)
            if (clusterVars[k].Count == 0 && stages[k].Estimator == "equal_wor")
                throw new SyntaxException($"{proc}: stage {k + 1} of the plan has no cluster variable, which is required for all but the last stage.");
        var fpcVars = new List<Variable?>();
        foreach (var st in stages)
        {
            var spec = st.IncProb ?? st.PopSize;
            Variable? fv = spec?.Variable is { } n ? Need(n, st.IncProb != null ? "inclusion probability" : "population size") : null;
            fpcVars.Add(fv);
            if (st.Estimator == "equal_wor" && spec == null) throw new SyntaxException($"{proc}: stage {st.Number} uses EQUAL_WOR estimation but the plan gives neither population sizes nor inclusion probabilities.");
            if (spec?.IsMatrix == true) foreach (var mv in spec.MatrixVars) DesignVars.Add(Need(mv, "matrix"));
        }
        foreach (var l in strataVars.Concat(clusterVars)) DesignVars.AddRange(l);
        foreach (var fv in fpcVars) if (fv != null) DesignVars.Add(fv);

        // Valid cases: selected (filter), valid design variables, positive weight. WEIGHT and SPLIT FILE are ignored.
        var rows = new List<int>();
        int excluded = 0;
        var wcol = ds.GetNumeric(weight);
        for (int r = 0; r < ds.CaseCount; r++)
        {
            if (!s.IsSelected(r)) continue;
            bool ok = !double.IsNaN(wcol[r]) && wcol[r] > 0 && !weight.Missing.IsUserMissing(wcol[r]);
            foreach (var v in DesignVars.Skip(1))
                if (!ok) break;
                else if (Invalid(v, r)) ok = false;
            if (ok) rows.Add(r); else excluded++;
        }
        ExcludedDesign = excluded;
        Rows = rows.ToArray();
        W = Rows.Select(r => wcol[r]).ToArray();
        if (Rows.Length == 0) throw new SyntaxException($"{proc}: no cases have valid values for all design variables.");

        bool Invalid(Variable v, int r)
        {
            if (v.IsNumeric)
            {
                double d = ds.GetNumeric(v)[r];
                return double.IsNaN(d) || (!includeUserMissing && v.Missing.IsUserMissing(d));
            }
            return !includeUserMissing && v.Missing.IsUserMissing(ds.GetString(v)[r]);
        }

        // Stage structure: strata nest within the units of the previous stage.
        var prevUnit = new string[Rows.Length];
        Array.Fill(prevUnit, "");
        for (int k = 0; k < stages.Count; k++)
        {
            var st = new Stage { Estimator = stages[k].Estimator };
            var strataKey = new string[Rows.Length];
            var unitKey = new string[Rows.Length];
            for (int i = 0; i < Rows.Length; i++)
            {
                int r = Rows[i];
                strataKey[i] = prevUnit[i] + "|" + string.Join("\u0001", strataVars[k].Select(v => s.StringValue(v, r)));
                unitKey[i] = clusterVars[k].Count == 0 ? strataKey[i] + "#" + i.ToString(CultureInfo.InvariantCulture)
                    : strataKey[i] + "#" + string.Join("\u0001", clusterVars[k].Select(v => s.StringValue(v, r)));
            }
            st.Stratum = Ids(strataKey);
            st.Unit = Ids(unitKey);
            st.Fpc = new double[Rows.Length];
            if (st.Estimator == "equal_wor")
            {
                // Number of sampled units per stratum (for population sizes).
                var nUnits = new Dictionary<int, int>();
                foreach (var g in Enumerable.Range(0, Rows.Length).GroupBy(i => st.Stratum[i])) nUnits[g.Key] = g.Select(i => st.Unit[i]).Distinct().Count();
                var spec = stages[k].IncProb ?? stages[k].PopSize!;
                bool isProb = stages[k].IncProb != null;
                for (int i = 0; i < Rows.Length; i++)
                {
                    double val = spec.Single ?? (fpcVars[k] is { } fv ? ds.GetNumeric(fv)[Rows[i]] : MatrixValue(spec, Rows[i]));
                    if (double.IsNaN(val)) throw new SyntaxException($"{proc}: stage {k + 1}: no {(isProb ? "inclusion probability" : "population size")} is given for some strata.");
                    double f = isProb ? val : nUnits[st.Stratum[i]] / val;
                    if (!(f > 0 && f <= 1 + 1e-12)) throw new SyntaxException($"{proc}: stage {k + 1}: {(isProb ? "inclusion probabilities must be in (0, 1]" : "population sizes must be at least the number of sampled units")}.");
                    st.Fpc[i] = M.Min(f, 1);
                }
            }
            _stages.Add(st);
            prevUnit = unitKey;
        }
        StrataCount = _stages[0].Stratum.Distinct().Count();
        PsuCount = _stages[0].Unit.Distinct().Count();
        Df = M.Max(PsuCount - StrataCount, 1);
    }

    private double MatrixValue(CsValue spec, int row)
    {
        var ds = S.Dataset;
        var vars = spec.MatrixVars.Select(n => ds.Find(n)!).ToList();
        double result = double.NaN;
        foreach (var (cats, value) in spec.Matrix)
        {
            bool match = true;
            for (int j = 0; j < vars.Count && match; j++) match = CsUtil.SameValue(S, vars[j], row, cats[j]);
            if (match) result = value; // the last matching specification wins
        }
        return result;
    }

    private static int[] Ids(string[] keys)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = new int[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            if (!map.TryGetValue(keys[i], out int id)) map[keys[i]] = id = map.Count;
            ids[i] = id;
        }
        return ids;
    }

    /// <summary>Design covariance matrix of estimates whose weighted linearized values (per design row) are the columns of <paramref name="z"/>.</summary>
    public Matrix<double> Covariance(IReadOnlyList<double[]> z)
    {
        int p = z.Count;
        var v = Matrix<double>.Build.Dense(p, p);
        Accumulate(v, z, Enumerable.Range(0, Rows.Length).ToArray(), 0, 1.0);
        return v;
    }

    public double Variance(double[] z) => Covariance([z])[0, 0];

    private void Accumulate(Matrix<double> v, IReadOnlyList<double[]> z, int[] idx, int k, double scale)
    {
        var st = _stages[k];
        int p = z.Count;
        foreach (var stratum in idx.GroupBy(i => st.Stratum[i]))
        {
            var units = stratum.GroupBy(i => st.Unit[i]).ToList();
            int n = units.Count;
            double f = st.Fpc[stratum.First()];
            if (n > 1)
            {
                var totals = units.Select(u => { var t = new double[p]; foreach (int i in u) for (int a = 0; a < p; a++) t[a] += z[a][i]; return t; }).ToList();
                var mean = new double[p];
                foreach (var t in totals) for (int a = 0; a < p; a++) mean[a] += t[a] / n;
                double c = scale * (1 - f) * n / (n - 1.0);
                foreach (var t in totals)
                    for (int a = 0; a < p; a++)
                    {
                        double da = t[a] - mean[a];
                        if (da == 0) continue;
                        for (int b = 0; b < p; b++) v[a, b] += c * da * (t[b] - mean[b]);
                    }
            }
            if (st.Estimator == "equal_wor" && k + 1 < _stages.Count)
                foreach (var u in units) Accumulate(v, z, u.ToArray(), k + 1, scale * st.Fpc[u.First()]);
        }
    }

    /// <summary>Design-based t quantile for a two-sided interval at <paramref name="level"/> percent.</summary>
    public double TQuantile(double level) => MathNet.Numerics.Distributions.StudentT.InvCDF(0, 1, Df, 0.5 + level / 200);

    public double TwoSidedP(double t) => 2 * (1 - MathNet.Numerics.Distributions.StudentT.CDF(0, 1, Df, M.Abs(t)));
}

internal static class CsUtil
{
    /// <summary>True when the case's value of <paramref name="v"/> equals a category written in syntax or a plan file.</summary>
    public static bool SameValue(Session s, Variable v, int row, string cat)
    {
        if (v.IsString) return string.Equals(s.Dataset.GetString(v)[row].TrimEnd(), cat.TrimEnd(), StringComparison.Ordinal);
        return double.TryParse(cat, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && s.Dataset.GetNumeric(v)[row] == d;
    }

    /// <summary>The file named by FILE= (or OUTFILE=) in a subcommand: a quoted path or a file handle.</summary>
    public static string? FileArg(Subcommand? sub, string key = "FILE")
    {
        var v = KeyValues.Get(sub, key);
        if (v is not { Count: > 0 }) return null;
        return v[0].Text;
    }

    public static CsPlan LoadPlan(Session s, Command c, string proc)
    {
        var path = FileArg(c.Sub("PLAN")) ?? throw new SyntaxException($"{proc}: /PLAN FILE='file' is required.");
        return CsPlan.Load(s.ResolvePath(path));
    }
}

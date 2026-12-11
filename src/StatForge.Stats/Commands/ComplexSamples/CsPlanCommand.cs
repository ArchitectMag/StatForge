using System.Globalization;
using StatForge.Core.Output;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>CSPLAN SAMPLE / ANALYSIS / VIEW: writes or displays a complex samples plan file.</summary>
internal static class CsPlanCommand
{
    private const string Proc = "CSPLAN";

    private static readonly string[] SampleMethods =
        ["SIMPLE_WOR", "SIMPLE_WR", "SIMPLE_SYSTEMATIC", "SIMPLE_CHROMY", "PPS_WOR", "PPS_WR", "PPS_SYSTEMATIC", "PPS_BREWER", "PPS_MURTHY", "PPS_SAMPFORD", "PPS_CHROMY"];

    public static void Run(Session s, Command c, OutputProcedure p)
    {
        string mode = c.Name.StartsWith("CSPLAN ", StringComparison.Ordinal) ? c.Name[7..] : c.Main.Tokens.FirstOrDefault().Text?.ToUpperInvariant() ?? "";
        if (mode is not ("SAMPLE" or "ANALYSIS" or "VIEW")) throw new SyntaxException($"{Proc}: specify SAMPLE, ANALYSIS or VIEW after CSPLAN.");
        var planSub = c.Sub("PLAN") ?? throw new SyntaxException($"{Proc}: the PLAN subcommand is required.");
        string file = CsUtil.FileArg(planSub) ?? CsUtil.FileArg(planSub, "OUTFILE") ?? throw new SyntaxException($"{Proc}: /PLAN FILE='file' is required.");
        string path = s.ResolvePath(file);
        bool printPlan = c.Sub("PRINT") is not { } pr || pr.Has("PLAN") || !pr.Has("MATRIX");
        bool printMatrix = c.Sub("PRINT")?.Has("MATRIX") == true;
        foreach (var g in new[] { "PLAN", "PLANVARS", "PRINT", "SRSESTIMATOR" })
            if (c.Subs(g).Count() > 1) throw new SyntaxException($"{Proc}: the {g} subcommand may be specified only once.");

        CsPlan plan;
        if (mode == "VIEW")
        {
            foreach (var sub in c.Subcommands)
                if (!sub.Name.Equals("PLAN", StringComparison.OrdinalIgnoreCase) && !sub.Name.Equals("PRINT", StringComparison.OrdinalIgnoreCase))
                    throw new SyntaxException($"{Proc} VIEW: only the PLAN and PRINT subcommands are allowed.");
            plan = CsPlan.Load(path);
        }
        else
        {
            if (s.IsWeighted || s.Split != SplitMode.None) p.Warn($"{Proc}: WEIGHT and SPLIT FILE settings are ignored.");
            plan = mode == "SAMPLE" ? BuildSample(c, p) : BuildAnalysis(c, p);
            plan.Save(path);
        }
        if (printPlan) Summaries(p, plan, path, printMatrix);
    }

    // ================================================================ parsing

    private static List<string> Names(List<Token>? toks) =>
        toks?.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text).ToList() ?? [];

    private static string? Name(Subcommand sub, string key) => KeyValues.Get(sub, key) is { Count: > 0 } v && v[0].Kind == TokenKind.Identifier ? v[0].Text : null;

    /// <summary>VALUE=x | VARIABLE=v | MATRIX=vars; cats value; … (stops at another KEY=).</summary>
    private static CsValue ParseValue(Subcommand sub, bool integer, bool probability)
    {
        var t = sub.Tokens;
        int i = t.FindIndex(x => (x.Is("VALUE") || x.Is("VARIABLE") || x.Is("MATRIX")));
        if (i < 0 || i + 1 >= t.Count || !t[i + 1].IsPunct("=")) throw new SyntaxException($"{Proc}: /{sub.Name} needs VALUE=, VARIABLE= or MATRIX=.");
        string kind = t[i].Text.ToUpperInvariant();
        int j = i + 2;
        if (kind == "VALUE")
        {
            if (j >= t.Count || t[j].Kind != TokenKind.Number) throw new SyntaxException($"{Proc}: /{sub.Name} VALUE= needs a number.");
            Check(t[j].Number);
            return new CsValue { Single = t[j].Number };
        }
        if (kind == "VARIABLE")
        {
            if (j >= t.Count || t[j].Kind != TokenKind.Identifier) throw new SyntaxException($"{Proc}: /{sub.Name} VARIABLE= needs a variable name.");
            return new CsValue { Variable = t[j].Text };
        }
        var vars = new List<string>();
        while (j < t.Count && !t[j].IsPunct(";")) { if (t[j].Kind == TokenKind.Identifier) vars.Add(t[j].Text); j++; }
        if (vars.Count == 0) throw new SyntaxException($"{Proc}: /{sub.Name} MATRIX= needs one or more variables followed by a semicolon.");
        var rows = new List<(string[], double)>();
        var cur = new List<Token>();
        for (j++; j <= t.Count; j++)
        {
            bool stop = j == t.Count || t[j].IsPunct(";") || (t[j].Kind == TokenKind.Identifier && j + 1 < t.Count && t[j + 1].IsPunct("="));
            if (!stop) { cur.Add(t[j]); continue; }
            if (cur.Count > 0)
            {
                if (cur.Count != vars.Count + 1 || cur[^1].Kind != TokenKind.Number)
                    throw new SyntaxException($"{Proc}: each /{sub.Name} MATRIX specification needs one category per variable followed by a value.");
                Check(cur[^1].Number);
                rows.Add((cur.Take(vars.Count).Select(x => x.Kind == TokenKind.Number ? x.Number.ToString("R", CultureInfo.InvariantCulture) : x.Text).ToArray(), cur[^1].Number));
                cur = [];
            }
            if (j < t.Count && !t[j].IsPunct(";")) break;
        }
        if (rows.Count == 0) throw new SyntaxException($"{Proc}: /{sub.Name} MATRIX= needs at least one specification.");
        return new CsValue { MatrixVars = vars, Matrix = rows };

        void Check(double v)
        {
            if (!(v > 0)) throw new SyntaxException($"{Proc}: /{sub.Name} values must be positive.");
            if (integer && v != System.Math.Floor(v)) throw new SyntaxException($"{Proc}: /{sub.Name} values must be integers.");
            if (probability && v > 1) throw new SyntaxException($"{Proc}: /{sub.Name} values must not exceed 1.");
        }
    }

    private static List<(Subcommand Design, List<Subcommand> Local)> Blocks(Command c, string[] local, string[] forbidden)
    {
        var blocks = new List<(Subcommand, List<Subcommand>)>();
        foreach (var sub in c.Subcommands)
        {
            string n = sub.Name.ToUpperInvariant();
            if (n == "DESIGN") { blocks.Add((sub, [])); continue; }
            if (n is "PLAN" or "PLANVARS" or "PRINT" or "SRSESTIMATOR") continue;
            if (forbidden.Contains(n)) throw new SyntaxException($"{Proc}: /{n} is not allowed in this kind of plan.");
            if (!local.Contains(n)) throw new SyntaxException($"{Proc}: unrecognized subcommand /{n}.");
            if (blocks.Count == 0) throw new SyntaxException($"{Proc}: /{n} must follow a DESIGN subcommand.");
            if (blocks[^1].Item2.Any(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) throw new SyntaxException($"{Proc}: /{n} appears more than once in design block {blocks.Count}.");
            blocks[^1].Item2.Add(sub);
        }
        if (blocks.Count == 0) throw new SyntaxException($"{Proc}: a DESIGN subcommand is required.");
        if (blocks.Count > 3) throw new SyntaxException($"{Proc}: at most three design blocks (stages) can be specified.");
        return blocks;
    }

    private static Subcommand? Local(List<Subcommand> l, string name) => l.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static CsPlan BuildSample(Command c, OutputProcedure p)
    {
        var plan = new CsPlan();
        if (c.Sub("PLANVARS") is { } pv)
        {
            if (Name(pv, "ANALYSISWEIGHT") != null) throw new SyntaxException($"{Proc} SAMPLE: ANALYSISWEIGHT is used only in analysis plans.");
            plan.SampleWeight = Name(pv, "SAMPLEWEIGHT") ?? plan.SampleWeight;
            plan.PreviousWeight = Name(pv, "PREVIOUSWEIGHT");
        }
        if (c.HasSub("SRSESTIMATOR")) throw new SyntaxException($"{Proc} SAMPLE: SRSESTIMATOR is used only in analysis plans.");
        var blocks = Blocks(c, ["METHOD", "MOS", "SIZE", "RATE", "STAGEVARS"], ["ESTIMATOR", "POPSIZE", "INCLPROB"]);
        for (int k = 0; k < blocks.Count; k++)
        {
            var (design, local) = blocks[k];
            int stage = k + 1;
            bool last = k == blocks.Count - 1;
            var st = new SampleStage
            {
                Number = stage,
                Label = KeyValues.Get(design, "STAGELABEL") is { Count: > 0 } lb ? lb[0].Text : null,
                Strata = Names(KeyValues.Get(design, "STRATA")),
                Clusters = Names(KeyValues.Get(design, "CLUSTER")),
                IncProbVar = $"InclusionProbability_{stage}_",
                CumWeightVar = $"SampleWeightCumulative_{stage}_",
            };
            var method = Local(local, "METHOD") ?? throw new SyntaxException($"{Proc}: design block {stage} needs a METHOD subcommand.");
            string type = KeyValues.Word(method, "TYPE");
            if (!SampleMethods.Contains(type)) throw new SyntaxException($"{Proc}: METHOD TYPE={type} is not recognized.");
            st.Method = type.ToLowerInvariant();
            string est = KeyValues.Word(method, "ESTIMATION");
            if (est == "WR")
            {
                if (stage != 1) throw new SyntaxException($"{Proc}: ESTIMATION=WR is available only in the first stage.");
                plan.WrEstimation = true;
            }
            else if (est is not ("" or "DEFAULT")) throw new SyntaxException($"{Proc}: ESTIMATION={est} is not recognized.");
            if (st.IsPps && stage != 1) throw new SyntaxException($"{Proc}: PPS methods are available only in stage 1.");
            if (st.IsWr && !last) throw new SyntaxException($"{Proc}: with-replacement methods are available only in the final stage.");
            if (!last && st.Clusters.Count == 0) throw new SyntaxException($"{Proc}: CLUSTER is required for nonfinal stages.");
            if (st.Method is "pps_wor" or "pps_brewer" or "pps_murthy" or "pps_sampford" && st.Clusters.Count == 0)
                throw new SyntaxException($"{Proc}: CLUSTER is required for {type}.");
            if (Local(local, "MOS") is { } mos)
            {
                if (stage != 1) throw new SyntaxException($"{Proc}: MOS can be specified in stage 1 only.");
                if (!st.IsPps) p.Warn($"{Proc}: MOS is used only by PPS methods and was ignored.");
                else
                {
                    st.HasMos = true;
                    if (KeyValues.Word(mos, "SOURCE") == "FROMDATA")
                    {
                        if (st.Clusters.Count == 0) throw new SyntaxException($"{Proc}: MOS SOURCE=FROMDATA requires a CLUSTER variable.");
                        st.MosFromData = true;
                    }
                    else st.MosVariable = Name(mos, "VARIABLE") ?? throw new SyntaxException($"{Proc}: MOS needs VARIABLE=varname or SOURCE=FROMDATA.");
                    st.MosMin = KeyValues.Number(mos, "MIN");
                    st.MosMax = KeyValues.Number(mos, "MAX");
                    if (st.MosMin is <= 0 || st.MosMax is <= 0) throw new SyntaxException($"{Proc}: MOS MIN and MAX must be positive.");
                    if (st.MosMin > st.MosMax) throw new SyntaxException($"{Proc}: MOS MIN must not exceed MAX.");
                }
            }
            else if (st.IsPps) throw new SyntaxException($"{Proc}: the MOS subcommand is required for PPS methods.");
            var size = Local(local, "SIZE");
            var rate = Local(local, "RATE");
            bool fixedTwo = st.Method is "pps_brewer" or "pps_murthy";
            if (fixedTwo)
            {
                if (size != null || rate != null) p.Warn($"{Proc}: SIZE and RATE are ignored for {type}, which always selects two units per stratum.");
            }
            else
            {
                if (size != null && rate != null) throw new SyntaxException($"{Proc}: SIZE and RATE cannot both be specified in design block {stage}.");
                if (size == null && rate == null) throw new SyntaxException($"{Proc}: SIZE or RATE must be specified in design block {stage}.");
                if (size != null) st.Size = ParseValue(size, true, false);
                if (rate != null)
                {
                    st.Rate = ParseValue(rate, false, true);
                    st.MinSize = KeyValues.Number(rate, "MINSIZE");
                    st.MaxSize = KeyValues.Number(rate, "MAXSIZE");
                    if (st.MinSize is { } mn && (mn <= 0 || mn != System.Math.Floor(mn)) || st.MaxSize is { } mx && (mx <= 0 || mx != System.Math.Floor(mx)))
                        throw new SyntaxException($"{Proc}: MINSIZE and MAXSIZE must be positive integers.");
                    if (st.MinSize > st.MaxSize) throw new SyntaxException($"{Proc}: MINSIZE must not exceed MAXSIZE.");
                }
            }
            if (Local(local, "STAGEVARS") is { } sv)
            {
                var t = sv.Tokens;
                for (int i = 0; i < t.Count; i++)
                {
                    if (t[i].Kind != TokenKind.Identifier) continue;
                    string key = t[i].Text.ToUpperInvariant();
                    string? custom = i + 3 < t.Count && t[i + 1].IsPunct("(") && t[i + 3].IsPunct(")") ? t[i + 2].Text : null;
                    if (custom != null) i += 3;
                    switch (key)
                    {
                        case "INCLPROB": st.IncProbVar = custom ?? st.IncProbVar; break;
                        case "CUMWEIGHT": st.CumWeightVar = custom ?? st.CumWeightVar; break;
                        case "INDEX":
                            if (!st.IsWr) p.Warn($"{Proc}: INDEX variables are created only for with-replacement sampling; the request for stage {stage} was ignored.");
                            else st.IndexVar = custom ?? $"Index_{stage}_";
                            break;
                        case "POPSIZE": st.PopSizeVar = custom ?? $"PopulationSize_{stage}_"; break;
                        case "SAMPSIZE": st.SampSizeVar = custom ?? $"SampleSize_{stage}_"; break;
                        case "RATE": st.RateVar = custom ?? $"SamplingRate_{stage}_"; break;
                        case "WEIGHT": st.WeightVar = custom ?? $"SampleWeight_{stage}_"; break;
                        default: throw new SyntaxException($"{Proc}: STAGEVARS keyword {t[i].Text} is not recognized.");
                    }
                }
            }
            if (st.IsWr && st.IndexVar == null) st.IndexVar = $"Index_{stage}_";
            plan.SampleStages.Add(st);
        }
        DefaultAnalysis(plan);
        return plan;
    }

    /// <summary>The analysis design implied by a sample design: the estimator follows the selection method.</summary>
    internal static void DefaultAnalysis(CsPlan plan)
    {
        plan.AnalysisStages.Clear();
        foreach (var st in plan.SampleStages)
        {
            string est = st.Method switch
            {
                "simple_wor" => "equal_wor",
                "pps_wor" or "pps_brewer" or "pps_murthy" or "pps_sampford" => "unequal_wor",
                _ => "wr",
            };
            if (st.Number == 1 && plan.WrEstimation) est = "wr";
            plan.AnalysisStages.Add(new AnalysisStage
            {
                Number = st.Number,
                Label = st.Label,
                Estimator = est,
                Strata = [.. st.Strata],
                Clusters = [.. st.Clusters],
                IncProb = est == "equal_wor" ? new CsValue { Variable = st.IncProbVar } : null,
            });
            if (est == "wr") break;
        }
        plan.AnalysisWeight = plan.SampleWeight;
        plan.SrsEstimator = plan.SampleStages[0].IsWr ? "wr" : "wor";
    }

    private static CsPlan BuildAnalysis(Command c, OutputProcedure p)
    {
        var plan = new CsPlan();
        var pv = c.Sub("PLANVARS") ?? throw new SyntaxException($"{Proc} ANALYSIS: /PLANVARS ANALYSISWEIGHT=varname is required.");
        plan.AnalysisWeight = Name(pv, "ANALYSISWEIGHT") ?? throw new SyntaxException($"{Proc} ANALYSIS: /PLANVARS ANALYSISWEIGHT=varname is required.");
        if (c.Sub("SRSESTIMATOR") is { } srs)
        {
            string t = KeyValues.Word(srs, "TYPE");
            plan.SrsEstimator = t switch { "WOR" => "wor", "WR" => "wr", _ => throw new SyntaxException($"{Proc}: SRSESTIMATOR TYPE={t} is not recognized.") };
        }
        var blocks = Blocks(c, ["ESTIMATOR", "POPSIZE", "INCLPROB"], ["METHOD", "MOS", "SIZE", "RATE", "STAGEVARS"]);
        for (int k = 0; k < blocks.Count; k++)
        {
            var (design, local) = blocks[k];
            int stage = k + 1;
            var est = Local(local, "ESTIMATOR") ?? throw new SyntaxException($"{Proc}: design block {stage} needs an ESTIMATOR subcommand.");
            string type = KeyValues.Word(est, "TYPE");
            if (type is not ("EQUAL_WOR" or "UNEQUAL_WOR" or "WR")) throw new SyntaxException($"{Proc}: ESTIMATOR TYPE={type} is not recognized.");
            var st = new AnalysisStage
            {
                Number = stage,
                Label = KeyValues.Get(design, "STAGELABEL") is { Count: > 0 } lb ? lb[0].Text : null,
                Estimator = type.ToLowerInvariant(),
                Strata = Names(KeyValues.Get(design, "STRATA")),
                Clusters = Names(KeyValues.Get(design, "CLUSTER")),
            };
            if (type == "UNEQUAL_WOR")
            {
                if (stage != 1) throw new SyntaxException($"{Proc}: UNEQUAL_WOR can be specified in the first stage only.");
                if (st.Clusters.Count == 0) throw new SyntaxException($"{Proc}: CLUSTER is required for the UNEQUAL_WOR estimator.");
            }
            var pop = Local(local, "POPSIZE");
            var inc = Local(local, "INCLPROB");
            if (pop != null && inc != null) throw new SyntaxException($"{Proc}: POPSIZE and INCLPROB cannot both be specified in design block {stage}.");
            if (type == "EQUAL_WOR")
            {
                if (pop == null && inc == null) throw new SyntaxException($"{Proc}: POPSIZE or INCLPROB must be specified for the EQUAL_WOR estimator.");
                if (pop != null) st.PopSize = ParseValue(pop, true, false);
                if (inc != null) st.IncProb = ParseValue(inc, false, true);
            }
            else if (pop != null || inc != null) p.Warn($"{Proc}: POPSIZE and INCLPROB are ignored for the {type} estimator.");
            if (k < blocks.Count - 1 && st.Clusters.Count == 0) throw new SyntaxException($"{Proc}: CLUSTER is required for nonfinal stages.");
            plan.AnalysisStages.Add(st);
            if (type == "WR" && k < blocks.Count - 1) p.Warn($"{Proc}: stage {stage} uses WR estimation, so later stages are ignored when the data are analyzed.");
        }
        return plan;
    }

    // ================================================================ display

    private static string MethodName(string m) => m switch
    {
        "simple_wor" => "Simple random sampling without replacement",
        "simple_wr" => "Simple random sampling with replacement",
        "simple_systematic" => "Simple systematic sampling",
        "simple_chromy" => "Simple sequential sampling (Chromy)",
        "pps_wor" => "PPS without replacement",
        "pps_wr" => "PPS with replacement",
        "pps_systematic" => "PPS systematic",
        "pps_brewer" => "PPS Brewer",
        "pps_murthy" => "PPS Murthy",
        "pps_sampford" => "PPS Sampford",
        "pps_chromy" => "PPS sequential (Chromy)",
        _ => m,
    };

    private static string EstimatorName(string e) => e switch
    {
        "equal_wor" => "Equal probability without replacement",
        "unequal_wor" => "Unequal probability without replacement",
        _ => "With replacement",
    };

    private static void Summaries(OutputProcedure p, CsPlan plan, string path, bool matrix)
    {
        if (plan.HasSample)
        {
            var t = p.Add(new PivotTable("Sample Design Summary"));
            int k = plan.SampleStages.Count;
            t.RowLabelLevels = 2;
            t.Headers(plan.SampleStages.Select(x => $"Stage {x.Number}").ToArray());
            var st = plan.SampleStages;
            Row(t, "Design Variables", "Stage Label", st.Select(x => x.Label ?? "").ToList());
            for (int i = 0; i < st.Max(x => x.Strata.Count); i++) Row(t, "Design Variables", $"Stratification {i + 1}", st.Select(x => i < x.Strata.Count ? x.Strata[i] : "").ToList());
            for (int i = 0; i < st.Max(x => x.Clusters.Count); i++) Row(t, "Design Variables", $"Cluster {i + 1}", st.Select(x => i < x.Clusters.Count ? x.Clusters[i] : "").ToList());
            Row(t, "Sample Information", "Selection Method", st.Select(x => MethodName(x.Method)).ToList());
            Row(t, "Sample Information", "Number of Units Sampled", st.Select(x => x.Size?.ToString() ?? (x.Method is "pps_brewer" or "pps_murthy" ? "2" : "")).ToList());
            Row(t, "Sample Information", "Proportion of Units Sampled", st.Select(x => x.Rate?.ToString() ?? "").ToList());
            if (st.Any(x => x.MinSize != null)) Row(t, "Sample Information", "Minimum Number of Units Sampled", st.Select(x => x.MinSize?.ToString(CultureInfo.InvariantCulture) ?? "").ToList());
            if (st.Any(x => x.MaxSize != null)) Row(t, "Sample Information", "Maximum Number of Units Sampled", st.Select(x => x.MaxSize?.ToString(CultureInfo.InvariantCulture) ?? "").ToList());
            if (st.Any(x => x.HasMos)) Row(t, "Sample Information", "Measure of Size", st.Select(x => !x.HasMos ? "" : x.MosFromData ? "Number of cases in each cluster" : x.MosVariable ?? "").ToList());
            Row(t, "Variables Created or Modified", "Stagewise Inclusion Probability", st.Select(x => x.IncProbVar).ToList());
            Row(t, "Variables Created or Modified", "Stagewise Cumulative Sample Weight", st.Select(x => x.CumWeightVar).ToList());
            if (st.Any(x => x.IndexVar != null)) Row(t, "Variables Created or Modified", "Stagewise Duplication Index", st.Select(x => x.IndexVar ?? "").ToList());
            if (st.Any(x => x.PopSizeVar != null)) Row(t, "Variables Created or Modified", "Stagewise Population Size", st.Select(x => x.PopSizeVar ?? "").ToList());
            if (st.Any(x => x.SampSizeVar != null)) Row(t, "Variables Created or Modified", "Stagewise Sample Size", st.Select(x => x.SampSizeVar ?? "").ToList());
            if (st.Any(x => x.RateVar != null)) Row(t, "Variables Created or Modified", "Stagewise Sampling Rate", st.Select(x => x.RateVar ?? "").ToList());
            if (st.Any(x => x.WeightVar != null)) Row(t, "Variables Created or Modified", "Stagewise Sample Weight", st.Select(x => x.WeightVar ?? "").ToList());
            t.Footnotes.Add($"Plan file: {path}");
            t.Footnotes.Add($"Weight variables: final sample weight {plan.SampleWeight}" + (plan.PreviousWeight != null ? $"; previous weight {plan.PreviousWeight}." : "."));
            if (plan.WrEstimation) t.Footnotes.Add("Analysis procedures use the with-replacement estimator (ESTIMATION=WR).");
            if (matrix) MatrixTables(p, st.Select(x => (x.Number, "Size", x.Size)).Concat(st.Select(x => (x.Number, "Rate", x.Rate))));
        }
        if (plan.AnalysisStages.Count > 0)
        {
            var t = p.Add(new PivotTable("Analysis Design Summary"));
            var st = plan.AnalysisStages;
            t.RowLabelLevels = 2;
            t.Headers(st.Select(x => $"Stage {x.Number}").ToArray());
            Row(t, "Design Variables", "Stage Label", st.Select(x => x.Label ?? "").ToList());
            for (int i = 0; i < st.Max(x => x.Strata.Count); i++) Row(t, "Design Variables", $"Stratification {i + 1}", st.Select(x => i < x.Strata.Count ? x.Strata[i] : "").ToList());
            for (int i = 0; i < st.Max(x => x.Clusters.Count); i++) Row(t, "Design Variables", $"Cluster {i + 1}", st.Select(x => i < x.Clusters.Count ? x.Clusters[i] : "").ToList());
            Row(t, "Estimator Assumptions", "Estimation Method", st.Select(x => EstimatorName(x.Estimator)).ToList());
            if (st.Any(x => x.IncProb != null)) Row(t, "Estimator Assumptions", "Inclusion Probability", st.Select(x => x.IncProb?.ToString() ?? "").ToList());
            if (st.Any(x => x.PopSize != null)) Row(t, "Estimator Assumptions", "Population Size", st.Select(x => x.PopSize?.ToString() ?? "").ToList());
            t.Footnotes.Add($"Plan file: {path}");
            t.Footnotes.Add($"Weight variable: {plan.AnalysisWeight}. SRS estimator: sampling {(plan.SrsEstimator == "wr" ? "with" : "without")} replacement.");
            if (matrix) MatrixTables(p, st.Select(x => (x.Number, "Inclusion Probability", x.IncProb)).Concat(st.Select(x => (x.Number, "Population Size", x.PopSize))));
        }
    }

    private static void Row(PivotTable t, string group, string label, List<string> values)
    {
        if (values.All(string.IsNullOrEmpty)) return;
        t.AddRow([group, label], values.Select(Cell.Of).ToArray());
    }

    private static void MatrixTables(OutputProcedure p, IEnumerable<(int Stage, string What, CsValue? Value)> specs)
    {
        foreach (var (stage, what, v) in specs)
        {
            if (v is not { IsMatrix: true }) continue;
            var t = p.Add(new PivotTable($"{what} — Stage {stage}"));
            t.RowLabelLevels = v.MatrixVars.Count;
            t.CornerLabels.AddRange(v.MatrixVars);
            t.Headers(what);
            foreach (var (cats, value) in v.Matrix) t.AddRow(cats, Cell.Num(value, value == System.Math.Floor(value) ? 0 : 4));
        }
    }
}

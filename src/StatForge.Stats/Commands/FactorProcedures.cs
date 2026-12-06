using MathNet.Numerics.Distributions;
using MathNet.Numerics.LinearAlgebra;
using StatForge.Core.Data;
using StatForge.Core.Output;
using StatForge.Stats.Math;
using StatForge.Stats.Syntax;
using static StatForge.Stats.Commands.ProcUtil;
using M = System.Math;

namespace StatForge.Stats.Commands;

/// <summary>
/// FACTOR: principal components and principal axis factoring on the correlation matrix, with
/// varimax / quartimax / equamax rotation (Kaiser normalization), KMO and Bartlett's test,
/// scree plot, sorted / blanked loading tables and regression factor scores.
/// </summary>
public static class FactorProcedures
{
    public static void RegisterAll() => Session.Register("FACTOR", "Factor Analysis", Factor);

    private enum Extraction { PC, PAF }
    private enum Rotation { None, Varimax, Quartimax, Equamax }

    private static void Factor(Session s, Command c, OutputProcedure p)
    {
        var ds = s.Dataset;
        var varSpec = c.Sub("VARIABLES")?.Tokens ?? c.VariablesSpec();
        var vars = VarList.Resolve(ds, varSpec);
        if (c.Sub("ANALYSIS") is { } an && an.Tokens.Count > 0) vars = VarList.Resolve(ds, an.Tokens);
        if (vars.Count < 2) throw new SyntaxException("FACTOR: at least two variables are required.");
        RequireNumeric(vars, "FACTOR");

        var print = c.Subs("PRINT").SelectMany(x => x.Tokens).Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).ToHashSet();
        if (print.Count == 0 || print.Contains("DEFAULT")) print.UnionWith(["INITIAL", "EXTRACTION", "ROTATION"]);
        if (print.Contains("ALL")) print.UnionWith(["INITIAL", "EXTRACTION", "ROTATION", "UNIVARIATE", "CORRELATION", "SIG", "DET", "KMO", "FSCORE"]);
        foreach (var u in print.Intersect(["AIC", "INV", "REPR"])) p.Warn($"FACTOR: /PRINT {u} is not supported yet.");

        var format = c.Sub("FORMAT");
        bool sort = format?.Has("SORT") == true;
        double blank = format?.NumberArg("BLANK") ?? 0;
        bool scree = c.Sub("PLOT")?.Has("EIGEN") == true;
        if (c.Sub("PLOT")?.Has("ROTATION") == true) p.Warn("FACTOR: loading plots (/PLOT ROTATION) are not supported yet.");
        if (c.Sub("METHOD")?.Has("COVARIANCE") == true) p.Warn("FACTOR: analysis of the covariance matrix is not supported yet; the correlation matrix is used.");
        bool meanSub = c.Sub("MISSING")?.Has("MEANSUB") == true;
        if (c.Sub("MISSING")?.Has("PAIRWISE") == true) p.Warn("FACTOR: pairwise deletion is not supported yet; cases are excluded listwise.");

        // Criteria: those before /EXTRACTION apply to extraction, those after it to rotation.
        int extIndex = c.Subcommands.FindIndex(x => x.Name == "EXTRACTION");
        double? nFactors = null, minEigen = 1;
        int extIter = 25, rotIter = 25;
        double econv = 0.001;
        for (int i = 0; i < c.Subcommands.Count; i++)
        {
            var sc = c.Subcommands[i];
            if (sc.Name != "CRITERIA") continue;
            if (sc.NumberArg("FACTORS") is { } f) nFactors = f;
            if (sc.NumberArg("MINEIGEN") is { } me) minEigen = me;
            if (sc.NumberArg("ECONVERGE") is { } ec) econv = ec;
            if (sc.NumberArg("ITERATE") is { } it)
            {
                if (extIndex < 0 || i < extIndex) extIter = (int)it; else rotIter = (int)it;
            }
            if (sc.Has("DEFAULT")) { nFactors = null; minEigen = 1; extIter = rotIter = 25; econv = 0.001; }
        }
        var extTok = c.Sub("EXTRACTION")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).FirstOrDefault() ?? "PC";
        var extraction = extTok switch
        {
            "PC" or "PA1" or "DEFAULT" => Extraction.PC,
            "PAF" or "PA2" => Extraction.PAF,
            _ => Unsupported(p, $"FACTOR: extraction method {extTok} is not supported yet; principal components are used.", Extraction.PC),
        };
        var rotTok = c.Sub("ROTATION")?.Tokens.Where(t => t.Kind == TokenKind.Identifier).Select(t => t.Text.ToUpperInvariant()).FirstOrDefault() ?? "VARIMAX";
        var rotation = rotTok switch
        {
            "VARIMAX" or "DEFAULT" => Rotation.Varimax,
            "QUARTIMAX" => Rotation.Quartimax,
            "EQUAMAX" => Rotation.Equamax,
            "NOROTATE" => Rotation.None,
            _ => Unsupported(p, $"FACTOR: rotation {rotTok} is not supported yet; no rotation is done.", Rotation.None),
        };
        var save = c.Sub("SAVE");
        if (save != null && !save.Has("REG")) p.Warn("FACTOR: only regression factor scores (/SAVE REG) are supported.");

        ForEachGroup(s, p, g =>
        {
            var rows = meanSub ? g.Rows.ToList() : Listwise(s, g.Rows, vars);
            int nv = vars.Count, n = rows.Count;
            var w = rows.Select(s.Weight).ToArray();
            double sw = w.Sum();
            var data = new double[n, nv];
            var means = new double[nv];
            var sds = new double[nv];
            for (int j = 0; j < nv; j++)
            {
                var m = new Moments();
                for (int i = 0; i < n; i++) if (!s.IsMissing(vars[j], rows[i])) m.Add(Num(s, vars[j], rows[i]), w[i]);
                means[j] = m.Mean;
                for (int i = 0; i < n; i++) data[i, j] = s.IsMissing(vars[j], rows[i]) ? m.Mean : Num(s, vars[j], rows[i]);
                double ss = 0;
                for (int i = 0; i < n; i++) ss += w[i] * (data[i, j] - means[j]) * (data[i, j] - means[j]);
                sds[j] = M.Sqrt(ss / (sw - 1));
            }
            if (sw < 2 || sds.Any(sd => !(sd > 0)))
            {
                p.Warn("FACTOR: there are too few cases, or a variable has zero variance. The analysis was not run.");
                return;
            }
            var R = Matrix<double>.Build.Dense(nv, nv, (a, b) =>
            {
                double cov = 0;
                for (int i = 0; i < n; i++) cov += w[i] * (data[i, a] - means[a]) * (data[i, b] - means[b]);
                return cov / (sw - 1) / (sds[a] * sds[b]);
            });

            if (print.Contains("UNIVARIATE"))
            {
                var t = p.Add(new PivotTable("Descriptive Statistics"));
                t.Headers("Mean", "Std. Deviation", "Analysis N");
                for (int j = 0; j < nv; j++) t.AddRow(vars[j].DisplayName, Cell.Num(means[j], Dec(vars[j], 2)), Cell.Num(sds[j], Dec(vars[j], 3)), Cell.Count(sw));
            }
            double det = R.Determinant();
            if (print.Contains("CORRELATION") || print.Contains("SIG") || print.Contains("DET"))
                p.Add(CorrelationMatrix(vars, R, sw, print.Contains("CORRELATION"), print.Contains("SIG"), print.Contains("DET") ? det : null));
            if (print.Contains("KMO")) p.Add(KmoBartlett(R, det, sw));

            // Eigenvalues of R (initial solution) in decreasing order.
            var (eigVal, eigVec) = Eigen(R);
            int k = nFactors is { } nf ? (int)nf : eigVal.Count(e => e > minEigen);
            k = M.Clamp(k, 1, nv);
            string unit = extraction == Extraction.PC ? "Component" : "Factor";
            string extName = extraction == Extraction.PC ? "Principal Component Analysis." : "Principal Axis Factoring.";

            Matrix<double> L;
            double[] initialComm;
            int iterations = 0;
            bool converged = true;
            if (extraction == Extraction.PC)
            {
                L = Matrix<double>.Build.Dense(nv, k, (a, b) => eigVec[a, b] * M.Sqrt(M.Max(eigVal[b], 0)));
                initialComm = Enumerable.Repeat(1.0, nv).ToArray();
            }
            else
            {
                if (M.Abs(det) < 1e-300) { p.Warn("FACTOR: the correlation matrix is singular; principal axis factoring needs an invertible matrix."); return; }
                var inv = R.Inverse();
                initialComm = Enumerable.Range(0, nv).Select(j => 1 - 1 / inv[j, j]).ToArray();
                (L, iterations, converged) = PrincipalAxis(R, initialComm, k, extIter, econv);
            }
            ReflectColumns(L);
            var finalComm = Enumerable.Range(0, nv).Select(j => L.Row(j).DotProduct(L.Row(j))).ToArray();

            if (print.Contains("INITIAL") || print.Contains("EXTRACTION"))
            {
                var t = p.Add(new PivotTable("Communalities"));
                if (print.Contains("INITIAL") && print.Contains("EXTRACTION")) t.Headers("Initial", "Extraction");
                else if (print.Contains("INITIAL")) t.Headers("Initial"); else t.Headers("Extraction");
                for (int j = 0; j < nv; j++)
                {
                    var cells = new List<Cell>();
                    if (print.Contains("INITIAL")) cells.Add(Cell.Num(initialComm[j], 3));
                    if (print.Contains("EXTRACTION")) cells.Add(Cell.Num(finalComm[j], 3));
                    t.AddRow(vars[j].DisplayName, cells.ToArray());
                }
                t.Footnotes.Add($"Extraction Method: {extName}");
            }

            Matrix<double>? Lr = null, T = null;
            int rotIterations = 0;
            bool rotConverged = true;
            if (rotation != Rotation.None && k > 1)
            {
                double gamma = rotation switch { Rotation.Varimax => 1, Rotation.Quartimax => 0, _ => k / 2.0 };
                (Lr, T, rotIterations, rotConverged) = Orthomax(L, gamma, rotIter);
                ReflectColumns(Lr, T);
            }
            else if (rotation != Rotation.None)
                p.Warn($"FACTOR: only one {unit.ToLowerInvariant()} was extracted. The solution cannot be rotated.");

            p.Add(VarianceExplained(eigVal, L, Lr, unit, extName, extraction, print.Contains("INITIAL") || print.Contains("EXTRACTION")));
            if (scree)
                p.Add(new ChartItem("Scree Plot", new LineChartSpec(Enumerable.Range(1, nv).Select(i => i.ToString()).ToList(), eigVal.ToList())
                { Title = "Scree Plot", XLabel = $"{unit} Number", YLabel = "Eigenvalue" }));

            if (print.Contains("EXTRACTION"))
            {
                var t = LoadingTable(extraction == Extraction.PC ? "Component Matrix(a)" : "Factor Matrix(a)", vars, L, unit, sort, blank);
                t.Footnotes.Add($"Extraction Method: {extName}");
                t.Footnotes.Add(extraction == Extraction.PC
                    ? $"a. {k} components extracted."
                    : converged ? $"a. {k} factors extracted. {iterations} iterations required."
                                : $"a. Attempted to extract {k} factors. More than {extIter} iterations required. Extraction was terminated.");
                p.Add(t);
            }
            if (!converged) p.Warn($"FACTOR: principal axis factoring did not converge in {extIter} iterations.");
            if (Lr != null && T != null && print.Contains("ROTATION"))
            {
                string rotName = rotation switch { Rotation.Varimax => "Varimax", Rotation.Quartimax => "Quartimax", _ => "Equamax" } + " with Kaiser Normalization.";
                var t = LoadingTable(extraction == Extraction.PC ? "Rotated Component Matrix(a)" : "Rotated Factor Matrix(a)", vars, Lr, unit, sort, blank);
                t.Footnotes.Add($"Extraction Method: {extName}");
                t.Footnotes.Add($"Rotation Method: {rotName}");
                t.Footnotes.Add(rotConverged ? $"a. Rotation converged in {rotIterations} iterations." : $"a. Rotation failed to converge in {rotIter} iterations.");
                p.Add(t);
                var tm = p.Add(new PivotTable($"{unit} Transformation Matrix"));
                tm.CornerLabels.Add(unit);
                tm.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int a = 0; a < k; a++) tm.AddRow((a + 1).ToString(), Enumerable.Range(0, k).Select(b => Cell.Num(T[a, b], 3)).ToArray());
                tm.Footnotes.Add($"Extraction Method: {extName}");
                tm.Footnotes.Add($"Rotation Method: {rotName}");
            }

            var final = Lr ?? L;
            Matrix<double>? coef = null;
            if (print.Contains("FSCORE") || save?.Has("REG") == true)
            {
                if (M.Abs(det) < 1e-300) p.Warn("FACTOR: factor scores cannot be computed because the correlation matrix is singular.");
                else coef = R.Inverse() * final;   // regression method
            }
            if (coef != null && print.Contains("FSCORE"))
            {
                var t = p.Add(new PivotTable($"{unit} Score Coefficient Matrix"));
                t.CornerLabels.Add("");
                t.HeaderRow(new HeaderCell(unit, k));
                t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
                for (int j = 0; j < nv; j++) t.AddRow(vars[j].DisplayName, Enumerable.Range(0, k).Select(b => Cell.Num(coef[j, b], 3)).ToArray());
                t.Footnotes.Add($"Extraction Method: {extName}");
                if (Lr != null) t.Footnotes.Add($"Rotation Method: {rotation} with Kaiser Normalization.");
                t.Footnotes.Add($"{unit} Scores.");
            }
            if (coef != null && save?.Has("REG") == true)
                SaveScores(s, rows, data, means, sds, coef, k, extraction == Extraction.PC ? "component" : "factor");
        });
    }

    private static T Unsupported<T>(OutputProcedure p, string message, T fallback) { p.Warn(message); return fallback; }

    // ---- algebra --------------------------------------------------------------------------------

    /// <summary>Eigenvalues (descending) and eigenvectors (columns) of a symmetric matrix.</summary>
    private static (double[] Values, Matrix<double> Vectors) Eigen(Matrix<double> a)
    {
        var evd = a.Evd(Symmetricity.Symmetric);
        var order = Enumerable.Range(0, a.RowCount).OrderByDescending(i => evd.EigenValues[i].Real).ToArray();
        var values = order.Select(i => evd.EigenValues[i].Real).ToArray();
        var vectors = Matrix<double>.Build.Dense(a.RowCount, a.RowCount, (r, c) => evd.EigenVectors[r, order[c]]);
        return (values, vectors);
    }

    /// <summary>Iterated principal axis factoring: SMC start, stop when no communality changes by more than <paramref name="conv"/>.</summary>
    private static (Matrix<double> L, int Iterations, bool Converged) PrincipalAxis(Matrix<double> r, double[] start, int k, int maxIter, double conv)
    {
        int nv = r.RowCount;
        var h = (double[])start.Clone();
        Matrix<double> L = Matrix<double>.Build.Dense(nv, k);
        for (int it = 1; it <= maxIter; it++)
        {
            var rr = r.Clone();
            for (int j = 0; j < nv; j++) rr[j, j] = h[j];
            var (val, vec) = Eigen(rr);
            L = Matrix<double>.Build.Dense(nv, k, (a, b) => vec[a, b] * M.Sqrt(M.Max(val[b], 0)));
            var hn = Enumerable.Range(0, nv).Select(j => L.Row(j).DotProduct(L.Row(j))).ToArray();
            double change = hn.Select((x, j) => M.Abs(x - h[j])).Max();
            h = hn;
            if (change < conv) return (L, it, true);
        }
        return (L, maxIter, false);
    }

    /// <summary>Makes every column's loadings sum to a positive value (the sign of a factor is arbitrary).</summary>
    private static void ReflectColumns(Matrix<double> l, Matrix<double>? t = null)
    {
        for (int b = 0; b < l.ColumnCount; b++)
        {
            if (l.Column(b).Sum() >= 0) continue;
            l.SetColumn(b, -l.Column(b));
            t?.SetColumn(b, -t.Column(b));
        }
    }

    /// <summary>
    /// Orthomax rotation with Kaiser normalization by pairwise planar rotations (gamma 1 = varimax, 0 = quartimax,
    /// k/2 = equamax). Returns the rotated loadings, the transformation matrix (L·T = rotated) and the sweep count.
    /// </summary>
    private static (Matrix<double> Rotated, Matrix<double> T, int Iterations, bool Converged) Orthomax(Matrix<double> l, double gamma, int maxIter)
    {
        int p = l.RowCount, k = l.ColumnCount;
        var h = Enumerable.Range(0, p).Select(i => M.Sqrt(l.Row(i).DotProduct(l.Row(i)))).ToArray();
        var a = Matrix<double>.Build.Dense(p, k, (i, j) => h[i] > 0 ? l[i, j] / h[i] : 0);
        var t = Matrix<double>.Build.DenseIdentity(k);
        double Criterion(Matrix<double> x)
        {
            double v = 0;
            for (int j = 0; j < k; j++)
            {
                double s2 = 0, s4 = 0;
                for (int i = 0; i < p; i++) { double q = x[i, j] * x[i, j]; s2 += q; s4 += q * q; }
                v += s4 - gamma / p * s2 * s2;
            }
            return v;
        }
        double prev = Criterion(a);
        for (int it = 1; it <= maxIter; it++)
        {
            for (int j1 = 0; j1 < k - 1; j1++)
            for (int j2 = j1 + 1; j2 < k; j2++)
            {
                double A = 0, B = 0, C = 0, D = 0;
                for (int i = 0; i < p; i++)
                {
                    double x = a[i, j1], y = a[i, j2];
                    double u = x * x - y * y, v = 2 * x * y;
                    A += u; B += v; C += u * u - v * v; D += 2 * u * v;
                }
                double num = D - 2 * gamma * A * B / p;
                double den = C - gamma * (A * A - B * B) / p;
                double phi = M.Atan2(num, den) / 4;
                if (M.Abs(phi) < 1e-12) continue;
                double cs = M.Cos(phi), sn = M.Sin(phi);
                for (int i = 0; i < p; i++)
                {
                    double x = a[i, j1], y = a[i, j2];
                    a[i, j1] = x * cs + y * sn;
                    a[i, j2] = -x * sn + y * cs;
                }
                for (int i = 0; i < k; i++)
                {
                    double x = t[i, j1], y = t[i, j2];
                    t[i, j1] = x * cs + y * sn;
                    t[i, j2] = -x * sn + y * cs;
                }
            }
            double cur = Criterion(a);
            if (M.Abs(cur - prev) < 1e-10 * M.Max(1, M.Abs(cur)))
                return (Denormalize(a, h), t, it, true);
            prev = cur;
        }
        return (Denormalize(a, h), t, maxIter, false);
    }

    private static Matrix<double> Denormalize(Matrix<double> a, double[] h) =>
        Matrix<double>.Build.Dense(a.RowCount, a.ColumnCount, (i, j) => a[i, j] * h[i]);

    // ---- tables ---------------------------------------------------------------------------------

    private static PivotTable CorrelationMatrix(List<Variable> vars, Matrix<double> r, double n, bool corr, bool sig, double? det)
    {
        var t = new PivotTable(det.HasValue ? "Correlation Matrix(a)" : "Correlation Matrix") { RowLabelLevels = 2 };
        t.Headers(vars.Select(v => v.DisplayName).ToArray());
        int nv = vars.Count;
        if (corr)
            for (int a = 0; a < nv; a++)
                t.AddRow([a == 0 ? "Correlation" : "", vars[a].DisplayName], Enumerable.Range(0, nv).Select(b => Cell.Num(r[a, b], 3)).ToArray()).GroupStart = a == 0;
        if (sig)
            for (int a = 0; a < nv; a++)
                t.AddRow([a == 0 ? "Sig. (1-tailed)" : "", vars[a].DisplayName], Enumerable.Range(0, nv).Select(b =>
                {
                    if (a == b) return Cell.Empty;
                    double rv = r[a, b], df = n - 2;
                    double tv = rv * M.Sqrt(df / M.Max(1e-300, 1 - rv * rv));
                    return Cell.Sig(StudentT.CDF(0, 1, df, -M.Abs(tv)));
                }).ToArray()).GroupStart = a == 0;
        if (det.HasValue) t.Footnotes.Add($"a. Determinant = {Cell.FormatNumber(det.Value, 3, OutputSettings.Default)}");
        return t;
    }

    private static PivotTable KmoBartlett(Matrix<double> r, double det, double n)
    {
        int nv = r.RowCount;
        var t = new PivotTable("KMO and Bartlett's Test") { RowLabelLevels = 2 };
        t.Headers("");
        double kmo = double.NaN;
        if (M.Abs(det) > 1e-300)
        {
            var inv = r.Inverse();
            double r2 = 0, a2 = 0;
            for (int i = 0; i < nv; i++)
            for (int j = 0; j < nv; j++)
            {
                if (i == j) continue;
                r2 += r[i, j] * r[i, j];
                double partial = -inv[i, j] / M.Sqrt(inv[i, i] * inv[j, j]);
                a2 += partial * partial;
            }
            kmo = r2 / (r2 + a2);
        }
        double chi = -(n - 1 - (2 * nv + 5) / 6.0) * M.Log(det);
        double df = nv * (nv - 1) / 2.0;
        t.AddRow(["Kaiser-Meyer-Olkin Measure of Sampling Adequacy.", ""], Cell.Num(kmo, 3));
        t.AddRow(["Bartlett's Test of Sphericity", "Approx. Chi-Square"], Cell.Num(chi, 3)).GroupStart = true;
        t.AddRow(["", "df"], Cell.Count(df));
        t.AddRow(["", "Sig."], Cell.Sig(1 - ChiSquared.CDF(df, chi)));
        return t;
    }

    private static PivotTable VarianceExplained(double[] eig, Matrix<double> l, Matrix<double>? lr, string unit, string extName, Extraction method, bool showExtraction)
    {
        int nv = eig.Length, k = l.ColumnCount;
        var t = new PivotTable("Total Variance Explained");
        t.CornerLabels.Add(unit);
        var groups = new List<HeaderCell> { new("Initial Eigenvalues", 3) };
        if (showExtraction) groups.Add(new("Extraction Sums of Squared Loadings", 3));
        if (lr != null) groups.Add(new("Rotation Sums of Squared Loadings", 3));
        t.HeaderRow(groups.ToArray());
        t.Headers(Enumerable.Repeat(new[] { "Total", "% of Variance", "Cumulative %" }, groups.Count).SelectMany(x => x).ToArray());
        var ext = Enumerable.Range(0, k).Select(b => l.Column(b).DotProduct(l.Column(b))).ToArray();
        var rot = lr == null ? null : Enumerable.Range(0, k).Select(b => lr.Column(b).DotProduct(lr.Column(b))).ToArray();
        double cumI = 0, cumE = 0, cumR = 0;
        for (int i = 0; i < nv; i++)
        {
            var cells = new List<Cell>();
            cumI += eig[i];
            cells.AddRange([Cell.Num(eig[i], 3), Cell.Num(100 * eig[i] / nv, 3), Cell.Num(100 * cumI / nv, 3)]);
            if (showExtraction)
            {
                if (i < k) { cumE += ext[i]; cells.AddRange([Cell.Num(ext[i], 3), Cell.Num(100 * ext[i] / nv, 3), Cell.Num(100 * cumE / nv, 3)]); }
                else cells.AddRange([Cell.Empty, Cell.Empty, Cell.Empty]);
            }
            if (rot != null)
            {
                if (i < k) { cumR += rot[i]; cells.AddRange([Cell.Num(rot[i], 3), Cell.Num(100 * rot[i] / nv, 3), Cell.Num(100 * cumR / nv, 3)]); }
                else cells.AddRange([Cell.Empty, Cell.Empty, Cell.Empty]);
            }
            t.AddRow((i + 1).ToString(), cells.ToArray());
        }
        t.Footnotes.Add($"Extraction Method: {extName}");
        return t;
    }

    private static PivotTable LoadingTable(string title, List<Variable> vars, Matrix<double> l, string unit, bool sort, double blank)
    {
        int nv = vars.Count, k = l.ColumnCount;
        var t = new PivotTable(title);
        t.CornerLabels.Add("");
        t.HeaderRow(new HeaderCell(unit, k));
        t.Headers(Enumerable.Range(1, k).Select(i => i.ToString()).ToArray());
        var order = Enumerable.Range(0, nv).ToList();
        if (sort)
        {
            // Group variables by the column of their largest absolute loading, largest loadings first.
            int Main(int j) => Enumerable.Range(0, k).OrderByDescending(b => M.Abs(l[j, b])).First();
            order = order.OrderBy(Main).ThenByDescending(j => M.Abs(l[j, Main(j)])).ToList();
        }
        foreach (int j in order)
            t.AddRow(vars[j].DisplayName, Enumerable.Range(0, k).Select(b => M.Abs(l[j, b]) < blank ? Cell.Empty : Cell.Num(l[j, b], 3)).ToArray());
        return t;
    }

    private static void SaveScores(Session s, List<int> rows, double[,] data, double[] means, double[] sds, Matrix<double> coef, int k, string kind)
    {
        s.Editor.Transform("Save factor scores", () =>
        {
            var ds = s.Dataset;
            int suffix = 1;
            while (Enumerable.Range(1, k).Any(f => ds.Find($"FAC{f}_{suffix}") != null)) suffix++;
            for (int f = 0; f < k; f++)
            {
                var v = ds.AddVariable($"FAC{f + 1}_{suffix}");
                v.Label = $"REGR factor score {f + 1} for analysis {suffix}";
                v.Decimals = 5;
                v.Width = 11;
                v.Measure = MeasureLevel.Scale;
                var col = new NumericColumn(ds.CaseCount);
                for (int i = 0; i < rows.Count; i++)
                {
                    double score = 0;
                    for (int j = 0; j < means.Length; j++) score += (data[i, j] - means[j]) / sds[j] * coef[j, f];
                    col[rows[i]] = score;
                }
                ds.ReplaceColumn(v, col);
            }
        });
    }
}

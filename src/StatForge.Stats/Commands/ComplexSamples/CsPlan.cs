using System.Globalization;
using System.Xml.Linq;
using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>A size, rate, population size or inclusion probability: one value, a variable, or a value per combination of strata.</summary>
public sealed class CsValue
{
    public double? Single { get; init; }
    public string? Variable { get; init; }
    public List<string> MatrixVars { get; init; } = [];
    public List<(string[] Cats, double Value)> Matrix { get; init; } = [];

    public bool IsMatrix => MatrixVars.Count > 0;

    public override string ToString() =>
        Single is { } v ? v.ToString("0.####", CultureInfo.InvariantCulture)
        : Variable ?? $"Matrix of {string.Join(", ", MatrixVars)} ({Matrix.Count} values)";
}

/// <summary>One stage of a sample (selection) design.</summary>
public sealed class SampleStage
{
    public int Number { get; set; }
    public string? Label { get; set; }
    public string Method { get; set; } = "simple_wor";
    public List<string> Strata { get; set; } = [];
    public List<string> Clusters { get; set; } = [];
    public CsValue? Rate { get; set; }
    public CsValue? Size { get; set; }
    public double? MinSize { get; set; }
    public double? MaxSize { get; set; }
    public bool HasMos { get; set; }
    public bool MosFromData { get; set; }
    public string? MosVariable { get; set; }
    public double? MosMin { get; set; }
    public double? MosMax { get; set; }
    public string IncProbVar { get; set; } = "";
    public string CumWeightVar { get; set; } = "";
    public string? IndexVar { get; set; }
    public string? PopSizeVar { get; set; }
    public string? SampSizeVar { get; set; }
    public string? RateVar { get; set; }
    public string? WeightVar { get; set; }

    public bool IsPps => Method.StartsWith("pps_", StringComparison.Ordinal);
    public bool IsWr => Method is "simple_wr" or "pps_wr";
}

/// <summary>One stage of an analysis (estimation) design.</summary>
public sealed class AnalysisStage
{
    public int Number { get; set; }
    public string? Label { get; set; }
    public string Estimator { get; set; } = "wr";
    public List<string> Strata { get; set; } = [];
    public List<string> Clusters { get; set; } = [];
    public CsValue? PopSize { get; set; }
    public CsValue? IncProb { get; set; }
}

/// <summary>
/// A complex samples plan file (.csplan / .csaplan) in the XML format published by SPSS as spss-complex-samples-1.0.dtd:
/// an optional sample design and an analysis design.
/// </summary>
public sealed class CsPlan
{
    public List<SampleStage> SampleStages { get; } = [];
    public bool WrEstimation { get; set; }
    public string? PreviousWeight { get; set; }
    public string SampleWeight { get; set; } = "SampleWeight_Final_";
    public List<AnalysisStage> AnalysisStages { get; } = [];
    public string AnalysisWeight { get; set; } = "";
    public string SrsEstimator { get; set; } = "wor";

    public bool HasSample => SampleStages.Count > 0;

    // ================================================================ XML

    public void Save(string path)
    {
        var root = new XElement("SPSSComplexSamples", new XAttribute("version", "1.0"),
            new XElement("Header", new XAttribute("copyright", "Created by StatForge"),
                new XElement("Application", new XAttribute("name", "StatForge")),
                new XElement("Timestamp", DateTime.Now.ToString("s", CultureInfo.InvariantCulture))));
        if (HasSample)
        {
            var sd = new XElement("SampleDesign", new XAttribute("numberOfStages", SampleStages.Count), new XAttribute("wrEstimation", WrEstimation ? "yes" : "no"));
            foreach (var st in SampleStages)
            {
                var e = new XElement("SampleStage", new XAttribute("stageNumber", st.Number), new XAttribute("selectionMethod", st.Method));
                if (st.Label != null) e.Add(new XAttribute("label", st.Label));
                AddVarList(e, "StrataVarList", st.Strata);
                AddVarList(e, "ClusterVarList", st.Clusters);
                if (st.Rate != null)
                {
                    var r = new XElement("InputSampleRate", ValueXml(st.Rate));
                    if (st.MinSize is { } mn) r.Add(new XElement("MinSize", Single(mn)));
                    if (st.MaxSize is { } mx) r.Add(new XElement("MaxSize", Single(mx)));
                    e.Add(r);
                }
                if (st.Size != null) e.Add(new XElement("InputSampleSize", ValueXml(st.Size)));
                if (st.HasMos)
                {
                    var m = new XElement("MOS", new XAttribute("fromData", st.MosFromData ? "yes" : "no"));
                    if (!st.MosFromData && st.MosVariable != null) m.Add(Var(st.MosVariable));
                    if (st.MosMin is { } a) m.Add(new XElement("MinSize", Single(a)));
                    if (st.MosMax is { } b) m.Add(new XElement("MaxSize", Single(b)));
                    e.Add(m);
                }
                e.Add(new XElement("IncProb", Var(st.IncProbVar)));
                if (st.IndexVar != null) e.Add(new XElement("Index", Var(st.IndexVar)));
                if (st.PopSizeVar != null) e.Add(new XElement("PopulationSize", Var(st.PopSizeVar)));
                if (st.SampSizeVar != null) e.Add(new XElement("OutputSampleSize", Var(st.SampSizeVar)));
                if (st.RateVar != null) e.Add(new XElement("OutputSampleRate", Var(st.RateVar)));
                if (st.WeightVar != null) e.Add(new XElement("Weight", Var(st.WeightVar)));
                e.Add(new XElement("CumulativeWeight", Var(st.CumWeightVar)));
                sd.Add(e);
            }
            if (PreviousWeight != null) sd.Add(new XElement("PreviousWeight", Var(PreviousWeight)));
            sd.Add(new XElement("Weight", Var(SampleWeight)));
            root.Add(sd);
        }
        var ad = new XElement("AnalysisDesign", new XAttribute("numberOfStages", AnalysisStages.Count), new XAttribute("SRSestimator", SrsEstimator));
        foreach (var st in AnalysisStages)
        {
            var e = new XElement("AnalysisStage", new XAttribute("stageNumber", st.Number), new XAttribute("estimationMethod", st.Estimator));
            if (st.Label != null) e.Add(new XAttribute("label", st.Label));
            AddVarList(e, "StrataVarList", st.Strata);
            AddVarList(e, "ClusterVarList", st.Clusters);
            if (st.PopSize != null) e.Add(new XElement("PopulationSize", ValueXml(st.PopSize)));
            else if (st.IncProb != null) e.Add(new XElement("IncProb", ValueXml(st.IncProb)));
            ad.Add(e);
        }
        ad.Add(new XElement("Weight", Var(AnalysisWeight)));
        root.Add(ad);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        new XDocument(new XDeclaration("1.0", "utf-8", "no"), root).Save(path);
    }

    public static CsPlan Load(string path)
    {
        if (!File.Exists(path)) throw new SyntaxException($"The plan file {path} does not exist.");
        XDocument doc;
        try
        {
            // SPSS plan files may name a DTD on the author's machine; it is never fetched.
            using var reader = System.Xml.XmlReader.Create(path, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null });
            doc = XDocument.Load(reader);
        }
        catch (Exception ex) when (ex is System.Xml.XmlException or IOException) { throw new SyntaxException($"The plan file {path} could not be read: {ex.Message}"); }
        var root = doc.Root;
        if (root == null || root.Name.LocalName != "SPSSComplexSamples") throw new SyntaxException($"{path} is not a complex samples plan file.");
        var plan = new CsPlan();
        if (root.Element("SampleDesign") is { } sd)
        {
            plan.WrEstimation = (string?)sd.Attribute("wrEstimation") == "yes";
            foreach (var e in sd.Elements("SampleStage"))
            {
                var st = new SampleStage
                {
                    Number = (int?)e.Attribute("stageNumber") ?? plan.SampleStages.Count + 1,
                    Label = (string?)e.Attribute("label"),
                    Method = ((string?)e.Attribute("selectionMethod") ?? "simple_wor").ToLowerInvariant(),
                    Strata = VarList(e.Element("StrataVarList")),
                    Clusters = VarList(e.Element("ClusterVarList")),
                    IncProbVar = VarName(e.Element("IncProb")) ?? $"InclusionProbability_{plan.SampleStages.Count + 1}_",
                    CumWeightVar = VarName(e.Element("CumulativeWeight")) ?? $"SampleWeightCumulative_{plan.SampleStages.Count + 1}_",
                    IndexVar = VarName(e.Element("Index")),
                    PopSizeVar = VarName(e.Element("PopulationSize")),
                    SampSizeVar = VarName(e.Element("OutputSampleSize")),
                    RateVar = VarName(e.Element("OutputSampleRate")),
                    WeightVar = VarName(e.Element("Weight")),
                };
                if (e.Element("InputSampleRate") is { } r)
                {
                    st.Rate = ValueOf(r);
                    st.MinSize = SingleOf(r.Element("MinSize"));
                    st.MaxSize = SingleOf(r.Element("MaxSize"));
                }
                if (e.Element("InputSampleSize") is { } z) st.Size = ValueOf(z);
                if (e.Element("MOS") is { } m)
                {
                    st.HasMos = true;
                    st.MosFromData = (string?)m.Attribute("fromData") == "yes";
                    st.MosVariable = VarName(m);
                    st.MosMin = SingleOf(m.Element("MinSize"));
                    st.MosMax = SingleOf(m.Element("MaxSize"));
                }
                plan.SampleStages.Add(st);
            }
            plan.PreviousWeight = VarName(sd.Element("PreviousWeight"));
            plan.SampleWeight = VarName(sd.Element("Weight")) ?? plan.SampleWeight;
        }
        if (root.Element("AnalysisDesign") is { } ad)
        {
            plan.SrsEstimator = ((string?)ad.Attribute("SRSestimator") ?? "wor").ToLowerInvariant();
            foreach (var e in ad.Elements("AnalysisStage"))
                plan.AnalysisStages.Add(new AnalysisStage
                {
                    Number = (int?)e.Attribute("stageNumber") ?? plan.AnalysisStages.Count + 1,
                    Label = (string?)e.Attribute("label"),
                    Estimator = ((string?)e.Attribute("estimationMethod") ?? "wr").ToLowerInvariant(),
                    Strata = VarList(e.Element("StrataVarList")),
                    Clusters = VarList(e.Element("ClusterVarList")),
                    PopSize = e.Element("PopulationSize") is { } ps ? ValueOf(ps) : null,
                    IncProb = e.Element("IncProb") is { } ip ? ValueOf(ip) : null,
                });
            plan.AnalysisWeight = VarName(ad.Element("Weight")) ?? "";
        }
        return plan;
    }

    private static XElement Var(string name) => new("Variable", new XAttribute("name", name));
    private static XElement Single(double v) => new("SingleValue", new XAttribute("value", v.ToString("R", CultureInfo.InvariantCulture)));

    private static void AddVarList(XElement e, string name, List<string> vars)
    {
        if (vars.Count > 0) e.Add(new XElement(name, new XAttribute("numberOfVariables", vars.Count), vars.Select(Var)));
    }

    private static XElement ValueXml(CsValue v)
    {
        if (v.Single is { } d) return Single(d);
        if (v.Variable != null) return Var(v.Variable);
        return new XElement("Matrix", new XAttribute("numberOfValues", v.Matrix.Count),
            new XElement("MatrixVarList", new XAttribute("numberOfVariables", v.MatrixVars.Count), v.MatrixVars.Select(Var)),
            v.Matrix.Select(m => new XElement("MatrixValue", new XAttribute("sizeValue", m.Value.ToString("R", CultureInfo.InvariantCulture)),
                m.Cats.Select(c => new XElement("Category", new XAttribute("value", c))))));
    }

    private static List<string> VarList(XElement? e) => e?.Elements("Variable").Select(v => (string?)v.Attribute("name") ?? "").Where(n => n.Length > 0).ToList() ?? [];
    private static string? VarName(XElement? e) => (string?)e?.Element("Variable")?.Attribute("name");

    private static double? SingleOf(XElement? e) =>
        e?.Element("SingleValue") is { } s && double.TryParse((string?)s.Attribute("value"), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    private static CsValue? ValueOf(XElement e)
    {
        if (SingleOf(e) is { } d) return new CsValue { Single = d };
        if (VarName(e) is { } v) return new CsValue { Variable = v };
        if (e.Element("Matrix") is { } m)
            return new CsValue
            {
                MatrixVars = VarList(m.Element("MatrixVarList")),
                Matrix = m.Elements("MatrixValue").Select(mv => (mv.Elements("Category").Select(c => (string?)c.Attribute("value") ?? "").ToArray(),
                    double.TryParse((string?)mv.Attribute("sizeValue"), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : double.NaN)).ToList(),
            };
        return null;
    }
}

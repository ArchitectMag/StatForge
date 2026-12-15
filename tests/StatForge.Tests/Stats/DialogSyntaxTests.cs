using StatForge.App.Dialogs;
using StatForge.Core.Output;

namespace StatForge.Tests.Stats;

/// <summary>
/// Every dialog's pasted syntax must run without errors or "not supported" warnings:
/// OK runs exactly what Paste writes, so this guarantees dialogs and syntax agree.
/// </summary>
[Collection("FileLoader")]
public class DialogSyntaxTests : StatsTestBase
{
    /// <summary>A copy of the sample data on disk, for the Merge Files dialogs.</summary>
    private static readonly Lazy<string> SampleSav = new(() =>
    {
        string path = Path.Combine(Path.GetTempPath(), $"statforge_merge_{Environment.ProcessId}.sav");
        StatForge.IO.Sav.SavWriter.Write(Sample(), path, compress: true);
        return path;
    });

    public static IEnumerable<object[]> Dialogs() => DialogDefinitions.All().Select(d => new object[] { d.Command });

    private static readonly Dictionary<string, string[]> VarsById = new()
    {
        ["vars"] = ["s1", "s2"], ["dep"] = ["s1", "s2"], ["factor"] = ["g3"], ["label"] = ["id"], ["rows"] = ["sex"], ["cols"] = ["cat"],
        ["layer"] = [], ["ind"] = ["g3"], ["group"] = ["grp"], ["v1"] = ["s1", "s3"], ["v2"] = ["s2", "s1"], ["control"] = ["s3"],
        ["cov"] = ["s1", "s2"], ["cat"] = ["cat"], ["items"] = ["s1", "s2", "s3"], ["var"] = ["s1"], ["x"] = ["s1"], ["y"] = ["s2"],
    };

    private static readonly Dictionary<string, string> FieldValues = new()
    {
        ["target"] = "newvar", ["expr"] = "MEAN(s1, s2) + 1", ["map"] = "(1=10) (2 thru 3=20) (ELSE=COPY)", ["name"] = "newv", ["values"] = "1 2",
        ["cond"] = "s1 > 45", ["label"] = "Test label", ["pct"] = "10 90", ["ntiles"] = "", ["expvals"] = "", ["scale"] = "Test scale", ["domval"] = "M",
    };

    private static void Fill(DialogDef def, Values v, bool allChecks)
    {
        foreach (var box in def.Items.OfType<VarBox>())
        {
            string[] vars = (def.Command, box.Id) switch
            {
                (Cmd.AnalyzeLinear, "dep") => ["s2"],
                (Cmd.AnalyzeLinear, "ind") => ["s1", "s3"],
                (Cmd.AnalyzeBinaryLogistic, "dep") => ["y"],
                (Cmd.AnalyzeOneWayAnova, "dep") => ["s3"],
                (Cmd.AnalyzeUnivariate, "dep") => ["s3"],
                (Cmd.AnalyzeUnivariate, "fixed") => ["g3", "grp"],
                (Cmd.AnalyzeFactor, "vars") => ["s1", "s2", "s3"],
                (Cmd.TransformRecodeSame or Cmd.TransformCount, "vars") => ["cat", "g3"],
                (Cmd.TransformRecodeDifferent or Cmd.TransformAutoRecode, "var") => ["cat"],
                (Cmd.GraphsBar or Cmd.GraphsLine or Cmd.GraphsPie or Cmd.GraphsBoxplot, "cat") => ["g3"],
                (Cmd.GraphsBar or Cmd.GraphsLine or Cmd.GraphsPie, "var") => ["s1"],
                (Cmd.DataSplitFile, "vars") => ["grp"],
                (Cmd.DataSortCases, "vars") => ["grp", "s1"],
                (Cmd.DataWeightCases, "var") => ["cat"],
                (Cmd.AnalyzeMeans, "dep") => ["s1"],
                (Cmd.DataAggregate, "break") => ["grp"],
                (Cmd.DataAggregate, "summ") => ["s1", "s2"],
                (Cmd.TransformRank, "by") => ["grp"],
                (Cmd.DataTranspose, "names") => ["id"],
                (Cmd.DataMergeAddVariables, "key") => ["id"],
                (Cmd.DataRestructure, "vars") => ["s1", "s2", "s3"],
                (Cmd.DataRestructure, "keyvars") => ["id"],
                (Cmd.DataRestructure, "idx") => [],
                (Cmd.AnalyzeMultResponseFreq or Cmd.AnalyzeMultResponseCrosstabs, "vars") => ["g3", "cat"],
                (Cmd.AnalyzeKaplanMeier, "var") => ["s1"],
                (Cmd.AnalyzeKaplanMeier, "status") => ["y"],
                (Cmd.AnalyzeKaplanMeier, "factor") => ["grp"],
                (Cmd.AnalyzeRoc, "var") => ["y"],
                (Cmd.AnalyzeDiscriminant, "ind") => ["s1", "s2", "s3"],
                (Cmd.AnalyzeKMeans or Cmd.AnalyzeHierarchical, "vars") => ["s1", "s2", "s3"],
                (Cmd.DataDefineMrSets, "vars") => ["grp", "y"],
                (Cmd.AnalyzeMultinomial, "dep") => ["g3"],
                (Cmd.AnalyzeOrdinal, "dep") => ["cat"],
                (Cmd.AnalyzeMultinomial or Cmd.AnalyzeOrdinal, "factor") => ["grp"],
                (Cmd.AnalyzeMultinomial or Cmd.AnalyzeOrdinal, "cov") => ["s1"],
                (Cmd.AnalyzeWeightEstimation or Cmd.Analyze2Sls, "dep") => ["s2"],
                (Cmd.AnalyzeWeightEstimation or Cmd.Analyze2Sls, "ind") => ["s1"],
                (Cmd.AnalyzeWeightEstimation, "source") => ["s3"],
                (Cmd.Analyze2Sls, "inst") => ["s3"],
                (Cmd.AnalyzeLifeTables or Cmd.AnalyzeCox, "status") => ["y"],
                (Cmd.AnalyzeCox, "cov") => ["s2", "g3"],
                (Cmd.AnalyzeCox, "catv") => ["g3"],
                (Cmd.AnalyzeCox, "strata") => ["grp"],
                (Cmd.AnalyzeWeightedKappa or Cmd.AnalyzeFleissKappa, "vars") => ["g3", "cat"],
                (Cmd.AnalyzeProbit, "resp") => ["y"],
                (Cmd.AnalyzeProbit, "total") => ["cat"],
                (Cmd.AnalyzeProbit, "factor") => ["grp"],
                (Cmd.AnalyzeProbit, "cov") => ["s1"],
                (Cmd.AnalyzeRatio, "num") => ["s1"],
                (Cmd.AnalyzeRatio, "den") => ["s2"],
                (Cmd.AnalyzeQuantile, "dep") => ["s1"],
                (Cmd.AnalyzeQuantile, "factors") => ["g3"],
                (Cmd.AnalyzeQuantile, "covs") => ["s2"],
                (Cmd.AnalyzeGenlin, "dep") => ["s1"],
                (Cmd.AnalyzeGenlin, "trials") => [],
                (Cmd.AnalyzeGenlin, "factors") => ["g3"],
                (Cmd.AnalyzeGenlin, "covs") => ["s2"],
                (Cmd.AnalyzeSequenceCharts, "id") => [],
                (Cmd.AnalyzeLoglinModelSelection or Cmd.AnalyzeLoglinGeneral, "factors") => ["grp", "g3"],
                (Cmd.AnalyzeLoglinGeneral, "covs") => [],
                (Cmd.AnalyzeCorrespondence, "row") => ["g3"],
                (Cmd.AnalyzeCorrespondence, "col") => ["cat"],
                (Cmd.AnalyzeOlap, "vars") => ["s1"],
                (Cmd.AnalyzeOlap, "groups") => ["grp", "g3"],
                (Cmd.AnalyzeVarcomp, "dep") => ["y"],
                (Cmd.AnalyzeVarcomp, "fixed") => ["grp"],
                (Cmd.AnalyzeVarcomp, "random") => ["g3"],
                (Cmd.AnalyzeVarcomp, "covs") => [],
                (Cmd.AnalyzeMultivariate, "dep") => ["s1", "s2"],
                (Cmd.AnalyzeMultivariate, "fixed") => ["g3"],
                (Cmd.AnalyzeMultivariate, "cov") => [],
                (Cmd.AnalyzeNonlinear, "dep") => ["s2"],
                (Cmd.AnalyzeCustomTables, "rows") => ["g3", "s1"],
                (Cmd.AnalyzeCustomTables, "cols") => ["grp"],
                (Cmd.AnalyzeCustomTables, "layers") => [],
                (Cmd.AnalyzeMixedLinear, "dep") => ["s1"],
                (Cmd.AnalyzeMixedLinear, "factors") => ["grp"],
                (Cmd.AnalyzeMixedLinear, "covs") => ["s2"],
                (Cmd.AnalyzeMixedLinear, "subject") => ["g3"],
                (Cmd.AnalyzeMixedLinear, "rcovs") => [],
                (Cmd.AnalyzeMixedGeneralized, "tgt") => ["s1"],
                (Cmd.AnalyzeMixedGeneralized, "inputs") => ["grp", "s2"],
                (Cmd.AnalyzeMixedGeneralized, "subject") => ["g3"],
                (Cmd.AnalyzeMixedGeneralized, "reffects") => ["s2"],
                (Cmd.AnalyzeArima or Cmd.AnalyzeAreg, "dep") => ["s1"],
                (Cmd.AnalyzeArima, "indep") => [],
                (Cmd.AnalyzeAreg, "indep") => ["s2"],
                (Cmd.AnalyzeTree, "dep") => ["cat"],
                (Cmd.AnalyzeTree, "indep") => ["s1", "g3"],
                (Cmd.AnalyzeTwoStep, "cats") => ["g3"],
                (Cmd.AnalyzeTwoStep, "conts") => ["s1", "s2"],
                (Cmd.AnalyzeBayesRelated, "v1") => ["s1"],
                (Cmd.AnalyzeBayesRelated, "v2") => ["s2"],
                (Cmd.AnalyzeBayesBinomial, "vars") => ["sex"],
                (Cmd.AnalyzeBayesIndependent or Cmd.AnalyzeBayesRegression or Cmd.AnalyzeBayesAnova, "dep" or "vars") => ["s1"],
                (Cmd.AnalyzeBayesIndependent, "group") => ["grp"],
                (Cmd.AnalyzeBayesRegression, "covs") => ["s2"],
                (Cmd.AnalyzeBayesRegression, "factors") => [],
                (Cmd.AnalyzeBayesAnova, "factor") => ["g3"],
                (Cmd.AnalyzeRocAnalysis, "tests") => ["s1", "s2"],
                (Cmd.AnalyzeRocAnalysis, "state") => ["y"],
                (Cmd.AnalyzeRocAnalysis, "group") => [],
                (Cmd.AnalyzeKnn, "target") => ["g3"],
                (Cmd.AnalyzeKnn, "factors") => ["grp"],
                (Cmd.AnalyzeKnn, "covs") => ["s1", "s2"],
                (Cmd.AnalyzeMlp or Cmd.AnalyzeRbf, "dep") => ["g3"],
                (Cmd.AnalyzeMlp or Cmd.AnalyzeRbf, "factors") => ["grp"],
                (Cmd.AnalyzeMlp or Cmd.AnalyzeRbf, "covs") => ["s1", "s2"],
                (Cmd.AnalyzeAutoLinear, "target") => ["s3"],
                (Cmd.AnalyzeAutoLinear, "inputs") => ["s1", "s2", "g3"],
                (Cmd.AnalyzeMiPatterns or Cmd.AnalyzeMiImpute, "vars") => ["s1", "s2", "s3", "g3"],
                (Cmd.AnalyzeCatreg, "dep") => ["s3"],
                (Cmd.AnalyzeCatreg, "indep") => ["g3", "grp"],
                (Cmd.AnalyzeCatpca, "vars") => ["s1", "s2", "s3", "g3"],
                (Cmd.AnalyzeNaiveBayes, "target") => ["cat"],
                (Cmd.AnalyzeNaiveBayes, "factors") => ["grp"],
                (Cmd.AnalyzeNaiveBayes, "covs") => ["s1", "s2"],
                (Cmd.AnalyzeCsSelect, "strata") => ["grp"],
                (Cmd.AnalyzeCsSelect, "cluster") => ["g3"],
                (Cmd.AnalyzeCsSelect, "mos") => ["s2"],
                (Cmd.AnalyzeCsPrepare, "weight") => ["s1"],
                (Cmd.AnalyzeCsPrepare, "strata") => ["grp"],
                (Cmd.AnalyzeCsPrepare, "cluster") => ["g3"],
                (Cmd.AnalyzeCsPrepare, "inclprob") => [],
                (Cmd.AnalyzeCsFrequencies, "vars") => ["cat"],
                (Cmd.AnalyzeCsDescriptives, "vars") => ["s2", "s3"],
                (Cmd.AnalyzeCsCrosstabs, "rows") => ["cat"],
                (Cmd.AnalyzeCsCrosstabs, "col") => ["y"],
                (Cmd.AnalyzeCsRatios, "num") => ["s2"],
                (Cmd.AnalyzeCsRatios, "den") => ["s3"],
                (Cmd.AnalyzeCsGlm, "dep") => ["s2"],
                (Cmd.AnalyzeCsGlm, "factors") => ["cat"],
                (Cmd.AnalyzeCsGlm, "covs") => ["s3"],
                (Cmd.AnalyzeCsGlm, "emm") => ["cat"],
                (Cmd.AnalyzeCsLogistic, "dep") => ["y"],
                (Cmd.AnalyzeCsLogistic, "factors") => ["cat"],
                (Cmd.AnalyzeCsLogistic, "covs") => ["s3"],
                (Cmd.AnalyzeCsOrdinal, "dep") => ["cat"],
                (Cmd.AnalyzeCsOrdinal, "factors") => ["y"],
                (Cmd.AnalyzeCsOrdinal, "covs") => ["s2"],
                (Cmd.AnalyzeCsCox, "time") => ["s2"],
                (Cmd.AnalyzeCsCox, "start") => [],
                (Cmd.AnalyzeCsCox, "status") => ["y"],
                (Cmd.AnalyzeCsCox, "factors") => ["cat"],
                (Cmd.AnalyzeCsCox, "covs") => ["s3"],
                (Cmd.AnalyzeMca, "vars") => ["g3", "cat", "grp"],
                (Cmd.AnalyzeMca, "supp") => [],
                (Cmd.AnalyzeLoglinLogit, "dep") => ["grp"],
                (Cmd.AnalyzeLoglinLogit, "factors") => ["g3"],
                (Cmd.AnalyzeLoglinLogit, "covs") => [],
                (Cmd.AnalyzeBootstrap, "strata") => ["grp"],
                (_, "subpop") when def.Command.StartsWith("analyze.cs.", StringComparison.Ordinal) => ["sex"],
                _ => VarsById.TryGetValue(box.Id, out var x) ? x : ["s1"],
            };
            v.VarLists[box.Id] = [.. (box.Multi ? vars : vars.Take(1))];
        }
        foreach (var f in All(def.Items).OfType<Field>())
            if (FieldValues.TryGetValue(f.Id, out var val) && (f.Required || val != "" && v.S(f.Id) == "")) v.Set(f.Id, val);
        if (def.Command == Cmd.AnalyzeNparKInd) { v.Set("g1", "1"); v.Set("g2", "3"); }
        if (def.Command == Cmd.AnalyzeNonlinear) { v.Set("params", "a=1 b=0.5"); v.Set("expr", "a + b*s1"); }
        if (All(def.Items).OfType<Field>().Any(f => f.Id == "outfile")) {
            StatForge.App.Syntax.ForeignFileCommands.RegisterAll();
            string ext = def.Command == Cmd.FileExportExcel ? ".xlsx" : def.Command == Cmd.FileExportStata ? ".dta" : def.Command == Cmd.FileExportPortable ? ".por" : ".csv";
            v.Set("outfile", Path.Combine(Path.GetTempPath(), "sf_dialog_export" + ext));
        }
        if (All(def.Items).OfType<Field>().Any(f => f.Id == "plan"))
        {
            // Complex samples: a plan file for the sample data (weight s1, strata grp, clusters g3).
            string plan = Path.Combine(Path.GetTempPath(), $"sf_dialog_{def.Command}.csaplan").Replace('\\', '/');
            if (def.Command is not (Cmd.AnalyzeCsSelect or Cmd.AnalyzeCsPrepare))
                Run($"CSPLAN ANALYSIS /PLAN FILE='{plan}' /PLANVARS ANALYSISWEIGHT=s1 /DESIGN STRATA=grp CLUSTER=g3 /ESTIMATOR TYPE=WR.");
            v.Set("plan", plan);
        }
        if (def.Command == Cmd.DataCompareDatasets) { v.VarLists["ids"] = ["id"]; v.VarLists["vars"] = []; }
        if (All(def.Items).OfType<Field>().Any(f => f.Id == "file"))
        {
            v.Set("file", SampleSav.Value);
            StatForge.Stats.Session.FileLoader = StatForge.IO.Sav.SavReader.Read;
        }
        if (allChecks) foreach (var c in All(def.Items).OfType<Check>()) v.Set(c.Id, true);
    }

    private static IEnumerable<Ctl> All(IEnumerable<Ctl> items) =>
        items.SelectMany(i => i switch { Group g => All(g.Items), Sub s => All(s.Items), _ => [i] });

    [Theory]
    [MemberData(nameof(Dialogs))]
    public void PastedSyntaxRuns(string command)
    {
        var def = DialogDefinitions.All().Single(d => d.Command == command);
        foreach (bool allChecks in new[] { false, true })
        {
            // Every option of every radio button group, so all syntax variants are exercised.
            var radios = All(def.Items).OfType<Radio>().ToList();
            var variants = new List<Action<Values>> { _ => { } };
            foreach (var r in radios) foreach (var o in r.Options) variants.Add(v => v.Set(r.Id, o.Value));
            foreach (var variant in variants)
            {
                var ds = Sample();
                var v = AnalysisDialogs.Defaults(def);
                v.Dataset = ds;
                Fill(def, v, allChecks);
                variant(v);
                if (v.Fields.TryGetValue("rep", out var rep) && rep is "MEAN" or "SUM") { }
                if (def.Validate?.Invoke(v) is { } err) continue; // the dialog would refuse to run; nothing to check
                string syntax = def.Syntax(v);
                var doc = Run(syntax, ds);
                var problems = doc.Procedures.SelectMany(p => p.Items).OfType<OutputText>()
                    .Where(t => t.Kind == OutputTextKind.Warning && t.Text.Contains("not supported", StringComparison.OrdinalIgnoreCase)).Select(t => t.Text).ToList();
                Assert.True(problems.Count == 0, syntax + "\n" + string.Join("\n", problems));
            }
        }
    }

    /// <summary>The complex samples model dialogs accept their filled-in defaults, so <see cref="PastedSyntaxRuns"/> really runs them.</summary>
    [Theory]
    [InlineData(Cmd.AnalyzeCsGlm)]
    [InlineData(Cmd.AnalyzeCsLogistic)]
    [InlineData(Cmd.AnalyzeCsOrdinal)]
    [InlineData(Cmd.AnalyzeCsCox)]
    public void ComplexSamplesModelDialogsValidate(string command)
    {
        var def = DialogDefinitions.All().Single(d => d.Command == command);
        foreach (bool allChecks in new[] { false, true })
        {
            var v = AnalysisDialogs.Defaults(def);
            v.Dataset = Sample();
            Fill(def, v, allChecks);
            Assert.Null(def.Validate?.Invoke(v));
            Assert.Contains("DOMAIN VARIABLE=sex('M')", def.Syntax(v));
        }
    }

    /// <summary>Multiple correspondence, logit loglinear and bootstrap dialogs accept their filled-in defaults and run.</summary>
    [Theory]
    [InlineData(Cmd.AnalyzeMca, "Discrimination Measures")]
    [InlineData(Cmd.AnalyzeLoglinLogit, "Goodness-of-Fit Tests")]
    [InlineData(Cmd.AnalyzeBootstrap, "Bootstrap for Descriptive Statistics")]
    public void CategoriesDialogsValidateAndRun(string command, string table)
    {
        var def = DialogDefinitions.All().Single(d => d.Command == command);
        var v = AnalysisDialogs.Defaults(def);
        v.Dataset = Sample();
        Fill(def, v, false);
        if (command == Cmd.AnalyzeBootstrap) v.Set("samples", "20");
        Assert.Null(def.Validate?.Invoke(v));
        string syntax = def.Syntax(v) + (command == Cmd.AnalyzeBootstrap ? "\nDESCRIPTIVES VARIABLES=s1." : "");
        var doc = Run(syntax, Sample());
        Assert.Contains(doc.Procedures.SelectMany(p => p.Items).OfType<PivotTable>(), t => t.Title == table);
    }

    /// <summary>The dialog window lays out variable boxes only at the top level; nested ones would never be shown.</summary>
    [Fact]
    public void VariableBoxesAreTopLevel()
    {
        var nested = DialogDefinitions.All()
            .SelectMany(d => d.Items.Where(i => i is Group or Sub).SelectMany(i => All([i])).OfType<VarBox>().Select(b => $"{d.Command}:{b.Id}"))
            .ToList();
        Assert.True(nested.Count == 0, string.Join(", ", nested));
    }

    [Fact]
    public void SelectCasesFilterSetsFilterVariable()
    {
        var def = DialogDefinitions.All().Single(d => d.Command == Cmd.DataSelectCases);
        var v = AnalysisDialogs.Defaults(def);
        v.Set("mode", "IF");
        v.Set("cond", "s1 > 50");
        var ds = Sample();
        var doc = new OutputDocument();
        var session = new StatForge.Stats.Session(new StatForge.Core.Data.DataEditor(ds), doc);
        session.Run(def.Syntax(v));
        Assert.Equal("filter_$", session.FilterVariable?.Name);
        int selected = Enumerable.Range(0, ds.CaseCount).Count(session.IsSelected);
        int expected = Enumerable.Range(0, ds.CaseCount).Count(r => ds.GetNumeric(ds["s1"])[r] > 50);
        Assert.Equal(expected, selected);
    }
}

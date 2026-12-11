namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// Complex samples: plan files (CSPLAN), sample selection (CSSELECT) and design-based descriptive statistics and tables
/// (CSDESCRIPTIVES, CSTABULATE) with Taylor-linearization variance estimation.
/// </summary>
public static class CsCommands
{
    public static void RegisterAll()
    {
        Session.Register("CSPLAN", "Complex Samples Plan", CsPlanCommand.Run);
        Session.Register("CSPLAN SAMPLE", "Complex Samples Plan", CsPlanCommand.Run);
        Session.Register("CSPLAN ANALYSIS", "Complex Samples Plan", CsPlanCommand.Run);
        Session.Register("CSPLAN VIEW", "Complex Samples Plan", CsPlanCommand.Run);
        Session.Register("CSSELECT", "Complex Samples Selection", CsSelect.Run);
        Session.Register("CSDESCRIPTIVES", "Complex Samples Descriptives", CsDescriptives.Run);
        Session.Register("CSTABULATE", "Complex Samples Tabulate", CsTab.Run);
    }
}

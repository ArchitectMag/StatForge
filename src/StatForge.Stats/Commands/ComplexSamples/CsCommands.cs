namespace StatForge.Stats.Commands.ComplexSamples;

/// <summary>
/// Complex samples: plan files (CSPLAN), sample selection (CSSELECT) and design-based descriptive statistics and tables
/// (CSDESCRIPTIVES, CSTABULATE) and regression models (CSGLM, CSLOGISTIC, CSORDINAL, CSCOXREG) with
/// Taylor-linearization variance estimation.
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
        Session.Register("CSGLM", "Complex Samples General Linear Model", CsModelCommands.Glm);
        Session.Register("CSLOGISTIC", "Complex Samples Logistic Regression", CsModelCommands.Logistic);
        Session.Register("CSORDINAL", "Complex Samples Ordinal Regression", CsModelCommands.Ordinal);
        Session.Register("CSCOXREG", "Complex Samples Cox Regression", CsModelCommands.Cox);
    }
}

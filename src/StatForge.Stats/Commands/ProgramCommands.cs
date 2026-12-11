using StatForge.Stats.Syntax;

namespace StatForge.Stats.Commands;

/// <summary>
/// Commands that only work as part of a block the session collects first: DEFINE (macros), INPUT PROGRAM and its
/// statements, FILE TYPE and RECORD TYPE. Reaching one of these handlers means the command stood on its own.
/// </summary>
public static class ProgramCommands
{
    public static void RegisterAll()
    {
        static Action<Session, Command, Core.Output.OutputProcedure> Inside(string name, string block) =>
            (_, _, _) => throw new SyntaxException($"{name} is only valid inside {block}.");
        Session.Register("DEFINE", "Define", (_, _, _) => throw new SyntaxException("DEFINE has no matching !ENDDEFINE."), silent: true);
        Session.Register("INPUT PROGRAM", "Input Program", (_, _, _) => throw new SyntaxException("INPUT PROGRAM has no matching END INPUT PROGRAM."), silent: true);
        Session.Register("FILE TYPE", "File Type", (_, _, _) => throw new SyntaxException("FILE TYPE has no matching END FILE TYPE."), silent: true);
        Session.Register("END INPUT PROGRAM", "End Input Program", Inside("END INPUT PROGRAM", "INPUT PROGRAM"), silent: true);
        Session.Register("END CASE", "End Case", Inside("END CASE", "INPUT PROGRAM … END INPUT PROGRAM"), silent: true);
        Session.Register("END FILE", "End File", Inside("END FILE", "INPUT PROGRAM … END INPUT PROGRAM"), silent: true);
        Session.Register("REREAD", "Reread", Inside("REREAD", "INPUT PROGRAM … END INPUT PROGRAM"), silent: true);
        Session.Register("REPEATING DATA", "Repeating Data", Inside("REPEATING DATA", "INPUT PROGRAM … END INPUT PROGRAM"), silent: true);
        Session.Register("RECORD TYPE", "Record Type", Inside("RECORD TYPE", "FILE TYPE … END FILE TYPE"), silent: true);
        Session.Register("END FILE TYPE", "End File Type", Inside("END FILE TYPE", "FILE TYPE"), silent: true);
        Session.Register("LEAVE", "Leave", (_, _, _) => throw new SyntaxException(
            "LEAVE is supported inside INPUT PROGRAM. StatForge runs each transformation immediately, so for running totals use CREATE with CSUM, or LAG()."), silent: true);
    }
}

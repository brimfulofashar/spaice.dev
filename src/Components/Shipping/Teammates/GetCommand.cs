using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>The command that gets what others sent to GitHub.</summary>
[Part]
public sealed class GetCommand(AppData data, Solutions solutions, CommandLog log, Teammates teammates) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(425, "get", "", "Get what others have sent to GitHub: their features, releases and tasks", CmdGet),
    ];

    private Task CmdGet(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return Done; }
        if (!teammates.CanGet(p)) { log.Err(p.Remote is null ? "Set the project's GitHub repository in its settings first." : "Wait for the work in progress to finish."); return Done; }
        return teammates.Ask(p);
    }
}

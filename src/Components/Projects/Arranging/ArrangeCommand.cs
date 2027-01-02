using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Projects;

/// <summary>The command that has a project's code moved into a folder for each feature.</summary>
[Part]
public sealed class ArrangeCommand(AppData data, Solutions solutions, Workers workers, CommandLog log, Arranging arranging) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(125, "arrange", "[now | not]", "For a project that is to be built the way spaice is: now has the agent move the code there into a folder for each feature, in one task on main; not leaves it where it is", CmdArrange, _ => ["now", "not"]),
    ];

    private Task CmdArrange(string args)
    {
        if (solutions.Proj(data.U.Project) is not { } p) { log.Err("Pick a project first."); return Done; }
        if (Ways.Of(p) != Ways.LikeSpaice) { log.Err("Only for a project that is built the way spaice is: /project way spaice"); return Done; }
        var state = arranging.StateOf(p);
        switch (args.Trim().ToLowerInvariant())
        {
            case "now" when state == Arranged.Open: return arranging.Begin(p) ?? Done;
            case "not" when state == Arranged.Open:
                arranging.Leave(p);
                log.Out("The code stays where it is. What is new is built the way spaice is.");
                return Done;
            case "" or "now" or "not":
                log.Out(state switch
                {
                    Arranged.Open => Arranging.OpenText(p, workers.CurrentAgent.Name) + "\n/arrange now moves it; /arrange not leaves it.",
                    Arranged.Moving => arranging.Holds(p, null)!.Text,
                    _ => "There is nothing to move: the code is in place, was left where it is, or the features have work already, which keeps the code they start from as it is.",
                });
                return Done;
            default:
                log.Err("/arrange [now | not]");
                return Done;
        }
    }
}

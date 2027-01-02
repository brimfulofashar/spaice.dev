using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>The command for all work.</summary>
[Part]
public sealed class JobCommands(AppData data, CommandLog log, AgentTurns agents, JobList jobs, Navigation go, AllWork work) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(590, "jobs", "[<number> | open | close | clear | most <n>]", "List all work: what agents are on, what waits and for whom, and what waits for you; with a number, go to it; open shows the list in a drawer and close shuts it; clear drops the ended ones; most says how many agents may work at once", CmdJobs, _ => [.. work.Work().Select(w => w.Number.ToString()), work.WorkOpen ? "close" : "open", "clear", "most "]),
    ];

    /// <summary>/jobs: lists all work, goes to one of them, opens or closes the drawer with them, drops the reports of what ended, or says how many agents may work at once.</summary>
    private Task CmdJobs(string args)
    {
        var a = args.Trim();
        if (a.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            jobs.ForgetEnded();
            data.Refresh();
        }
        else if (a.Split(' ')[0].Equals("most", StringComparison.OrdinalIgnoreCase)) CmdMost(a["most".Length..].Trim());
        else if (a.Length == 0) log.Out(work.WorkLines() is { Length: > 0 } lines ? lines : AllWork.NoWork);
        else if (a.Equals("open", StringComparison.OrdinalIgnoreCase)) work.ShowWork(true);
        else if (a.Equals("close", StringComparison.OrdinalIgnoreCase)) work.ShowWork(false);
        else if (work.Numbered(a) is { } t)
        {
            // The drawer would lie over what the user goes to see.
            work.ShowWork(false);
            go.GoTo(t);
        }
        return Done;
    }

    /// <summary>/jobs most: how many agents may work at once.</summary>
    private void CmdMost(string args)
    {
        if (args.Length == 0) { log.Out($"{Plural(data.U.AtOnce, "agent")} may work at once; further prompts wait for their turn. /jobs most <number> changes it."); return; }
        if (!int.TryParse(args, out var most) || most is < 1 or > AgentTurns.MostAtOnce) { log.Err($"/jobs most <number>, from 1 to {AgentTurns.MostAtOnce}."); return; }
        data.U.AtOnce = most;
        agents.NextTurns();
        log.Out($"{Plural(most, "agent")} may work at once.");
    }
}

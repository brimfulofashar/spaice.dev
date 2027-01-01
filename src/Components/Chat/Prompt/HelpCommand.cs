using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Chat;

/// <summary>The command that says what there is to type.</summary>
[Part]
public sealed class HelpCommand(CommandLog log, Workers workers, PromptLine prompt, CommandList commands) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(0, "help", "[command]", "List the commands, or explain one", CmdHelp, _ => commands.All.Select(c => c.Name)),
    ];

    private Task CmdHelp(string args)
    {
        var name = args.Trim().TrimStart('/');
        if (name.Length > 0)
        {
            if (commands.Find(name.Replace("spaice:", "").ToLowerInvariant()) is { } c) log.Out(("/" + c.Name + " " + c.Args).TrimEnd() + "\n" + c.Help + ".");
            else if (prompt.IsAgentCommand(name)) log.Out($"/{name} is the agent's own command: it goes to the agent as the task's next prompt.");
            else if (workers.CurrentAgent.NotFromHere(name) is { } why) log.Err(why);
            else if (prompt.MayHave(name)) log.Out($"spaice has no /{name}. If {workers.CurrentAgent.InText} does, it goes to it as the task's next prompt.");
            else log.Err($"There's no command /{name}.");
            return Done;
        }
        var sb = new StringBuilder();
        sb.AppendLine("Plain text goes to the agent. /command runs one of these; !command runs one of the project's allowed commands.");
        sb.AppendLine("Chain commands with ; to run them in order, e.g. /cd /Banner; /tick; /publish. A command that fails stops the rest.");
        foreach (var c in commands.All) sb.AppendLine($"  {("/" + c.Name + " " + c.Args).TrimEnd(),-34} {c.Help}");
        if (prompt.AgentCommands.Count > 0)
            sb.AppendLine("The agent's own commands go to it as a prompt: " + string.Join(" ", prompt.AgentCommands.Select(c => "/" + c))
                          + (workers.CurrentAgent.OfferedCommands is null ? "\nWhere both have a name, the agent's wins: /spaice:<name> runs spaice's."
                              : $"\nSo does any other /command spaice doesn't have, such as one of your {workers.CurrentAgent.Name} skills."));
        sb.Append("Keys: Enter sends · Shift+Enter new line · ↑ ↓ history · Ctrl+R searches it · Tab completes · Esc stops · Alt+1 goes to the prompt · Alt+2–5 show a blade");
        log.Out(sb.ToString());
        return Done;
    }
}

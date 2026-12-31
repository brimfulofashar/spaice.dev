using System.Text.RegularExpressions;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>
/// What a task is called. Until it has a name its title is the first line of its prompt, which stays on this computer
/// (<see cref="WorkTask.PublicName"/>). Its agent names it: with its plan, which nobody sees, or else with its first reply.
/// </summary>
public static partial class TaskNames
{
    /// <summary>What a name is, for whoever is asked for one.</summary>
    public const string Rule = "what it comes to in at most eight words, like the subject line of a commit. Others may read the name without seeing the request, " +
                               "so leave out the names of people and customers, addresses, passwords, keys and anything else that looks private";

    /// <summary>Asks for a name with a reply that is for the user.</summary>
    public const string Ask = "This task has no name yet. Begin your first reply with a line of its own, “Task name: ” and the name: " + Rule + ". The user doesn't see that line.";

    [GeneratedRegex(@"\A\s*[*_`]*Task name:[*_`]*[ \t]*(?<name>[^\r\n]+?)[ \t]*(?:\r?\n|\z)|(?:\A|\n)[ \t]*[*_`]*Task name:[*_`]*[ \t]*(?<name>[^\r\n]+?)\s*\z", RegexOptions.IgnoreCase)]
    private static partial Regex Line();

    /// <summary>A name as an agent gave it, on one line and without what it put around it; null when there is none.</summary>
    public static string? Clean(string? name) => OneLine(name ?? "", 80).Trim('*', '_', '`', '"', '“', '”', ' ').TrimEnd('.') is { Length: > 0 } clean ? clean : null;

    /// <summary>Takes the name out of what an agent said, for the task if it has none yet, and returns the rest.</summary>
    public static string Take(WorkTask t, string said)
    {
        if (Line().Match(said) is not { Success: true } line || Clean(line.Groups["name"].Value) is not { } name) return said;
        if (t.Unnamed) t.Call(name);
        var rest = said.Remove(line.Index, line.Length).Trim();
        // An answer that is nothing else, to someone who asked for it.
        return rest.Length == 0 && name != t.Title ? said : rest;
    }
}

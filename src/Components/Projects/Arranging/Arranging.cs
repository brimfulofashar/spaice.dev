using System.Text;
using System.Text.RegularExpressions;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Features;
using spaice.dev.Tasks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Projects;

/// <summary>How far the code of a project that is to be built the way spaice is has got into a folder for each feature.</summary>
public enum Arranged { Settled, Open, Moving }

/// <summary>
/// Has an agent move a project's code into a folder for each feature: one task on main, recorded there, after which the
/// features start from the code as it is then. That only works while no feature has work of its own, so until the user has
/// had it done, or has left the code where it is, the features take no work.
/// </summary>
[Part]
public sealed partial class Arranging(AppData data, Notices notices, Solutions solutions, Tree tree, TaskBook book, Workers workers, Navigation go, FeatureEdits features, Prompts prompts)
    : IHoldsWork, IBriefs, IFollowsTasks
{
    private const string Settled = "done";

    public const string Title = "Move each feature into a folder of its own";

    private const string Prompt =
        """
        Move this solution's code so that each feature has a folder of its own, the way it is to be built from now on. The features and the files that belong to each are listed in what you were told.

        - What the program does stays exactly as it is: no new behaviour, no new packages, and nothing left out. Move code, and split a file that holds the code of several features.
        - Put what several features need into the feature it belongs to, or into one of its own for that. Let features use each other only through the little each one offers, and never in a circle.
        - Keep what starts the program where it is found today (scripts, settings, the main file), and change in it only what the new places need. Imports, build files, tests and paths in scripts have to follow.
        - Say at the end what you couldn't separate, and why.
        """;

    public Arranged StateOf(Project p)
    {
        if (Ways.Of(p) != Ways.LikeSpaice || p.Arranged == Settled || solutions.Sol(p.Id) is not { } s) return Arranged.Settled;
        if (Safely(() => s.Working.Count > 0 || s.StartFiles().Count == 0, true)) return Arranged.Settled;
        if (book.Task(p.Arranged) is not { } t) return Arranged.Open;
        return !IsRecorded(t) || Safely(() => s.Ahead, null) is not null ? Arranged.Moving : Arranged.Settled;
    }

    private static bool IsRecorded(WorkTask t) => t is { Done: true, Recordings.Count: > 0 };

    /// <summary>Whether it is known which files belong to which features: without that there is nothing to go by.</summary>
    public static bool IsMapped(Project p) => p.Files.Count > 0;

    /// <summary>Has the agent begin, in a task on main. Null when it can't: why is told.</summary>
    public Task? Begin(Project p)
    {
        if (StateOf(p) != Arranged.Open || solutions.Sol(p.Id) is not { } s) return null;
        if (!IsMapped(p)) { notices.Fail(Unmapped); return null; }
        if (workers.AtWork(p.Id) is { } busy) { notices.Fail(busy); return null; }
        var t = new WorkTask { Id = NewId("t-"), Node = Tree.NodeId(p.Id, s.Trunk), Title = Title, Time = Now, Works = true };
        data.D.Tasks.Add(t);
        p.Arranged = t.Id;
        go.GoTo(t);
        if (prompts.Start(Prompt) is { } run) return run;
        data.D.Tasks.Remove(t);
        p.Arranged = null;
        go.SelectNode(t.Node);
        return null;
    }

    /// <summary>The code stays where it is: only what is new is built the other way.</summary>
    public void Leave(Project p)
    {
        if (StateOf(p) != Arranged.Open) return;
        p.Arranged = Settled;
        data.Commit();
    }

    // ---------- what is said ----------

    public const string Unmapped = "It isn't known yet which files belong to which feature. Plan the project's features first, with Plan features… on main (/project plan).";

    public static string OpenText(Project p, string agent)
        => "This project is to be built the way spaice is, and its code isn't in a folder for each feature yet. "
           + (IsMapped(p) ? $"{agent} can move it there now, in one task on main: what the program does stays the same. Look at the result and test it, then mark the task as done, and the features start from it." : Unmapped)
           + " Or leave the code where it is, and have only new work built that way.";

    // ---------- while it isn't settled ----------

    public Problem? Holds(Project p, WorkTask? t) => t?.Id == p.Arranged && t is not null ? null : StateOf(p) switch
    {
        Arranged.Open => new Problem("First decide on main whether the code there is moved into a folder for each feature: work in features would be in the way of that.", "Go to main", () => ToMain(p)),
        Arranged.Moving when book.Task(p.Arranged) is { } moving => IsRecorded(moving)
            ? new Problem("The code has its new places on main, but the features don't start from them yet.", "Start from main", () => _ = features.StartFromMain(p.Id))
            : new Problem($"The code is being moved into a folder for each feature, in “{moving.Title}” on main. Mark that task as done first, or reject it.", "Open that task", () => go.GoTo(moving)),
        _ => null,
    };

    private void ToMain(Project p) => go.SelectNode(tree.RootOf(p.Id)?.Id);

    /// <summary>The features and their files, and how to say where the code is afterwards.</summary>
    public IEnumerable<BriefSection> Brief(WorkTask t, string? copy)
    {
        if (solutions.Proj(t.Project) is not { } p || p.Arranged != t.Id || solutions.Sol(p.Id) is not { } s) yield break;
        var names = Safely(() => s.WorkFeatures().Select(f => f.Name).Order(StringComparer.Ordinal).ToList(), []);
        var (purposes, files) = (new Dictionary<string, string>(p.Purposes), p.Files.ToDictionary(x => x.Key, x => x.Value.ToList()));
        yield return new(5, _ => About(names, purposes, files));
    }

    private static string About(List<string> names, Dictionary<string, string> purposes, Dictionary<string, List<string>> files)
    {
        var sb = new StringBuilder("The features, what each is for, and the files and folders that mainly belong to it:").AppendLine();
        AppendFitting(sb, names.Select(f => $"- /{f}: {OneLine(purposes.GetValueOrDefault(f) ?? "no purpose given", 200)}"
            + (files.GetValueOrDefault(f) is { Count: > 0 } has ? $" Files: {string.Join(", ", has.Take(20))}{(has.Count > 20 ? $" and {has.Count - 20} more" : "")}" : " No files yet.")), 9_000, n => $"- and {Plural(n, "more feature")}.");
        sb.AppendLine("A feature with no files yet gets no folder. End your reply with where the code of each feature is now, its folders and any single files, one feature on a line, like this:")
          .AppendLine("```folders")
          .AppendLine($"/{names.FirstOrDefault() ?? "Orders"}: src/Orders/, web/src/Orders/")
          .Append("```");
        return sb.ToString();
    }

    [GeneratedRegex(@"```folders[ \t]*\r?\n(?<in>.*?)```", RegexOptions.Singleline)]
    private static partial Regex Folders();

    /// <summary>Where a reply says the code of each feature is now; null when it doesn't.</summary>
    public static Dictionary<string, List<string>>? FoldersIn(string? reply, IReadOnlyCollection<string> features)
    {
        if (reply is null || Folders().Matches(reply).LastOrDefault() is not { } block) return null;
        var found = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var line in block.Groups["in"].Value.Split('\n'))
        {
            if (line.IndexOf(':') is not (> 0 and var at)) continue;
            var name = line[..at].Trim().TrimStart('-', ' ').Trim('`', '/');
            if (features.FirstOrDefault(f => f.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } feature) continue;
            var paths = line[(at + 1)..].Split(',').Select(FileOwners.Clean).OfType<string>().Distinct().ToList();
            if (paths.Count > 0) found[feature] = paths;
        }
        return found.Count > 0 ? found : null;
    }

    // ---------- once it is recorded ----------

    /// <summary>The features start from the code as it is now, and have the files where they are now.</summary>
    private async Task StartFromHere(WorkTask t, Project p, Solution s)
    {
        var names = Safely(() => s.WorkFeatures().Select(f => f.Name).ToList(), []);
        var said = t.Messages.Where(m => m.Who == "claude").Reverse().Select(m => FoldersIn(m.Text, names)).FirstOrDefault(x => x is not null);
        if (said is not null) p.Files = said;
        await features.StartFromMain(p.Id);
        if (StateOf(p) != Arranged.Settled) return;   // why is told, and the features' blade has the button for it
        p.Arranged = Settled;
        if (said is null) notices.Problem = new Problem("The features start from the code in its new places. The agent didn't say which folders belong to which feature: Plan features… on main finds out.");
        data.Commit();
    }

    async Task IFollowsTasks.Settled(WorkTask t)
    {
        if (solutions.Proj(t.Project) is not { } p || p.Arranged != t.Id || solutions.Sol(p.Id) is not { } s) return;
        if (IsRecorded(t)) await StartFromHere(t, p, s);
        else if (t.Done) Forget(t);
    }

    public void Rejected(WorkTask t) => Forget(t);

    public void Removed(WorkTask t) => Forget(t);

    /// <summary>Nothing came of it: the user is asked again.</summary>
    private void Forget(WorkTask t)
    {
        if (solutions.Proj(t.Project) is { } p && p.Arranged == t.Id) p.Arranged = null;
    }
}

using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Changes;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>
/// The chat on main: questions about the project as a whole. main holds only releases, so the agent reads and changes
/// nothing there. A question is kept as a task on main, with its conversation; it has no edits and records nothing.
/// </summary>
[Part]
public sealed class Questions(AppData data, Activity activity, Notices notices, Tree tree, Workers workers, AgentTurns agents, Period period, ReadingCopies copies,
    JobList jobs)
{
    /// <summary>Asks the agent something about the project, starting a conversation or going on with the picked one.</summary>
    public Task Question(WorkTask? task, FeatureNode main, Project p, Solution s, string text)
    {
        period.StretchPeriodToNow();
        if (task is null)
        {
            data.D.Tasks.Add(task = new WorkTask { Id = NewId("t-"), Node = main.Id, Title = TitleOf(text), Unnamed = true, Time = Now });
            data.U.Task = task.Id;
            data.U.File = data.U.Version = data.U.Compare = null;
        }
        task.Say("you", text);
        var cancel = activity.Runs(task.Id);
        jobs.JobStarts(task);
        notices.Problem = null;
        data.Commit();
        return Answer(task, p, s, text, cancel);
    }

    private async Task Answer(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var agent = workers.AgentOf(task);
        var fresh = task.Session is null;
        AgentResult result;
        try
        {
            // The folder may hold a feature's version of the files; the question is about the project.
            var copy = s.Head.Length > 0 && !s.IsTrunk(s.Head) ? copies.CopyFolder(p.Id, s.Trunk) : null;
            var brief = QuestionBrief(p, s, copy) + (task.Unnamed ? "\n\n" + TaskNames.Ask : "");
            if (copy is not null) await Task.Run(() => s.ExportStart(copy, trunk: true));
            result = cancel.IsCancellationRequested ? new AgentResult(task.Session, null, "Stopped.")
                : await agents.Ask(agent, p, new AgentRequest(p.Folder, text, task.Session, [], AgentMode.ReadOnly, System: brief, Read: copy, Keep: true), agents.Shows(task, agent), cancel.Token);
        }
        catch (Exception ex)
        {
            result = new AgentResult(task.Session, null, ex.Message);
        }
        var stopped = cancel.IsCancellationRequested;
        activity.Ran(task.Id);
        if (fresh && result is { Error: not null, Reply: null }) task.ForgetSession();
        else task.KeepSession(agent.Id, result.Session);
        if (result.Reply is { Length: > 0 } whole && TaskNames.Take(task, whole) is var reply) task.Answered(reply, reply);
        if (result.Error is { } error) task.Say("error", error);
        jobs.JobEnds(task, stopped ? null : result.Error is null ? JobEnd.Answered : JobEnd.Problem);
        data.Commit();
    }

    /// <summary>What the agent knows before it answers: the project's description and its features, with their files.</summary>
    private string QuestionBrief(Project p, Solution s, string? copy)
    {
        var sb = new StringBuilder()
            .AppendLine($"You answer questions about the solution {p.Name} for its author. Only read: change nothing, and don't offer to. Work on the code happens in the solution's features, in tasks of their own.");
        if (p.Purposes.GetValueOrDefault(s.Trunk) is { Length: > 0 } about) sb.AppendLine().AppendLine("Its author describes it like this: " + OneLine(about, 2_000));
        if (copy is not null) sb.AppendLine().AppendLine($"The folder you are in shows the feature /{s.Head} at the moment. The solution as released is in {copy}: read it there.");
        var nodes = tree.Subtree(Tree.NodeId(p.Id, s.Trunk)).Skip(1).Select(id => tree.Node(id)!).ToList();
        if (nodes.Count == 0) sb.AppendLine().AppendLine("It has no features yet.");
        else
        {
            sb.AppendLine().AppendLine("Its features:");
            AppendFitting(sb, nodes.Select(n => $"- /{n.Feature}: {OneLine(tree.PurposeOf(n) ?? "no purpose given", 200)}"
                + (p.Files.GetValueOrDefault(n.Feature) is { Count: > 0 } files ? $" Files: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}" : "")), Briefs.BriefLimit - 3_000, n => $"- and {Plural(n, "more feature")}.");
        }
        return sb.AppendLine().AppendLine("Asked for features, suggest them as a short tree with a sentence each. " + Rules.TreeRules + " Their author makes them with “Plan features…” on main (/project plan), which goes on from this conversation.")
            .AppendLine().Append("Keep replies short and to the point.").ToString();
    }
}

using System.Text;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>
/// The chat on main: questions about the project as a whole. main holds only releases, so the agent reads and changes
/// nothing there. A question is kept as a task on main, with its conversation; it has no edits and records nothing.
/// </summary>
public sealed partial class WorkspaceStore
{
    /// <summary>Whether a task is a question asked on main, not work.</summary>
    public bool IsQuestion(WorkTask t) => Sol(ProjectOf(t)) is { } s && s.IsTrunk(FeatureOf(t));

    /// <summary>Asks the agent something about the project, starting a conversation or going on with the picked one.</summary>
    private Task Question(WorkTask? task, FeatureNode main, Project p, Solution s, string text)
    {
        StretchPeriodToNow();
        if (task is null)
        {
            D.Tasks.Add(task = new WorkTask { Id = NewId("t-"), Node = main.Id, Title = TitleOf(text), Time = Now });
            U.Task = task.Id;
            U.File = U.Version = U.Compare = null;
        }
        Say(task, "you", text);
        var cancel = new CancellationTokenSource();
        _running[task.Id] = cancel;
        JobStarts(task);
        Problem = null;
        Commit();
        return Answer(task, p, s, text, cancel);
    }

    private async Task Answer(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var ui = SynchronizationContext.Current;
        var agent = AgentOf(task);
        var fresh = task.Session is null;
        void OnEvent(AgentEvent e) => Post(ui, () =>
        {
            switch (e.Kind)
            {
                case "session": KeepSession(task, agent, e.Text); break;
                case "text": Say(task, "step", e.Text); break;
                case "tool": Say(task, "tool", e.Text); break;
                case "commands": SetAgentCommands(e.Text); break;
            }
            CommitSoon();
        });
        AgentResult result;
        try
        {
            // The folder may hold a feature's version of the files; the question is about the project.
            var copy = s.Head.Length > 0 && !s.IsTrunk(s.Head) ? CopyFolder(p.Id + "-main") : null;
            var brief = QuestionBrief(p, s, copy);
            if (copy is not null) await System.Threading.Tasks.Task.Run(() => s.ExportStart(copy, trunk: true));
            result = cancel.IsCancellationRequested ? new AgentResult(task.Session, null, "Stopped.")
                : await Ask(agent, p, new AgentRequest(p.Folder, text, task.Session, [], AgentMode.ReadOnly, System: brief, Read: copy, Keep: true), OnEvent, cancel.Token);
        }
        catch (Exception ex)
        {
            result = new AgentResult(task.Session, null, ex.Message);
        }
        var stopped = cancel.IsCancellationRequested;
        _running.Remove(task.Id);
        cancel.Dispose();
        if (fresh && result is { Error: not null, Reply: null }) task.Session = task.Agent = null;
        else KeepSession(task, agent, result.Session);
        if (result.Reply is { Length: > 0 } reply)
        {
            task.Reply = reply;
            if (task.Messages.LastOrDefault(m => m.Who is "step" or "claude") is { Who: "step" } last && last.Text.Trim() == reply.Trim()) last.Who = "claude";
            else Say(task, "claude", reply);
        }
        if (result.Error is { } error) Say(task, "error", error);
        JobEnds(task, stopped ? null : result.Error is null ? JobEnd.Answered : JobEnd.Problem);
        Commit();
    }

    /// <summary>What the agent knows before it answers: the project's description and its features, with their files.</summary>
    private string QuestionBrief(Project p, Solution s, string? copy)
    {
        var sb = new StringBuilder()
            .AppendLine($"You answer questions about the solution {p.Name} for its author. Only read: change nothing, and don't offer to. Work on the code happens in the solution's features, in tasks of their own.");
        if (p.Purposes.GetValueOrDefault(s.Trunk) is { Length: > 0 } about) sb.AppendLine().AppendLine("Its author describes it like this: " + OneLine(about, 2_000));
        if (copy is not null) sb.AppendLine().AppendLine($"The folder you are in holds the feature /{s.Head} at the moment. The solution as released is in {copy}: read it there.");
        var nodes = Subtree(NodeId(p.Id, s.Trunk)).Skip(1).Select(id => Node(id)!).ToList();
        if (nodes.Count == 0) sb.AppendLine().AppendLine("It has no features yet.");
        else
        {
            sb.AppendLine().AppendLine("Its features:");
            AppendFitting(sb, nodes.Select(n => $"- /{n.Feature}: {OneLine(PurposeOf(n) ?? "no purpose given", 200)}"
                + (p.Files.GetValueOrDefault(n.Feature) is { Count: > 0 } files ? $" Files: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}" : "")), BriefLimit - 3_000, n => $"- and {Plural(n, "more feature")}.");
        }
        return sb.AppendLine().AppendLine("Asked for features, suggest them as a short tree with a sentence each. " + TreeRules + " Their author makes them with “Plan features…” on main (/project plan), which goes on from this conversation.")
            .AppendLine().Append("Keep replies short and to the point.").ToString();
    }
}

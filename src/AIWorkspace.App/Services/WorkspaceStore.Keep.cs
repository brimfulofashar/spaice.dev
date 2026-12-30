using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>
/// ChangeGraph keeps the tasks with the repository: each task's name, the agent's reply to each recording, what the files
/// are for, and the chat. Names, replies and purposes go to GitHub with every push, so a clone has them; a chat stays on
/// this computer until it is shared. What is only the app's own (which task is open, the agent's session, plans) stays in
/// its data file.
/// </summary>
public sealed partial class WorkspaceStore
{
    /// <summary>One at a time, so that a task isn't told twice.</summary>
    private readonly SemaphoreSlim _keep = new(1, 1);

    /// <summary>What ChangeGraph is to keep of a task; null when there is nothing yet, or it isn't spaice's to tell.</summary>
    private TaskNotes? NotesOf(WorkTask t, bool start = false)
    {
        if (Proj(ProjectOf(t)) is not { } p || t.Plan is not null || IsPlanning(t.Id)) return null;
        // What was recorded outside the app and adopted is as ChangeGraph has it.
        var own = t.Recordings.Where(r => !p.Adopted.Contains(r.Group)).ToList();
        if (!start && t.Session is null && own.Count == 0 && t.Cg is null) return null;
        var agent = AgentOf(t);
        var by = agent.Name + (p.AgentSetups.GetValueOrDefault(agent.Id)?.Model is { Length: > 0 } model ? $" ({model})" : "");
        var title = Solution.TitleOf(t.Title);
        return new TaskNotes(t.Id, t.Cg, title, t.Cg is not null && title != t.CgTitle, FeatureOf(t), agent.Name, by,
            own.Select(r => new WorkNotes(r.Group, r.Time, r.Reply, new Dictionary<string, string>(r.About))).ToList(), t.CgChat,
            start || t.Session is null ? null : Transcript.Write(title, agent.Name, FeatureOf(t), t.Messages));
    }

    /// <summary>
    /// Tells ChangeGraph what it doesn't have yet about one task, or all of the project's, without holding up the screen.
    /// Returns what went wrong, if anything did: the work itself isn't affected, and the next time makes up for it.
    /// </summary>
    private async Task<string?> Keep(Project p, Solution s, WorkTask? only = null, bool start = false)
    {
        await _keep.WaitAsync();
        try
        {
            var notes = (only is not null ? [only] : D.Tasks.Where(t => ProjectOf(t) == p.Id).ToList()).Select(t => NotesOf(t, start)).OfType<TaskNotes>().ToList();
            if (notes.Count == 0) return null;
            // What is recorded with cg in the solution folder is only for a task that works there.
            var kept = await System.Threading.Tasks.Task.Run(() => s.Keep(notes, start && only is not { Own: true }));
            foreach (var k in kept)
                if (Task(k.Key) is { } t)
                {
                    // Renamed elsewhere, and not here.
                    if (t.CgTitle is not null && k.Title != t.CgTitle && Solution.TitleOf(t.Title) == t.CgTitle) t.Title = k.Title;
                    (t.Cg, t.CgTitle, t.CgChat) = (k.Id, k.Title, k.ChatName);
                }
            Save();
            return null;
        }
        catch (Exception ex) when (IsTrouble(ex)) { return ex.Message; }
        finally { _keep.Release(); }
    }

    /// <summary>What ChangeGraph is being told now: done once everything asked for so far is.</summary>
    public Task Keeping { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary><see cref="Keep"/> for one task, saying in its chat when it didn't work. Nothing waits for it.</summary>
    private void KeepTask(Project p, Solution s, WorkTask t, bool start = false) => Keeping = Telling(p, s, t, start);

    private async Task Telling(Project p, Solution s, WorkTask t, bool start)
    {
        if (await Keep(p, s, t, start) is not { } why) return;
        Say(t, "note", "ChangeGraph couldn't keep this task's name, replies and chat with the repository: " + why);
        Commit();
    }

    /// <summary>Renames a task, here and in ChangeGraph.</summary>
    private void RenameTask(WorkTask t, string title)
    {
        t.Title = title;
        if (t.Cg is not null && Proj(ProjectOf(t)) is { } p && Sol(p.Id) is { } s) KeepTask(p, s, t);
    }

    /// <summary>
    /// Takes over what was said about the project's tasks elsewhere (with cg, or on another computer): names, what
    /// recordings do for them, and the chat of a task that has none here. Returns whether anything changed.
    /// </summary>
    private bool Learn(Project p, Solution s)
    {
        var told = s.Notes();
        var news = false;
        foreach (var t in D.Tasks.Where(t => ProjectOf(t) == p.Id && t.Cg is not null))
        {
            if (!told.Tasks.TryGetValue(t.Cg!, out var note)) continue;
            if (note.Title != t.CgTitle)
            {
                // Renamed here as well: that is told to ChangeGraph next, and the last word counts.
                if (Solution.TitleOf(t.Title) == t.CgTitle) t.Title = note.Title;
                t.CgTitle = note.Title;
                news = true;
            }
            foreach (var r in t.Recordings)
                if (told.Descriptions.GetValueOrDefault(r.Group) is { Text.Length: > 0 } said && said.Text != r.Reply)
                {
                    r.Reply = said.Text;
                    news = true;
                }
            if (t.Session is null && t.Messages.All(m => m.Who == "note") && ChatOf(s, told, t.Cg!, FeatureOf(t)) is var (chat, mine) && chat.Count > 0)
            {
                t.Messages = [.. chat, .. t.Messages];
                t.CgChat = mine;
                news = true;
            }
        }
        return news;
    }

    /// <summary>What was said about a task in a feature, as far as ChangeGraph has it, and the name of this computer's own chat among it.</summary>
    private static (List<Message> Messages, string? Mine) ChatOf(Solution s, ToldNotes told, string task, string feature)
    {
        var chats = told.Talks.Where(x => x.Task == task).Select(x => (Talk: x, Read: Transcript.Read(s.TextOf(x))))
            // A feature that isn't there was renamed.
            .Where(x => x.Read is { } read && (read.Feature == feature || !s.HasFeature(read.Feature))).ToList();
        return (chats.SelectMany(x => x.Read!.Value.Messages).OrderBy(m => m.Time).ToList(), chats.FirstOrDefault(x => x.Talk.Mine).Talk?.Name);
    }

    // ---------- sharing a chat ----------

    /// <summary>The task's chat as ChangeGraph has it, when it can be shared: kept, not shared yet, and with a GitHub repository to go to.</summary>
    private Talk? Shareable(WorkTask t)
        => t is { Cg: not null, CgChat: not null } && Proj(ProjectOf(t))?.Remote is not null && Sol(ProjectOf(t)) is { } s
            ? Safely(() => s.Notes().Talks.Find(x => x.Task == t.Cg && x.Name == t.CgChat && !x.Shared), null) : null;

    public bool CanShareChat(WorkTask t) => !_running.ContainsKey(t.Id) && Shareable(t) is not null;

    /// <summary>Asks, then lets the task's chat go to GitHub with the next push.</summary>
    public void AskShareChat(string id)
    {
        if (Task(id) is not { } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        if (_running.ContainsKey(id)) { Fail(AgentOf(t).Name + " is working on this task. Share the chat when it has finished."); return; }
        if (p.Remote is null) { Fail("Set the project's GitHub repository in its settings first."); return; }
        if (Shareable(t) is not { } talk) { Fail("There is nothing new in this chat to share."); return; }
        Ask("Share chat", $"The chat of “{t.Title}” will go to {p.Remote} with the next push: your prompts and everything {AgentOf(t).Name} said. "
                          + "Everyone who can read the repository can then read it, and it can't be taken back. Look through it for passwords, keys and private things first.", () =>
        {
            try { s.Share(talk); }
            catch (Exception ex) when (IsTrouble(ex)) { Fail(ex.Message); return; }
            Say(t, "note", "Shared: this chat goes to GitHub with the next push. What is said from here on isn't shared until you share it again.");
            Commit();
        }, "Share");
    }
}

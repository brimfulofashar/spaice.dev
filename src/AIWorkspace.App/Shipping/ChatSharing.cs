using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Trouble;

namespace AIWorkspace.App.Shipping;

/// <summary>Shares a task's chat with those who have the project's repository.</summary>
[Part]
public sealed class ChatSharing(AppData data, Activity activity, Notices notices, Solutions solutions, TaskBook book, Workers workers)
{
    // ---------- sharing a chat ----------

    /// <summary>The task's chat as ChangeGraph has it, when it can be shared: kept, not shared yet, and with a GitHub repository to go to.</summary>
    private Talk? Shareable(WorkTask t)
        => t is { Cg: not null, CgChat: not null } && solutions.Proj(t.Project)?.Remote is not null && solutions.Sol(t.Project) is { } s
            ? Safely(() => s.Notes().Talks.Find(x => x.Task == t.Cg && x.Name == t.CgChat && !x.Shared), null) : null;

    public bool CanShareChat(WorkTask t) => !activity.IsRunning(t.Id) && Shareable(t) is not null;

    /// <summary>Asks, then lets the task's chat go to GitHub with the next push.</summary>
    public void AskShareChat(string id)
    {
        if (book.Task(id) is not { } t || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        if (activity.IsRunning(id)) { notices.Fail(workers.AgentOf(t).Name + " is working on this task. Share the chat when it has finished."); return; }
        if (p.Remote is null) { notices.Fail("Set the project's GitHub repository in its settings first."); return; }
        if (Shareable(t) is not { } talk) { notices.Fail("There is nothing new in this chat to share."); return; }
        notices.Ask("Share chat", $"The chat of “{t.Title}” will go to {p.Remote} with the next push: your prompts and everything {workers.AgentOf(t).Name} said. "
                          + "Everyone who can read the repository can then read it, and it can't be taken back. Look through it for passwords, keys and private things first.", () =>
        {
            try { s.Share(talk); }
            catch (Exception ex) when (IsTrouble(ex)) { notices.Fail(ex.Message); return; }
            t.Say("note", "Shared: this chat goes to GitHub with the next push. What is said from here on isn't shared until you share it again.");
            data.Commit();
        }, "Share");
    }
}

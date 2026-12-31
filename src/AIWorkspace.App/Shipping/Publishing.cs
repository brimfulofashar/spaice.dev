using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using static AIWorkspace.App.Base.Trouble;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Shipping;

/// <summary>Sends features to GitHub, each as its own branch.</summary>
[Part]
public sealed class Publishing(AppData data, Notices notices, Solutions solutions, TaskBook book, RepositoryNotes notes, Picks picks)
{
    // ---------- publishing ----------

    /// <summary>
    /// Asks, then publishes the ticked features and those they bring along, each as its own branch on GitHub holding only
    /// that feature's own work, on the original code (or on its parent). What it uses is on those features' branches.
    /// </summary>
    public void AskPublish()
    {
        if (solutions.Proj(data.U.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        var (picked, uses) = picks.Selection(p.Id);
        if (picked.Count == 0) return;
        if (p.Remote is null) { notices.Fail("Set the project's GitHub repository in its settings first."); return; }
        var features = picked.Concat(uses).ToList();
        notices.Ask("Publish features",
            $"Publish {Plural(features.Count, "feature")} to {p.Remote}, each as its own branch with the work recorded in it so far:\n"
            + string.Join("\n", features.Select(f => $"• /{f}  →  {s.BranchOf(f)}" + (uses.Contains(f) ? "   (the ticked ones build on it)" : "")))
            + "\n\nThe tasks' names, the agent's replies to what was recorded and what the files are for go along. Chats go only when you shared them.",
            () => _ = Publish(p, s, features), "Publish");
    }

    private async Task Publish(Project p, Solution s, List<string> features)
    {
        var what = $"Publishing {(features.Count == 1 ? "/" + features[0] : Plural(features.Count, "feature"))}…";
        notices.Busy = what;
        data.Commit();
        try
        {
            var sending = Sending(what);
            var unkept = await notes.Keep(p, s);
            var sent = RepositoryNotes.Told(await Task.Run(() => s.Push(features, sending)), unkept);
            notes.MarkPushed(p, s, features);
            Safely(() => notes.Learn(p, s), false);
            notices.Problem = new Problem((sent.News == 0 ? $"{p.Remote} has them already: " : $"Published to {p.Remote}: ")
                                  + string.Join(", ", features.Select(f => $"/{f} → {s.BranchOf(f)}")) + "." + (sent.Note is { } note ? " " + note : ""), Good: true);
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = new Problem("Not published: " + ex.Message, "Try again", () => _ = Publish(p, s, features));
        }
        notices.Busy = null;
        data.Commit();
    }

    /// <summary>Says in the top bar how much has been sent, a few times a second: "Publishing 3 features…  1.4 MB".</summary>
    public Action<long> Sending(string what)
    {
        var ui = SynchronizationContext.Current;
        var next = Environment.TickCount64 + 300;
        return bytes =>
        {
            if (Environment.TickCount64 < next) return;
            next = Environment.TickCount64 + 300;
            Post(ui, () =>
            {
                if (notices.Busy?.StartsWith(what, StringComparison.Ordinal) != true) return;
                notices.Busy = $"{what}  {bytes / 1048576.0:0.0} MB";
                data.Refresh();
            });
        };
    }

    /// <summary>
    /// Shows in the top bar how far a long job has got, as text like the rest:
    /// "Releasing v1.0…  [#####·····] 1/2".
    /// </summary>
    public void Progress(int done, int total, string what)
    {
        const int width = 10;
        var filled = total == 0 ? 0 : done * width / total;
        notices.Busy = $"{what}  [{new string('#', filled)}{new string('·', width - filled)}] {done}/{total}";
        data.Refresh();
    }

    // ---------- pushing ----------

    /// <summary>Whether a task has recordings, and a GitHub repository to push them to.</summary>
    public bool CanPush(WorkTask t) => t.Recordings.Count > 0 && solutions.Proj(t.Project)?.Remote is not null && notices.Busy is null;

    /// <summary>Whether a task has recordings that are not on GitHub yet.</summary>
    public bool NotPushed(WorkTask t) => solutions.Proj(t.Project)?.Remote is not null && t.Recordings.Any(r => !r.Pushed);

    /// <summary>
    /// Pushes the task's recordings to the project's GitHub repository: its feature's branch, and those of the features it
    /// builds on, so what is there makes sense by itself.
    /// </summary>
    public async Task PushTask(string id)
    {
        if (book.Task(id) is not { } t || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s || !CanPush(t)) return;
        var what = $"Pushing /{t.Feature}…";
        notices.Busy = what;
        data.Commit();
        try
        {
            var sending = Sending(what);
            List<string> features = [t.Feature, .. FeatureMap.Brings(s, [t.Feature])];
            var unkept = await notes.Keep(p, s);
            var sent = RepositoryNotes.Told(await Task.Run(() => s.Push(features, sending)), unkept);
            notes.MarkPushed(p, s, features);
            Safely(() => notes.Learn(p, s), false);
            t.Say("note", $"Pushed to {p.Remote}: " + string.Join(", ", features.Select(f => $"/{f} → {s.BranchOf(f)}")) + "." + (sent.Note is { } note ? " " + note : ""));
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            t.Say("error", "Not pushed: " + ex.Message);
            notices.Problem = new Problem("Not pushed: " + ex.Message, "Try again", () => _ = PushTask(id));
        }
        notices.Busy = null;
        data.Commit();
    }
}

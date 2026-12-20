using AIWorkspace.App.Model;
using ChangeGraph.Remote;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>How a feature's box in the tree is ticked.</summary>
public enum Tick { None, Part, Full }

/// <summary>The release being named: the project, and the name typed so far.</summary>
public sealed record ReleaseDraft(string Project, string Name);

/// <summary>Checking features, then publishing or releasing them (with the features they use); pushing a task.</summary>
public sealed partial class WorkspaceStore
{
    // ---------- checking features ----------

    /// <summary>The release being named, if any.</summary>
    public ReleaseDraft? RForm { get; private set; }

    /// <summary>
    /// Ticks a feature and every feature under it, or, when they are all ticked already, unticks them.
    /// </summary>
    public void ToggleCheck(string nodeId)
    {
        if (Node(nodeId) is null) return;
        var sub = Subtree(nodeId);
        if (sub.All(U.Checked.Contains)) U.Checked.RemoveAll(sub.Contains);
        else U.Checked.AddRange(sub.Where(id => !U.Checked.Contains(id)));
        Commit();
    }

    /// <summary>Unticks every feature of the project.</summary>
    public void ClearChecks()
    {
        U.Checked.RemoveAll(id => Node(id) is not { } n || n.Project == U.Project);
        RForm = null;
        Commit();
    }

    /// <summary>
    /// The project's ticked features, and the features they use: those whose changes theirs build on (a sub-feature
    /// builds on its parent), and the features those use, all the way down.
    /// </summary>
    public (List<string> Checked, List<string> Uses) Selection(string? project)
        => Safely(() => ReadSelection(project), ([], []));

    private (List<string> Checked, List<string> Uses) ReadSelection(string? project)
    {
        if (Sol(project) is not { } s) return ([], []);
        var picked = U.Checked.Select(Node).OfType<FeatureNode>().Where(n => n.Project == project).Select(n => n.Feature)
            .Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        if (picked.Count == 0) return ([], []);
        var all = s.AllChanges();
        // Each feature's own work: the changes it made and still holds (not those it withdrew).
        var held = s.Features().ToDictionary(x => x.Name, x => x.Changes.ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        var byOrigin = all.Values.Where(c => held.TryGetValue(c.Origin, out var h) && h.Contains(c.Id))
            .GroupBy(c => c.Origin).ToDictionary(g => g.Key, g => g.ToList());
        var pulled = PulledFrom(s);
        var seen = picked.ToHashSet(StringComparer.Ordinal);
        var queue = new Queue<string>(picked);
        var uses = new List<string>();
        void Use(string f)
        {
            if (!s.HasFeature(f) || !seen.Add(f)) return;
            uses.Add(f);
            queue.Enqueue(f);
        }
        while (queue.TryDequeue(out var f))
        {
            if (f.LastIndexOf('/') is var slash and > 0) Use(f[..slash]);
            foreach (var from in pulled.GetValueOrDefault(f, [])) Use(from);
            foreach (var c in byOrigin.GetValueOrDefault(f, []))
                foreach (var d in c.Deps)
                    if (all.TryGetValue(d.On, out var on) && on.Origin != f) Use(on.Origin);
        }
        uses.Sort(StringComparer.Ordinal);
        return (picked, uses);
    }

    /// <summary>
    /// A feature's tick: full when it and every feature under it is ticked; part when only some are, or when the
    /// ticked features use it.
    /// </summary>
    public Tick TickOf(string nodeId, ISet<string> usedNodes)
    {
        var sub = Subtree(nodeId);
        var ticked = sub.Count(U.Checked.Contains);
        return ticked == sub.Count ? Tick.Full : ticked > 0 || usedNodes.Contains(nodeId) ? Tick.Part : Tick.None;
    }

    // ---------- publishing ----------

    /// <summary>
    /// Asks, then publishes the ticked features and those they use, each as its own branch on GitHub holding only that
    /// feature's own work: the files its recordings touch, on the original code. What it uses is on those features' branches.
    /// </summary>
    public void AskPublish()
    {
        if (Proj(U.Project) is not { } p || Sol(p.Id) is not { } s) return;
        var (picked, uses) = Selection(p.Id);
        if (picked.Count == 0) return;
        if (p.Remote is null) { Fail("Set the project's GitHub repository in its settings first."); return; }
        var features = picked.Concat(uses).ToList();
        Ask("Publish features",
            $"Publish {Plural(features.Count, "feature")} to {p.Remote}, each as its own branch holding only that feature's own work, recorded so far:\n"
            + string.Join("\n", features.Select(f => $"• /{f}  →  {ChangeGraph.Engine.Repository.BranchFor(f)}" + (uses.Contains(f) ? "   (used by the ticked ones)" : ""))),
            () => _ = Publish(p, s, features), "Publish");
    }

    private async Task Publish(Project p, Solution s, List<string> features)
    {
        var ui = SynchronizationContext.Current;
        Progress(0, features.Count, $"Publishing /{features[0]}…");
        Commit();
        var done = new List<string>();
        try
        {
            await System.Threading.Tasks.Task.Run(() =>
            {
                for (var i = 0; i < features.Count; i++)
                {
                    var (f, step) = (features[i], i);
                    Post(ui, () => Progress(step, features.Count, $"Publishing /{f}…"));
                    var r = s.Change(repo => repo.FeaturePublish("/" + f, remember: false, ownWork: true));
                    lock (done) done.Add($"/{f} → {r.Branch}" + (r.Pushed ? "" : " (already up to date)"));
                }
            });
            Busy = null;
            Problem = new Problem($"Published to {p.Remote}: " + string.Join(", ", done) + ".", Good: true);
        }
        catch (Exception ex) when (ex is CgException or IOException or InvalidOperationException)
        {
            Busy = null;
            Problem = new Problem((done.Count > 0 ? "Published " + string.Join(", ", done) + ", then stopped. " : "Not published. ") + ex.Message,
                "Try again", () => _ = Publish(p, s, features));
        }
        Commit();
    }

    /// <summary>
    /// Shows in the top bar how far a long job has got, as text like the rest:
    /// "Publishing /main/Pages/Home…  [####······] 2/5".
    /// </summary>
    private void Progress(int done, int total, string what)
    {
        const int width = 10;
        var filled = total == 0 ? 0 : done * width / total;
        Busy = $"{what}  [{new string('#', filled)}{new string('·', width - filled)}] {done}/{total}";
        Changed?.Invoke();
    }

    // ---------- releasing ----------

    /// <summary>Opens the box to name a release of the ticked features.</summary>
    public void BeginRelease()
    {
        if (U.Project is not { } pid || Selection(pid).Checked.Count == 0) return;
        RForm = new ReleaseDraft(pid, "");
        Commit();
    }

    public void CancelRelease()
    {
        RForm = null;
        Commit();
    }

    /// <summary>Why a release can't have this name, or null. An empty name has no problem: it just can't be used yet.</summary>
    public string? ReleaseNameProblem(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        if (name.Any(ch => char.IsWhiteSpace(ch) || ch is '~' or '^' or ':' or '?' or '*' or '[' or '\\') || name.Contains("..") || name.EndsWith('.') || name.StartsWith('-'))
            return "Not a valid git tag name: no spaces, and none of ~ ^ : ? * [ \\ or ..";
        if (RForm is { } d && Safely(() => Sol(d.Project)?.Repo.Store.HasRelease(name) == true, false))
            return $"There is already a release “{name}”.";
        return null;
    }

    /// <summary>
    /// Creates the release: the ticked features and those they use, on the project's original code and nothing else.
    /// No earlier release is carried over, so a feature that shipped before is left out by not ticking it. With a
    /// GitHub repository, the release is then published there as a commit on main (its files exactly the release's,
    /// so a feature left out is deleted there too), tagged with its name.
    /// </summary>
    public async Task Release(string? name)
    {
        name = (name ?? "").Trim();
        if (RForm is not { } d || Proj(d.Project) is not { } p || Sol(p.Id) is not { } s || name.Length == 0) return;
        if (ReleaseNameProblem(name) is { } problem) { Fail(problem); return; }
        if (!GitRepo.ValidRefName("refs/tags/" + name)) { Fail($"“{name}” can't be a git tag name."); return; }
        var (picked, uses) = Selection(p.Id);
        if (picked.Count == 0) return;
        var features = picked.Concat(uses).ToList();
        RForm = null;
        var steps = p.Remote is null ? 1 : 2;
        Progress(0, steps, $"Releasing {name}: putting together {Plural(features.Count, "feature")}…");
        Commit();
        var created = false;
        var ui = SynchronizationContext.Current;
        try
        {
            var published = await System.Threading.Tasks.Task.Run(() =>
            {
                var report = s.Change(r => r.ReleaseCreate(name, features.Select(f => "/" + f).ToList(), Original(r)));
                created = true;
                if (p.Remote is null) return null;
                Post(ui, () => Progress(1, steps, $"Releasing {name}: publishing it to GitHub…"));
                return s.Change(r => r.ReleasePublish(name));
            });
            Busy = null;
            var what = $"Released {name}: {string.Join(", ", features.Select(f => "/" + f))} on the original code. Nothing else from earlier releases is in it.";
            Problem = new Problem(what + (published is null
                ? " No GitHub repository is set, so it stays in this folder."
                : $" Published to {p.Remote} as {published.Branch}, tagged {name}."), Good: true);
        }
        catch (OutsideChangesException ex) when (created)
        {
            Busy = null;
            AskReplace(p, s, name, ex);
        }
        catch (Exception ex) when (ex is CgException or IOException or InvalidOperationException)
        {
            Busy = null;
            Problem = created
                ? new Problem($"Released {name} in this folder, but not published: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name))
                : new Problem($"Not released: {ex.Message}");
        }
        Commit();
    }

    /// <summary>The release of the code the folder held before any feature: the one every feature is built on.</summary>
    private static string Original(ChangeGraph.Engine.Repository r)
        => r.Store.AllReleases().First(x => x.BaseRelease is null).Name;

    /// <summary>
    /// main only ever holds releases, so changes made there outside spaice are a slip: says what they are, and asks before
    /// publishing the release over them. Until then the release stays in this folder.
    /// </summary>
    private void AskReplace(Project p, Solution s, string name, OutsideChangesException e)
    {
        Problem = new Problem($"Released {name} in this folder, but not published: main on GitHub has changes that weren't made by spaice.",
            "Try again", () => _ = PublishRelease(p, s, name));
        const int shown = 8;
        Ask("Replace changes on GitHub",
            $"main on {p.Remote} has changes that weren't made by spaice:\n"
            + string.Join("\n", e.Items.Take(shown).Select(x => "• " + x))
            + (e.Items.Count > shown ? $"\n• and {e.Items.Count - shown} more" : "")
            + $"\n\nmain only holds releases, so publishing {name} replaces what they changed with the release's files. They stay in main's history.",
            () => _ = PublishRelease(p, s, name, replace: true), "Publish anyway");
    }

    private async Task PublishRelease(Project p, Solution s, string name, bool replace = false)
    {
        Busy = $"Publishing {name}…";
        Commit();
        try
        {
            var published = await System.Threading.Tasks.Task.Run(() => s.Change(r => r.ReleasePublish(name, force: replace)));
            Problem = new Problem($"Published {name} to {p.Remote} as {published.Branch}, tagged {name}."
                + (replace ? " It replaced the changes made there outside spaice." : ""), Good: true);
        }
        catch (OutsideChangesException ex)
        {
            Busy = null;
            AskReplace(p, s, name, ex);
            Commit();
            return;
        }
        catch (Exception ex) when (ex is CgException or IOException or InvalidOperationException)
        {
            Problem = new Problem($"{name} is not published: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name));
        }
        Busy = null;
        Commit();
    }

    // ---------- pushing ----------

    /// <summary>Whether a task has recordings, and a GitHub repository to push them to.</summary>
    public bool CanPush(WorkTask t) => t.Recordings.Count > 0 && Proj(ProjectOf(t))?.Remote is not null && Busy is null;

    /// <summary>Whether a task has recordings that are not on GitHub yet.</summary>
    public bool NotPushed(WorkTask t) => Proj(ProjectOf(t))?.Remote is not null && t.Recordings.Any(r => !r.Pushed);

    /// <summary>
    /// Pushes the task's recordings to the project's GitHub repository. ChangeGraph pushes the repository's data as a
    /// whole, so everything recorded so far goes with them.
    /// </summary>
    public async Task PushTask(string id)
    {
        if (Task(id) is not { } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s || !CanPush(t)) return;
        Busy = $"Pushing {p.Name}…";
        Commit();
        try
        {
            var lines = await System.Threading.Tasks.Task.Run(() => s.Change(r => r.Push()).Lines);
            foreach (var r in D.Tasks.Where(x => ProjectOf(x) == p.Id).SelectMany(x => x.Recordings)) r.Pushed = true;
            Say(t, "note", "Pushed to " + p.Remote + ", with everything else recorded so far." + (lines.Count > 0 ? "\n" + string.Join("\n", lines) : ""));
        }
        catch (Exception ex) when (ex is CgException or IOException or InvalidOperationException)
        {
            Say(t, "error", "Not pushed: " + ex.Message);
            Problem = new Problem("Not pushed: " + ex.Message, "Try again", () => _ = PushTask(id));
        }
        Busy = null;
        Commit();
    }
}

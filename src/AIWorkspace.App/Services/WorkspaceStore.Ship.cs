using AIWorkspace.App.Model;
using ChangeGraph.Git;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>How a feature's box in the tree is ticked.</summary>
public enum Tick { None, Part, Full }

/// <summary>The release being named: the project, the name typed so far, and what it would hold (once that is put together).</summary>
public sealed record ReleaseDraft(string Project, string Name)
{
    /// <summary>The release it builds on; null for the original code.</summary>
    public string? On { get; init; }

    public ReleaseTrial? Trial { get; init; }

    /// <summary>Why it couldn't be put together to look at.</summary>
    public string? Problem { get; init; }
}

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
    /// The project's ticked features, and the features they bring along: those they are in (a sub-feature builds on its
    /// parent) and those they use, all the way down.
    /// </summary>
    public (List<string> Checked, List<string> Uses) Selection(string? project)
        => Safely(() => ReadSelection(project), ([], []));

    private (List<string> Checked, List<string> Uses) ReadSelection(string? project)
    {
        if (Sol(project) is not { } s) return ([], []);
        // main holds the releases: ticking it ticks the features under it, and it isn't one of them.
        var picked = U.Checked.Select(Node).OfType<FeatureNode>().Where(n => n.Project == project && !n.IsTrunk).Select(n => n.Feature)
            .Distinct().OrderBy(f => f, StringComparer.Ordinal).ToList();
        return picked.Count == 0 ? ([], []) : (picked, Brings(s, picked));
    }

    /// <summary>What features bring along when they are pushed, published or released: their parents and what they use, all the way down.</summary>
    private static List<string> Brings(Solution s, IReadOnlyCollection<string> picked)
    {
        var uses = s.UsesOf();
        var seen = picked.ToHashSet(StringComparer.Ordinal);
        var queue = new Queue<string>(picked);
        while (queue.TryDequeue(out var f))
            foreach (var next in uses.GetValueOrDefault(f, []).Concat(s.Feature(f)?.Parent is { } parent ? [parent] : []))
                if (seen.Add(next)) queue.Enqueue(next);
        return seen.Except(picked).Order(StringComparer.Ordinal).ToList();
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
    /// Asks, then publishes the ticked features and those they bring along, each as its own branch on GitHub holding only
    /// that feature's own work, on the original code (or on its parent). What it uses is on those features' branches.
    /// </summary>
    public void AskPublish()
    {
        if (Proj(U.Project) is not { } p || Sol(p.Id) is not { } s) return;
        var (picked, uses) = Selection(p.Id);
        if (picked.Count == 0) return;
        if (p.Remote is null) { Fail("Set the project's GitHub repository in its settings first."); return; }
        var features = picked.Concat(uses).ToList();
        Ask("Publish features",
            $"Publish {Plural(features.Count, "feature")} to {p.Remote}, each as its own branch with the work recorded in it so far:\n"
            + string.Join("\n", features.Select(f => $"• /{f}  →  {s.BranchOf(f)}" + (uses.Contains(f) ? "   (the ticked ones build on it)" : "")))
            + "\n\nThe tasks' names, the agent's replies to what was recorded and what the files are for go along. Chats go only when you shared them.",
            () => _ = Publish(p, s, features), "Publish");
    }

    private async Task Publish(Project p, Solution s, List<string> features)
    {
        var what = $"Publishing {(features.Count == 1 ? "/" + features[0] : Plural(features.Count, "feature"))}…";
        Busy = what;
        Commit();
        try
        {
            var sending = Sending(what);
            var unkept = await Keep(p, s);
            var sent = Told(await System.Threading.Tasks.Task.Run(() => s.Push(features, sending)), unkept);
            MarkPushed(p, s, features);
            Safely(() => Learn(p, s), false);
            Problem = new Problem((sent.News == 0 ? $"{p.Remote} has them already: " : $"Published to {p.Remote}: ")
                                  + string.Join(", ", features.Select(f => $"/{f} → {s.BranchOf(f)}")) + "." + (sent.Note is { } note ? " " + note : ""), Good: true);
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Problem = new Problem("Not published: " + ex.Message, "Try again", () => _ = Publish(p, s, features));
        }
        Busy = null;
        Commit();
    }

    /// <summary>Adds to what was sent why something about the tasks wasn't, if so.</summary>
    private static Sent Told(Sent sent, string? unkept)
        => unkept is null ? sent : sent with { Note = (sent.Note is { } note ? note + " " : "") + "Not everything about the tasks went along: " + unkept };

    /// <summary>What can go wrong with the repository or the network, for the user to see.</summary>
    private static bool IsTrouble(Exception e)
        => e is CgException or IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException;

    /// <summary>The recordings in these features are on GitHub now.</summary>
    private void MarkPushed(Project p, Solution s, IEnumerable<string> features)
    {
        var there = features.Where(s.IsPushed).ToHashSet(StringComparer.Ordinal);
        foreach (var r in D.Tasks.Where(t => ProjectOf(t) == p.Id && there.Contains(FeatureOf(t))).SelectMany(t => t.Recordings)) r.Pushed = true;
    }

    /// <summary>Says in the top bar how much has been sent, a few times a second: "Publishing 3 features…  1.4 MB".</summary>
    private Action<long> Sending(string what)
    {
        var ui = SynchronizationContext.Current;
        var next = Environment.TickCount64 + 300;
        return bytes =>
        {
            if (Environment.TickCount64 < next) return;
            next = Environment.TickCount64 + 300;
            Post(ui, () =>
            {
                if (Busy?.StartsWith(what, StringComparison.Ordinal) != true) return;
                Busy = $"{what}  {bytes / 1048576.0:0.0} MB";
                Changed?.Invoke();
            });
        };
    }

    /// <summary>
    /// Shows in the top bar how far a long job has got, as text like the rest:
    /// "Releasing v1.0…  [#####·····] 1/2".
    /// </summary>
    private void Progress(int done, int total, string what)
    {
        const int width = 10;
        var filled = total == 0 ? 0 : done * width / total;
        Busy = $"{what}  [{new string('#', filled)}{new string('·', width - filled)}] {done}/{total}";
        Changed?.Invoke();
    }

    // ---------- releasing ----------

    /// <summary>
    /// Opens the box to name a release of the ticked features. It builds on the original code, unless an earlier release
    /// is named or picked (<see cref="BuildOn"/>).
    /// </summary>
    public void BeginRelease(string? on = null)
    {
        if (U.Project is not { } pid || Selection(pid).Checked.Count == 0) return;
        PutTogether(new ReleaseDraft(pid, "") { On = on });
    }

    /// <summary>Picks what the release being named builds on: an earlier release, or null for the original code.</summary>
    public void BuildOn(string? release)
    {
        if (RForm is { } d && d.On != release) PutTogether(new ReleaseDraft(d.Project, d.Name) { On = release });
    }

    private void PutTogether(ReleaseDraft draft)
    {
        var pid = draft.Project;
        RForm = draft;
        Commit();
        if (Sol(pid) is not { } s) return;
        var (picked, uses) = Selection(pid);
        var features = picked.Concat(uses).ToList();
        _ = Look();

        // What it would be is put together while the name is typed, so what doesn't fit shows before it is made.
        async Task Look()
        {
            ReleaseTrial? trial = null;
            string? problem = null;
            try { trial = await System.Threading.Tasks.Task.Run(() => s.Trial(features, draft.On)); }
            catch (Exception ex) when (IsTrouble(ex)) { problem = ex.Message; }
            if (RForm != draft) return;
            RForm = draft with { Trial = trial, Problem = problem };
            Changed?.Invoke();
        }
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
        if (RForm is { } d && Safely(() => Sol(d.Project)?.HasRelease(name) == true, false))
            return $"There is already a release “{name}”.";
        return null;
    }

    /// <summary>
    /// Creates the release: the ticked features and those they bring along, on the project's original code and nothing
    /// else. No earlier release is carried over, so a feature that shipped before is left out by not ticking it. Only when
    /// it is built on an earlier release does everything in that one stay, ticked or not. main moves
    /// to it: a commit whose files are exactly the release's, tagged with its name. With a GitHub repository, main, the tag
    /// and the features go there next.
    /// </summary>
    public async Task Release(string? name)
    {
        name = (name ?? "").Trim();
        if (RForm is not { } d || Proj(d.Project) is not { } p || Sol(p.Id) is not { } s || name.Length == 0) return;
        if (ReleaseNameProblem(name) is { } problem) { Fail(problem); return; }
        if (!GitRepo.IsBranchName(name)) { Fail($"“{name}” can't be a git tag name."); return; }
        var (picked, uses) = Selection(p.Id);
        if (picked.Count == 0) return;
        var features = picked.Concat(uses).ToList();
        RForm = null;
        var steps = p.Remote is null ? 1 : 2;
        Progress(0, steps, $"Releasing {name}: putting together {Plural(features.Count, "feature")}…");
        Commit();
        List<string>? created = null;
        try
        {
            (created, var kept) = await System.Threading.Tasks.Task.Run(() => s.Release(name, features, d.On));
            _nodes = null;
            var what = $"Released {name}: {string.Join(", ", created.Select(f => "/" + f))} on "
                       + (d.On is null ? "the original code. Nothing else from earlier releases is in it." : $"{d.On}, with everything {d.On} has.")
                       + (kept is null ? "" : $" /{s.Trunk} had commits that weren't releases: they are kept in /{kept}.");
            if (p.Remote is null)
                Problem = new Problem(what + " No GitHub repository is set, so it stays in this folder.", Good: true);
            else
            {
                Progress(1, steps, $"Releasing {name}: publishing it to GitHub…");
                var unkept = await Keep(p, s);
                var sent = Told(await System.Threading.Tasks.Task.Run(() => s.PublishRelease(name, replace: false)), unkept);
                MarkPushed(p, s, created);
                Safely(() => Learn(p, s), false);
                Problem = new Problem(what + $" Published to {p.Remote} as {s.Trunk}, tagged {name}." + (sent.Note is { } note ? " " + note : ""), Good: true);
            }
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Problem = created is not null
                ? new Problem($"Released {name} in this folder, but not all of it is on GitHub: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name))
                : new Problem($"Not released: {ex.Message}");
        }
        Busy = null;
        Commit();
    }

    /// <summary>
    /// main only ever holds releases, so commits made there outside spaice are a slip: says what they are, and asks before
    /// the release takes their place. Until then the release stays in this folder.
    /// </summary>
    private void AskReplace(Project p, Solution s, string name, OutsideChangesException e)
    {
        Problem = new Problem($"Released {name} in this folder, but not published: {s.Trunk} on GitHub has commits that weren't made by spaice.",
            "Try again", () => _ = PublishRelease(p, s, name));
        const int shown = 8;
        Ask("Replace changes on GitHub",
            $"{s.Trunk} on {p.Remote} has commits that weren't made by spaice:\n"
            + string.Join("\n", e.Items.Take(shown).Select(x => "• " + x))
            + (e.Items.Count > shown ? $"\n• and {e.Items.Count - shown} more" : "")
            + $"\n\n{s.Trunk} only holds releases, so publishing {name} replaces them: they go from {s.Trunk}, and from its history on GitHub. To keep one, make a branch of it there first.",
            () => _ = PublishRelease(p, s, name, replace: true), "Publish anyway");
    }

    private async Task PublishRelease(Project p, Solution s, string name, bool replace = false)
    {
        var what = $"Publishing {name}…";
        Busy = what;
        Commit();
        try
        {
            var sending = Sending(what);
            var unkept = await Keep(p, s);
            var sent = Told(await System.Threading.Tasks.Task.Run(() => s.PublishRelease(name, replace, sending)), unkept);
            MarkPushed(p, s, s.WorkFeatures().Select(f => f.Name));
            Safely(() => Learn(p, s), false);
            Problem = new Problem($"Published {name} to {p.Remote} as {s.Trunk}, tagged {name}."
                + (replace ? " It replaced the commits made there outside spaice." : "") + (sent.Note is { } note ? " " + note : ""), Good: true);
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Problem = new Problem($"{name} is not all published: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name));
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
    /// Pushes the task's recordings to the project's GitHub repository: its feature's branch, and those of the features it
    /// builds on, so what is there makes sense by itself.
    /// </summary>
    public async Task PushTask(string id)
    {
        if (Task(id) is not { } t || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s || !CanPush(t)) return;
        var what = $"Pushing /{FeatureOf(t)}…";
        Busy = what;
        Commit();
        try
        {
            var sending = Sending(what);
            List<string> features = [FeatureOf(t), .. Brings(s, [FeatureOf(t)])];
            var unkept = await Keep(p, s);
            var sent = Told(await System.Threading.Tasks.Task.Run(() => s.Push(features, sending)), unkept);
            MarkPushed(p, s, features);
            Safely(() => Learn(p, s), false);
            Say(t, "note", $"Pushed to {p.Remote}: " + string.Join(", ", features.Select(f => $"/{f} → {s.BranchOf(f)}")) + "." + (sent.Note is { } note ? " " + note : ""));
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Say(t, "error", "Not pushed: " + ex.Message);
            Problem = new Problem("Not pushed: " + ex.Message, "Try again", () => _ = PushTask(id));
        }
        Busy = null;
        Commit();
    }
}

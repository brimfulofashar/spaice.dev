using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using ChangeGraph.Git;
using static AIWorkspace.App.Base.Trouble;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Shipping;

/// <summary>The release being named: the project, the name typed so far, and what it would hold (once that is put together).</summary>
public sealed record ReleaseDraft(string Project, string Name)
{
    /// <summary>The release it builds on; null for the original code.</summary>
    public string? On { get; init; }

    public ReleaseTrial? Trial { get; init; }

    /// <summary>Why it couldn't be put together to look at.</summary>
    public string? Problem { get; init; }
}

/// <summary>Puts the ticked features together as a release on main, and publishes it.</summary>
[Part]
public sealed class Releases(AppData data, Notices notices, Solutions solutions, Tree tree, RepositoryNotes notes, Picks picks, Publishing publishing)
{
    // ---------- checking features ----------

    /// <summary>The release being named, if any.</summary>
    public ReleaseDraft? RForm { get; private set; }

    /// <summary>Unticks every feature of the project.</summary>
    public void ClearChecks()
    {
        data.U.Checked.RemoveAll(id => tree.Node(id) is not { } n || n.Project == data.U.Project);
        RForm = null;
        data.Commit();
    }

    // ---------- releasing ----------

    /// <summary>
    /// Opens the box to name a release of the ticked features. It builds on the original code, unless an earlier release
    /// is named or picked (<see cref="BuildOn"/>).
    /// </summary>
    public void BeginRelease(string? on = null)
    {
        if (data.U.Project is not { } pid || picks.Selection(pid).Checked.Count == 0) return;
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
        data.Commit();
        if (solutions.Sol(pid) is not { } s) return;
        var (picked, uses) = picks.Selection(pid);
        var features = picked.Concat(uses).ToList();
        _ = Look();

        // What it would be is put together while the name is typed, so what doesn't fit shows before it is made.
        async Task Look()
        {
            ReleaseTrial? trial = null;
            string? problem = null;
            try { trial = await Task.Run(() => s.Trial(features, draft.On)); }
            catch (Exception ex) when (IsTrouble(ex)) { problem = ex.Message; }
            if (RForm != draft) return;
            RForm = draft with { Trial = trial, Problem = problem };
            data.Refresh();
        }
    }

    public void CancelRelease()
    {
        RForm = null;
        data.Commit();
    }

    /// <summary>Why a release can't have this name, or null. An empty name has no problem: it just can't be used yet.</summary>
    public string? ReleaseNameProblem(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        if (name.Any(ch => char.IsWhiteSpace(ch) || ch is '~' or '^' or ':' or '?' or '*' or '[' or '\\') || name.Contains("..") || name.EndsWith('.') || name.StartsWith('-'))
            return "Not a valid git tag name: no spaces, and none of ~ ^ : ? * [ \\ or ..";
        if (RForm is { } d && Safely(() => solutions.Sol(d.Project)?.HasRelease(name) == true, false))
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
        if (RForm is not { } d || solutions.Proj(d.Project) is not { } p || solutions.Sol(p.Id) is not { } s || name.Length == 0) return;
        if (ReleaseNameProblem(name) is { } problem) { notices.Fail(problem); return; }
        if (!GitRepo.IsBranchName(name)) { notices.Fail($"“{name}” can't be a git tag name."); return; }
        var (picked, uses) = picks.Selection(p.Id);
        if (picked.Count == 0) return;
        var features = picked.Concat(uses).ToList();
        RForm = null;
        var steps = p.Remote is null ? 1 : 2;
        publishing.Progress(0, steps, $"Releasing {name}: putting together {Plural(features.Count, "feature")}…");
        data.Commit();
        List<string>? created = null;
        try
        {
            (created, var kept) = await Task.Run(() => s.Release(name, features, d.On));
            tree.ForgetTree();
            var what = $"Released {name}: {string.Join(", ", created.Select(f => "/" + f))} on "
                       + (d.On is null ? "the original code. Nothing else from earlier releases is in it." : $"{d.On}, with everything {d.On} has.")
                       + (kept is null ? "" : $" /{s.Trunk} had commits that weren't releases: they are kept in /{kept}.");
            if (p.Remote is null)
                notices.Problem = new Problem(what + " No GitHub repository is set, so it stays in this folder.", Good: true);
            else
            {
                publishing.Progress(1, steps, $"Releasing {name}: publishing it to GitHub…");
                var unkept = await notes.Keep(p, s);
                var sent = RepositoryNotes.Told(await Task.Run(() => s.PublishRelease(name, replace: false)), unkept);
                notes.MarkPushed(p, s, created);
                Safely(() => notes.Learn(p, s), false);
                notices.Problem = new Problem(what + $" Published to {p.Remote} as {s.Trunk}, tagged {name}." + (sent.Note is { } note ? " " + note : ""), Good: true);
            }
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = created is not null
                ? new Problem($"Released {name} in this folder, but not all of it is on GitHub: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name))
                : new Problem($"Not released: {ex.Message}");
        }
        notices.Busy = null;
        data.Commit();
    }

    /// <summary>
    /// main only ever holds releases, so commits made there outside spaice are a slip: says what they are, and asks before
    /// the release takes their place. Until then the release stays in this folder.
    /// </summary>
    private void AskReplace(Project p, Solution s, string name, OutsideChangesException e)
    {
        notices.Problem = new Problem($"Released {name} in this folder, but not published: {s.Trunk} on GitHub has commits that weren't made by spaice.",
            "Try again", () => _ = PublishRelease(p, s, name));
        const int shown = 8;
        notices.Ask("Replace changes on GitHub",
            $"{s.Trunk} on {p.Remote} has commits that weren't made by spaice:\n"
            + string.Join("\n", e.Items.Take(shown).Select(x => "• " + x))
            + (e.Items.Count > shown ? $"\n• and {e.Items.Count - shown} more" : "")
            + $"\n\n{s.Trunk} only holds releases, so publishing {name} replaces them: they go from {s.Trunk}, and from its history on GitHub. To keep one, make a branch of it there first.",
            () => _ = PublishRelease(p, s, name, replace: true), "Publish anyway");
    }

    private async Task PublishRelease(Project p, Solution s, string name, bool replace = false)
    {
        var what = $"Publishing {name}…";
        notices.Busy = what;
        data.Commit();
        try
        {
            var sending = publishing.Sending(what);
            var unkept = await notes.Keep(p, s);
            var sent = RepositoryNotes.Told(await Task.Run(() => s.PublishRelease(name, replace, sending)), unkept);
            notes.MarkPushed(p, s, s.WorkFeatures().Select(f => f.Name));
            Safely(() => notes.Learn(p, s), false);
            notices.Problem = new Problem($"Published {name} to {p.Remote} as {s.Trunk}, tagged {name}."
                + (replace ? " It replaced the commits made there outside spaice." : "") + (sent.Note is { } note ? " " + note : ""), Good: true);
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = new Problem($"{name} is not all published: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name));
        }
        notices.Busy = null;
        data.Commit();
    }
}

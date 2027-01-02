using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Features;
using spaice.dev.Tasks;
using VersionControl.Git;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>The release being named: the project, the name typed so far, and what it would hold (once that is put together).</summary>
public sealed record ReleaseDraft(string Project, string Name)
{
    /// <summary>The release it builds on; null for the original code.</summary>
    public string? On { get; init; }

    /// <summary>The release main was at when this began.</summary>
    public string? Latest { get; init; }

    public ReleaseTrial? Trial { get; init; }

    /// <summary>Why it couldn't be put together to look at.</summary>
    public string? Problem { get; init; }
}

/// <summary>Puts the ticked features together as a release on main, and publishes it.</summary>
[Part]
public sealed class Releases(AppData data, Notices notices, Solutions solutions, Tree tree, RepositoryNotes notes, Picks picks, Publishing publishing, Teammates teammates, Hooks hooks)
{
    /// <summary>The release being named, if any.</summary>
    public ReleaseDraft? RForm
    {
        get => picks.Naming is null ? null : field;
        private set
        {
            field = value;
            picks.Naming = value is null ? null : (value.Project, value.On);
        }
    }

    /// <summary>Where else releases go, when something here puts them there.</summary>
    private IAlsoReleases? Also => hooks.Of<IAlsoReleases>().FirstOrDefault();

    /// <summary>
    /// Opens the box to name a release of the ticked features. It builds on the original code, or on the latest release when
    /// someone else made that one, so that their work isn't left out without a word. Another one can be picked
    /// (<see cref="BuildOn"/>).
    /// </summary>
    public void BeginRelease()
    {
        if (solutions.Sol(data.U.Project) is { } s) BeginRelease(Picks.UsualBelow(s));
    }

    /// <summary>The same, on a release that was named; null for the original code.</summary>
    public void BeginRelease(string? on)
    {
        if (data.U.Project is not { } pid || solutions.Sol(pid) is not { } s || picks.Selection(pid).Checked.Count == 0) return;
        if (!Ways.Of(solutions.Proj(pid)).HasFeatures)
        {
            notices.Fail($"This project carries on as it is: its work goes straight on /{s.Trunk}, which a release would replace. To release features, change how it is worked on in its settings (/project way).");
            return;
        }
        PutTogether(new ReleaseDraft(pid, "") { On = on, Latest = LatestOf(s) });
    }

    /// <summary>How /release says what the release being named builds on: nothing where that is what it does anyway.</summary>
    public string OnOf(ReleaseDraft d)
        => solutions.Sol(d.Project) is not { } s ? "" : d.On is { } on ? " on " + on : Picks.UsualBelow(s) is not null ? " on " + s.StartName : "";

    private static string? LatestOf(Solution s) => Safely(s.LatestRelease, null)?.Release.Name;

    /// <summary>Picks what the release being named builds on: an earlier release, or null for the original code.</summary>
    public void BuildOn(string? release)
    {
        if (RForm is { } d && d.On != release) PutTogether(new ReleaseDraft(d.Project, d.Name) { On = release, Latest = d.Latest });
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
            try
            {
                trial = await Task.Run(() =>
                {
                    var it = s.Trial(features, draft.On);
                    it = it with { LeftOut = FeatureMap.LeftOut(s, [.. features, .. it.Along, .. draft.On is { } on ? s.Holds(on) : []]) };
                    return TakenOff(s, features, draft.On) is { } off ? it with { Warnings = [off, .. it.Warnings] } : it;
                });
            }
            catch (Exception ex) when (IsTrouble(ex)) { problem = ex.Message; }
            if (RForm is not { } now || now with { Name = draft.Name } != draft) return;
            RForm = now with { Trial = trial, Problem = problem };
            data.Refresh();
        }
    }

    /// <summary>What someone else has released that a release of these features would take off main again; null when nothing.</summary>
    private static string? TakenOff(Solution s, List<string> features, string? on)
    {
        if (s.LatestRelease() is not { Other: { } who } latest || latest.Release.Name == on) return null;
        var left = s.Holds(latest.Release.Name).Except(features).Except(on is null ? [] : s.Holds(on)).Select(f => "/" + f).ToList();
        return left.Count == 0 ? null : $"{latest.Release.Name}, which {who} released, has {string.Join(", ", left)}, and this one won't: build on {latest.Release.Name} to keep that";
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
    /// <param name="sure">The user was asked about what speaks against it (<see cref="IDoubtsReleases"/>).</param>
    public async Task Release(string? name, bool sure = false)
    {
        name = (name ?? "").Trim();
        if (RForm is not { } d || solutions.Proj(d.Project) is not { } p || solutions.Sol(p.Id) is not { } s || name.Length == 0) return;
        if (ReleaseNameProblem(name) is { } problem) { notices.Fail(problem); return; }
        if (!GitRepo.IsBranchName(name)) { notices.Fail($"“{name}” can't be a git tag name."); return; }
        var (picked, uses) = picks.Selection(p.Id);
        if (picked.Count == 0) return;
        if (Also is { } also && (also.Problem(p, d.On, name) ?? await also.Refuses(p, name)) is { } not)
        {
            if (RForm is { } open) RForm = open with { Name = name };   // it stays in the box, for when that is settled
            notices.Fail($"Not released: {not}");
            return;
        }
        if (RForm is null) return;
        if (!sure && hooks.Of<IDoubtsReleases>().Select(x => x.Doubt(p, d.On)).OfType<string>().ToList() is { Count: > 0 } doubts)
        {
            RForm = RForm with { Name = name };   // it stays in the box when the answer is no
            notices.Ask($"Release {name} as it is?", string.Join("\n", doubts) + "\n\nThe release may not work. You can make it all the same.", () => _ = Release(name, sure: true), "Release anyway");
            return;
        }
        var features = picked.Concat(uses).ToList();
        if (p.Remote is not null && s.HasMetGitHub && !await IsLatest(p, s, d)) return;
        RForm = null;
        var steps = p.Remote is null ? 1 : 2;
        publishing.Progress(0, steps, $"Releasing {name}: putting together {Plural(features.Count, "feature")}…");
        data.Commit();
        List<string>? created = null;
        var stays = true;
        try
        {
            (created, var kept) = await Task.Run(() => s.Release(name, features, d.On));
            tree.ForgetTree();
            var what = $"Released {name}: {string.Join(", ", created.Select(f => "/" + f))} on "
                       + (d.On is null ? "the original code. Nothing else from earlier releases is in it." : $"{d.On}, with everything {d.On} has.")
                       + (kept is null ? "" : $" /{s.Trunk} had commits that weren't releases: they are kept in /{kept}.")
                       + (FeatureMap.LeftOutText(FeatureMap.LeftOut(s, [.. created, .. d.On is { } below ? s.Holds(below) : []])) is { } left ? " " + left : "");
            if (p.Remote is null)
                notices.Problem = new Problem(what + " No GitHub repository is set, so it stays in this folder.", Good: true);
            else
            {
                publishing.Progress(1, steps, $"Releasing {name}: publishing it to GitHub…");
                var unkept = await notes.Keep(p, s);
                var sent = RepositoryNotes.Told(await Send(p, s, name), unkept);
                notes.MarkPushed(p, s, created);
                Safely(() => notes.Learn(p, s), false);
                notices.Problem = new Problem(what + $" Published to {p.Remote} as {s.Trunk}, tagged {name}." + (sent.Note is { } note ? " " + note : ""), Good: true);
            }
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (OvertakenException ex) { stays = false; await StartOver(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = created is not null
                ? new Problem($"Released {name} in this folder, but not all of it is on GitHub: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name))
                : new Problem($"Not released: {ex.Message}");
        }
        if (created is not null && stays) await PutInFolder(p, s, name);
        notices.Busy = null;
        data.Commit();
    }

    /// <summary>Puts a release into the project's folder for them, when it has one, and adds how that went to what is said of the release.</summary>
    private async Task PutInFolder(Project p, Solution s, string name)
    {
        if (Also is not { } also || also.Where(p) is not { } to) return;
        notices.Busy = $"Putting {name} into {to}…";
        data.Commit();
        var (ok, text) = await also.Put(p, s, name);
        var said = notices.Problem ?? new Problem($"Released {name}.", Good: true);
        // One that isn't on GitHub yet is tried again for that; what is missing in the folder is told all the same.
        notices.Problem = ok || !said.Good ? said with { Text = $"{said.Text} {text}" } : new Problem($"{said.Text} {text}", "Try again", () => _ = Again());
        notices.Busy = null;
        data.Commit();

        async Task Again()
        {
            notices.Problem = null;
            await PutInFolder(p, s, name);
        }
    }

    /// <summary>
    /// Sees whether someone else has released since the box was opened: then it shows the release on top of theirs, to be
    /// looked at first. Without a connection the release is made here, and publishing it says what is wrong.
    /// </summary>
    private async Task<bool> IsLatest(Project p, Solution s, ReleaseDraft draft)
    {
        notices.Busy = "Looking for what others released…";
        data.Commit();
        try { await teammates.Get(p, s); }
        catch (Exception ex) when (IsTrouble(ex)) { /* publishing says so */ }
        notices.Busy = null;
        if (Safely(s.LatestRelease, null) is not { Other: { } who } latest || latest.Release.Name == draft.Latest)
        {
            data.Commit();
            return true;
        }
        notices.Problem = new Problem($"Not released yet: {who} has released {latest.Release.Name} meanwhile. Yours builds on it now, so nothing of theirs is lost. Look at it, then release it.");
        BeginRelease();
        return false;
    }

    /// <summary>Publishes a release. A feature someone else has gone on with gets their work first, and goes with both.</summary>
    private async Task<Sent> Send(Project p, Solution s, string name, string? replace = null, Action<long>? sending = null)
    {
        try { return await Task.Run(() => s.PublishRelease(name, replace, sending)); }
        catch (BehindException)
        {
            // The release itself is there.
            var got = await teammates.Get(p, s);
            var clashes = got.Clashes.Where(c => s.Holds(name).Contains(c.Feature)).ToList();
            if (clashes.Count == 0) return await Task.Run(() => s.PublishRelease(name, progress: sending));
            return new Sent([], 0, teammates.Settle(p, s, clashes, "").Text);
        }
    }

    /// <summary>Someone else's release got to GitHub first: takes this one back, gets theirs, and opens the box again on top of it.</summary>
    private async Task StartOver(Project p, Solution s, string name, OvertakenException e)
    {
        var first = string.Join(", ", e.Theirs.Select(t => $"{t.Name} by {t.By}"));
        try
        {
            await Task.Run(() => s.TakeBack(name, e.Theirs.Select(t => t.Name)));
            await teammates.Get(p, s);
            notices.Problem = new Problem($"{name} wasn't released: {first} came first. Yours builds on it now, so nothing of theirs is lost. Look at it, then release it." + Also?.LeftIn(p, name));
            BeginRelease();
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = new Problem($"{name} isn't published: {first} came first, and it couldn't be put on top of that. {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name));
        }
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
            () => _ = PublishRelease(p, s, name, e.Tip), "Publish anyway");
    }

    private async Task PublishRelease(Project p, Solution s, string name, string? replace = null)
    {
        var what = $"Publishing {name}…";
        notices.Busy = what;
        data.Commit();
        try
        {
            var sending = publishing.Sending(what);
            var unkept = await notes.Keep(p, s);
            var sent = RepositoryNotes.Told(await Send(p, s, name, replace, sending), unkept);
            notes.MarkPushed(p, s, s.WorkFeatures().Select(f => f.Name));
            Safely(() => notes.Learn(p, s), false);
            notices.Problem = new Problem($"Published {name} to {p.Remote} as {s.Trunk}, tagged {name}."
                + (replace is not null ? " It replaced the commits made there outside spaice." : "") + (sent.Note is { } note ? " " + note : ""), Good: true);
        }
        catch (OutsideChangesException ex) { AskReplace(p, s, name, ex); }
        catch (OvertakenException ex) { await StartOver(p, s, name, ex); }
        catch (Exception ex) when (IsTrouble(ex))
        {
            notices.Problem = new Problem($"{name} is not all published: {ex.Message}", "Try again", () => _ = PublishRelease(p, s, name));
        }
        notices.Busy = null;
        data.Commit();
    }
}

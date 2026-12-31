using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Changes;
using spaice.dev.App.Checks;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.App.Tasks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Shipping;

/// <summary>
/// Features that fail when they are built together belong to no one feature, so nobody can say up front where to fix that.
/// An agent finds out: it reads them as they were put together, changes nothing, and says which of them should change. Once
/// the user agrees, each gets a task for its part, recorded there like any other. When those are done, the same features
/// are built together again.
/// </summary>
[Part]
public sealed class TogetherFix(AppData data, Activity activity, Notices notices, Solutions solutions, Together together, Releases releases, AgentTurns agents, Runs runs,
    Period period, Navigation go) : IFollowsTasks, IFollowsProjects, IBriefs
{
    public const string Schema = """
        {"type":"object","properties":{"cause":{"type":"string"},"parts":{"type":"array","items":{"type":"object","properties":{
        "feature":{"type":"string"},"name":{"type":"string"},"work":{"type":"string"},"uses":{"type":"array","items":{"type":"string"}}},"required":["feature","work"]}}},"required":["cause","parts"]}
        """;

    private static string Key(Project p) => "build:" + p.Id;

    /// <summary>Who is asked: the project's agent, since the question belongs to no one feature.</summary>
    public static AgentInfo AgentOf(Project p)
    {
        var agent = Roles.AgentOf(p);
        return Roles.Called(agent, Roles.SetupOf(p, null, agent).Model);
    }

    // ---------- finding out ----------

    /// <summary>Whether an agent is looking for the cause.</summary>
    public bool IsFinding(Project p) => activity.IsRunning(Key(p));

    /// <summary>Stops it; returns whether it was.</summary>
    public bool Stop(Project p)
    {
        var finding = IsFinding(p);
        activity.Stop(Key(p));
        return finding;
    }

    /// <summary>The tasks that are to make the features pass that were built together last, while they are open.</summary>
    public List<WorkTask> OpenFixes(Project p) => p.Together is { } last ? data.D.Tasks.Where(t => !t.Done && t.Project == p.Id && t.Mends?.Check == last.Id).ToList() : [];

    /// <summary>What goes on about it, in a line; null when nothing does.</summary>
    public string? NowText(Project p)
        => IsFinding(p) ? $"{AgentOf(p).Name} is looking for why they don't pass together…"
            : OpenFixes(p) is { Count: > 0 } open ? $"{Listed(open.Select(t => $"“{t.Title}” in /{t.Feature}").ToList())} {(open.Count == 1 ? "is" : "are")} to fix it. Mark {(open.Count == 1 ? "it" : "them")} as done, and they are built together again."
            : null;

    /// <summary>Why no agent can be asked about it now, or null.</summary>
    public string? Problem(Project p, string? on)
        => NowText(p) is { } now ? now
            : together.StateOf(p, on) != CheckState.Failed ? "The ticked features didn't fail together as they are now, so there is nothing to fix. /build builds them."
            : p.Together!.Code is null ? FeatureChecks.HowItFailed(p.Together) + ". That isn't for an agent to fix: look at the command in the project's settings."
            : !Directory.Exists(together.FolderOf(p)) ? "The folder they were built in is gone. Build them together again first (/build)."
            : null;

    /// <summary>Has an agent find out which of the features should change, and what. Returns why nothing came of it, or null.</summary>
    public async Task<string?> Find(Project p, string? on)
    {
        if (Problem(p, on) is { } problem) return problem;
        if (solutions.Sol(p.Id) is not { } s) return "The project can't be opened.";
        var (last, agent) = (p.Together!, AgentOf(p));
        (last.Cause, last.Fix) = (null, []);
        var cancel = activity.Runs(Key(p));
        notices.Problem = null;
        data.Commit();
        AgentResult result;
        try
        {
            var done = data.D.Tasks.Where(t => t.Project == p.Id && t.Recordings.Count > 0).OrderByDescending(t => t.Recordings[^1].Time).ToLookup(t => t.Feature, t => t.Title);
            var purposes = new Dictionary<string, string>(p.Purposes);
            var prompt = await Task.Run(() => FindPrompt(s, last, purposes, done));
            result = await agents.Ask(agent, p, new AgentRequest(together.FolderOf(p), prompt, null, [], AgentMode.ReadOnly, Schema: Schema), _ => { }, cancel.Token);
        }
        catch (Exception ex) { result = new AgentResult(null, null, ex.Message); }
        var stopped = cancel.IsCancellationRequested;
        activity.Ran(Key(p));
        data.Commit();
        if (stopped) return "Stopped: nothing was changed.";
        if (result.Error is { } error) return $"{agent.Name} couldn't find out why: {error}";
        if (p.Together != last) return "They were built again meanwhile. Ask again if they still don't pass.";
        if (Parse(result.Reply, last.Features) is not var (cause, parts)) return $"{agent.Name} couldn't say which of the features should change. Ask again, or look yourself (/build show, /build open).";
        (last.Cause, last.Fix) = (cause, parts);
        data.Commit();
        return null;
    }

    private static string FindPrompt(Solution s, TogetherCheck last, Dictionary<string, string> purposes, ILookup<string, string> done)
    {
        var sb = new StringBuilder()
            .AppendLine($"These features of a solution were put together, as a release would have them, and “{last.Failed}” ended with code {last.Code}. This folder has them together. Find out why it fails, and which of the features should change. Read only: change nothing.")
            .AppendLine().AppendLine("Each feature is a branch of its own that doesn't have the others' work, but for those it uses. So the fix can't be made here: it is made in one of them, by an agent who works there. The features:");
        foreach (var f in last.Features)
        {
            var own = Safely(() => s.OwnFiles(f), []);
            var uses = Safely(() => FeatureMap.AllUses(s, f).ToList(), []);
            sb.AppendLine($"- /{f}: {(purposes.GetValueOrDefault(f) is { Length: > 0 } why ? OneLine(why, 200) : "no purpose given")}."
                          + (own.Count > 0 ? $" Changed: {string.Join(", ", own.Keys.Order(StringComparer.Ordinal).Take(30))}{(own.Count > 30 ? ", …" : "")}." : "")
                          + (uses.Count > 0 ? $" Uses {string.Join(", ", uses.Select(u => "/" + u))}." : "")
                          + (done[f].Any() ? $" Done there, newest first: {string.Join("; ", done[f].Take(6).Select(t => OneLine(t, 100)))}." : ""));
        }
        return sb.AppendLine().AppendLine("The end of what the command said:").AppendLine().AppendLine(last.Said).AppendLine()
            .AppendLine("Decide where to fix it:")
            .AppendLine("- Change as few features as can be: one, if that is enough. Only those listed above.")
            .AppendLine("- Prefer a fix after which each still works without the others. Only where a feature can't do without another one's work, name that one in \"uses\": from then on the two are always released together.")
            .AppendLine("- With several parts, each is made by another agent at the same time, who doesn't see the others' work. So no part may need what another one makes.")
            .AppendLine("- \"work\" says what to change in that feature, in a few sentences, with the names and values it has to go by, for someone who hasn't read this.")
            .AppendLine("- \"cause\" says why it fails, in a sentence or two, for the user.")
            .AppendLine("- \"name\" is what the part is called: " + TaskNames.Rule + ".")
            .AppendLine("- If the cause isn't in the code, a missing program or setting for example, leave \"parts\" empty and say in \"cause\" what the user should do.")
            .Append("""Reply with JSON only: {"cause":"...","parts":[{"feature":"/Banner","name":"...","work":"...","uses":[]}]}""").ToString();
    }

    /// <summary>What the agent found: why they fail, and what to change in which of the features (none when it isn't in the code). Null when it doesn't say.</summary>
    public static (string Cause, List<PlanPart> Parts)? Parse(string? reply, IReadOnlyCollection<string> features)
    {
        if (JsonReply.List(reply, "parts") is not { } items || JsonReply.Text(reply, "cause")?.Trim() is not { Length: > 0 } cause) return null;
        var parts = new List<PlanPart>();
        foreach (var x in items)
        {
            var (feature, work) = ((JsonReply.Text(x, "feature") ?? "").Trim().Trim('/'), (JsonReply.Text(x, "work") ?? "").Trim());
            if (!features.Contains(feature) || work.Length == 0) continue;
            Put(parts, new PlanPart
            {
                Feature = feature, Name = TaskNames.Clean(JsonReply.Text(x, "name")) ?? "", Work = work,
                Uses = JsonReply.Texts(x, "uses").Select(u => u.Trim().Trim('/')).Where(features.Contains).ToList(),
            });
        }
        return items.Count > 0 && parts.Count == 0 ? null : (cause, parts);
    }

    /// <summary>Adds a part, to the one in the same feature when there is one. A feature doesn't use itself, or one it is in.</summary>
    private static void Put(List<PlanPart> parts, PlanPart part)
    {
        if (parts.Find(x => x.Feature == part.Feature) is { } same)
        {
            same.Work += "\n" + part.Work;
            same.Uses = same.Uses.Union(part.Uses).ToList();
            part = same;
        }
        else parts.Add(part);
        part.Uses = part.Uses.Distinct().Where(u => FeatureMap.Usable(part.Feature, u)).ToList();
    }

    // ---------- the user's say ----------

    /// <summary>What a part would have its feature use that it doesn't yet: they are always released together then.</summary>
    public List<string> NewUses(Project p, PlanPart part)
        => part.Uses.Count > 0 && solutions.Sol(p.Id) is { } s ? part.Uses.Except(Safely(() => FeatureMap.AllUses(s, part.Feature), [])).ToList() : [];

    /// <summary>What the agent suggests, for the chat; null when it suggests nothing now.</summary>
    public string? FixText(Project p)
    {
        if (p.Together is not { Cause: { } cause } last) return null;
        if (last.Fix.Count == 0) return cause + "\nThat isn't for an agent to fix in the code.";
        var parts = last.Fix.Select((x, i) => $"\n{i + 1}. /{x.Feature}: {x.Work}" + (NewUses(p, x) is { Count: > 0 } uses ? "\n" + UsesText(x, uses) : ""));
        return cause + string.Concat(parts) + $"\n/build go starts {(last.Fix.Count == 1 ? "it" : "them")}, /build move <number> <feature> puts one in another feature, /build cancel drops {(last.Fix.Count == 1 ? "it" : "them")}.";
    }

    public static string UsesText(PlanPart part, List<string> uses)
        => $"/{part.Feature} would use {Listed(uses.Select(u => "/" + u).ToList())} from then on: they are always released together.";

    /// <summary>Puts a part of the fix in another of the features. Returns why it can't be, or null.</summary>
    public string? Move(Project p, int number, string to)
    {
        if (p.Together is not { Fix: { Count: > 0 } parts } last) return NoFix;
        if (number < 1 || number > parts.Count) return $"/build move <1–{parts.Count}> <feature>";
        to = to.Trim().Trim('/');
        if ((last.Features.Find(f => f.Equals(to, StringComparison.OrdinalIgnoreCase)) ?? last.Features.Find(f => f.EndsWith("/" + to, StringComparison.OrdinalIgnoreCase))) is not { } feature)
            return $"/{to} isn't one of the features that were built together: {string.Join(", ", last.Features.Select(f => "/" + f))}.";
        var part = parts[number - 1];
        if (part.Feature == feature) return null;
        var at = new List<PlanPart>(parts);
        at.Remove(part);
        part.Feature = feature;
        Put(at, part);
        last.Fix = at;
        data.Commit();
        return null;
    }

    /// <summary>Drops what the agent suggested; returns whether there was anything.</summary>
    public bool Drop(Project p)
    {
        if (p.Together is not { Cause: not null } last) return false;
        (last.Cause, last.Fix) = (null, []);
        data.Commit();
        return true;
    }

    private const string NoFix = "There is no fix to answer. /build fix has the agent look for one.";

    /// <summary>Goes ahead: each part becomes a task in its feature, and their agents start. Returns why not, or null.</summary>
    public string? Go(Project p)
    {
        if (p.Together is not { Fix: { Count: > 0 } parts, Cause: { } cause } last) return NoFix;
        if (solutions.Sol(p.Id) is not { } s) return "The project can't be opened.";
        if (activity.Shaping(p.Id) is { } shaping) return shaping;
        if (parts.Find(x => !s.HasFeature(x.Feature)) is { } gone) return $"/{gone.Feature} isn't there any more. Build them together again (/build).";
        s.Touch();
        period.StretchPeriodToNow();
        var mends = new Mending { Check = last.Id, Ticked = last.Ticked, On = last.On, Folder = together.FolderOf(p) };
        var tasks = parts.Select(x => new WorkTask
        {
            Id = NewId("t-"), Node = Tree.NodeId(p.Id, x.Feature), Title = x.Name.Length > 0 ? x.Name : TitleOf(x.Work), Unnamed = x.Name.Length == 0, Time = Now,
            Queued = FixPrompt(last, cause, x), Uses = x.Uses, Mends = mends,
        }).ToList();
        (last.Cause, last.Fix) = (null, []);
        data.D.Tasks.AddRange(tasks);
        go.GoTo(tasks[0]);
        data.Commit();
        foreach (var t in tasks) activity.GoesOn(Begin(t, p, s));
        return null;
    }

    private async Task Begin(WorkTask t, Project p, Solution s)
    {
        if (await runs.RunQueued(t, p, s) || t.Queued is null) return;
        // It couldn't begin: the user can prompt it from here on.
        t.Say("note", "This couldn't begin by itself. What it was to do:\n\n" + t.Queued);
        t.Queued = null;
        data.Commit();
    }

    private static string FixPrompt(TogetherCheck last, string cause, PlanPart part)
    {
        var others = last.Fix.Where(x => x != part).Select(x => $"\n- /{x.Feature}: {x.Work}").ToList();
        return $"""
            {part.Work}

            This is to make “{last.Failed}” pass with {Listed(last.Features.Select(f => "/" + f).ToList())} together, as a release would have them. Why it doesn't: {cause}
            {(others.Count > 0 ? $"\nOther agents do the rest in the features it belongs to, so leave that:{string.Concat(others)}\n" : "")}
            Your folder has only this feature and those it uses, so the command can't show here that they fit. They are built together again once this task is done.

            The end of what the command said:

            {last.Said}

            This feature has to go on doing what it was made for, also without the others. Change nothing else. If the cause turns out to be elsewhere, change nothing and say so.
            """;
    }

    /// <summary>
    /// Where its agent can read the features together. It isn't in the prompt, which the chat shows and others may get to
    /// read: it is a folder of this computer.
    /// </summary>
    public IEnumerable<BriefSection> Brief(WorkTask t, string? copy)
    {
        if (t.Mends is not { Folder: var folder } || !Directory.Exists(folder)) yield break;
        yield return new(1, _ => $"To see what this feature's work meets, read the features as they were put together, in {folder}. Change nothing there: only what you change in your own folder is recorded.");
    }

    // ---------- building them again ----------

    /// <summary>What to build again once no task for it is open: something was recorded for it.</summary>
    private readonly Dictionary<string, (string Project, Mending Mends)> _again = new(StringComparer.Ordinal);

    public Task Completed(WorkTask t, Recording? made)
    {
        if (t.Mends is { } mends && made is not null) _again[mends.Check] = (t.Project, mends);
        BuildAgain();
        return Task.CompletedTask;
    }

    /// <summary>The last one open may have been rejected.</summary>
    public void Freed(string project, WorkTask? but = null) => BuildAgain();

    private void BuildAgain()
    {
        foreach (var (check, (project, mends)) in _again.ToList())
        {
            var tasks = data.D.Tasks.Where(t => t.Mends?.Check == check).ToList();
            if (tasks.Exists(t => !t.Done)) continue;
            _again.Remove(check);
            if (solutions.Proj(project) is { Checks.Count: > 0 } p) activity.GoesOn(BuildAgain(p, mends, tasks.Where(t => !t.Rejected).ToList()));
        }
    }

    private async Task BuildAgain(Project p, Mending mends, List<WorkTask> tasks)
    {
        if (solutions.Sol(p.Id) is not { } s || mends.Ticked.Where(s.HasFeature).ToList() is not { Count: > 0 } ticked) return;
        var run = together.Build(p, ticked, FeatureMap.Brings(s, ticked), mends.On);
        var why = await run.Ended.Task;
        if (run.Cancel.IsCancellationRequested || why is null && p.Together is null) return;
        void Say(string who, string text) { foreach (var t in tasks) t.Say(who, text); }
        if (why is null && p.Together is { Failed: null })
            Say("note", $"Built {run.Name} together again: {string.Join(", ", p.Checks)} {(p.Checks.Count == 1 ? "passes" : "pass")}.");
        else
        {
            var text = why is not null ? $"{run.Name} can't be built together again: {why}" : $"{FeatureChecks.HowItFailed(p.Together!)} with {run.Name} together.";
            Say("error", text + (why is null && FeatureChecks.SaidLast(p.Together!) is { Length: > 0 } said ? "\n\n" + said : ""));
            // Not over a dialog, which would take it for its own.
            var on = releases.Below(p);
            if (!activity.InDialog) notices.Problem = why is null && Problem(p, on) is null ? new Problem(text, $"Ask {AgentOf(p).InText} to fix it", () => _ = FindOrSay(p, on)) : new Problem(text);
        }
        data.Commit();
    }

    private async Task FindOrSay(Project p, string? on)
    {
        if (await Find(p, on) is { } why) notices.Fail(why);
    }

    /// <summary>Features were renamed or deleted: what is to be built again follows. How they did together was said of the old ones.</summary>
    public void Moved(Project p, Func<string, string?> path)
    {
        if (p.Together is { } last && last.Features.Exists(f => path(f) != f)) p.Together = null;
        foreach (var mends in data.D.Tasks.Where(t => t.Project == p.Id).Select(t => t.Mends).OfType<Mending>().Distinct())
            mends.Ticked = mends.Ticked.Select(path).OfType<string>().ToList();
    }
}

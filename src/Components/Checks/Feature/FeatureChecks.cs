using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Tasks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Checks;

/// <summary>Two tasks' work can be put together without a clash and still not work together. So the user can have the project's build and test commands run on a feature, in a folder of their own: the feature's recorded files, with those of the features it uses.</summary>
[Part]
public sealed class FeatureChecks(AppData data, CheckQueue queue, Tidier tidier, Notices notices, Solutions solutions, Tree tree, TaskBook book, Places places,
    Workers workers, Navigation go, Reopening reopening, Prompts prompts) : IFollowsTasks, IKnowsFeatures
{
    // ---------- how a feature stands ----------

    public CheckState CheckOf(Project p, string feature)
    {
        if (queue.Find(c => c.Project == p.Id && c.Feature == feature) is { } run) return queue.Before(run) is null ? CheckState.Running : CheckState.Waiting;
        if (!p.Checked.TryGetValue(feature, out var last) || last.Commit is null || last.With != string.Join('\n', BuildsWith.All(p))) return CheckState.None;
        // One that failed stays so until it is checked again, whatever was recorded since.
        return last.Failed is not null ? CheckState.Failed : IsAsChecked(p, feature) ? CheckState.Passed : CheckState.None;
    }

    /// <summary>Whether nothing was recorded in a feature since it was checked.</summary>
    private bool IsAsChecked(Project p, string feature) => solutions.Sol(p.Id)?.Feature(feature)?.Tip == p.Checked.GetValueOrDefault(feature)?.Commit;

    /// <summary>Whether a feature fails its check as it is now, for a reason that can be in its code.</summary>
    public bool CanFix(Project p, string feature) => CheckOf(p, feature) == CheckState.Failed && p.Checked[feature].Code is not null && IsAsChecked(p, feature);

    /// <summary>How a feature stands with its check, in a line; null when there is nothing to say.</summary>
    public string? CheckText(Project p, string feature)
        => CheckOf(p, feature) switch
        {
            CheckState.Running => $"Checking /{feature}" + (queue.First?.Command is { } now ? $": {now}…" : "…"),
            CheckState.Waiting => $"/{feature} is checked after {queue.First?.Name}.",
            CheckState.Passed => $"/{feature} passes its check ({string.Join(", ", BuildsWith.Commands(p))}; {When(p.Checked[feature].Time)}).",
            CheckState.Failed => $"{CheckQueue.HowItFailed(p.Checked[feature])} in /{feature} ({When(p.Checked[feature].Time)}).{(IsAsChecked(p, feature) ? "" : " Something was recorded since, so check it again.")}",
            _ => null,
        };

    public IEnumerable<FeatureState> StatesOf(Project p, string feature)
    {
        if (CheckText(p, feature) is not { } text) yield break;
        var state = CheckOf(p, feature);
        yield return new(state switch { CheckState.Running => "checking", CheckState.Waiting => "to check", CheckState.Failed => "fails", _ => "passes" }, text, state == CheckState.Failed ? "doesn't pass its check" : null);
    }

    /// <summary>The feature the chat is in, when it doesn't pass its check and none of its tasks is open there.</summary>
    public (Project Project, string Feature, FeatureCheck Check)? FailingHere()
        => places.Here is { } n && book.Task(data.U.Task) is null or { Done: true } && solutions.Proj(n.Project) is { } p && CheckOf(p, n.Feature) == CheckState.Failed ? (p, n.Feature, p.Checked[n.Feature]) : null;

    /// <summary>What the check of the feature the chat is in does now; null when none is going on.</summary>
    public string? CheckingHere()
        => places.Here is { } n && solutions.Proj(n.Project) is { } p && CheckOf(p, n.Feature) is CheckState.Running or CheckState.Waiting ? CheckText(p, n.Feature) : null;

    // ---------- checking ----------

    /// <summary>Notes what was recorded since a feature last passed: whoever is to fix it gets to know.</summary>
    public Task Completed(WorkTask t, Recording? made)
    {
        if (made is null || solutions.Proj(t.Project) is not { } p || BuildsWith.Commands(p).Count == 0) return Task.CompletedTask;
        if (!p.Checked.TryGetValue(t.Feature, out var last)) p.Checked[t.Feature] = last = new FeatureCheck();
        last.Tasks.Remove(t.Id);
        last.Tasks.Add(t.Id);
        data.Commit();
        return Task.CompletedTask;
    }

    /// <summary>Checks a feature when its turn comes. One that is going on has what was recorded when it began: another follows it.</summary>
    public CheckRun CheckSoon(Project p, string feature)
    {
        if (queue.Find(c => c.Project == p.Id && c.Feature == feature && c != queue.First) is { } waits) return waits;
        return queue.Queue(new CheckRun { Project = p.Id, Feature = feature, Name = "/" + feature, Work = Check });
    }

    /// <summary>Checks a feature: puts it in its folder and runs the commands there, up to the first that doesn't pass. Returns why it couldn't be, if so.</summary>
    private async Task<string?> Check(CheckRun run, Project p, Solution s)
    {
        var (feature, cancel) = (run.Feature!, run.Cancel.Token);
        if (!p.Checked.TryGetValue(feature, out var last)) p.Checked[feature] = last = new FeatureCheck();
        // Those recorded from here on may not be in it.
        var tasks = last.Tasks.ToList();
        await tidier.Tidying;
        if (cancel.IsCancellationRequested) return null;
        var (tip, clashes) = await Task.Run(() => queue.Put(p, s, feature));
        if (clashes.Count > 0) return $"it and a feature it uses both changed {string.Join("; ", clashes.Take(5))}.";
        if (!await queue.Try(run, queue.CheckFolder(p.Id, feature), BuildsWith.All(p), last)) return null;
        last.Commit = tip;
        if (last.Failed is null) last.Tasks.RemoveAll(tasks.Contains);
        return null;
    }

    // ---------- having it fixed ----------

    /// <summary>The task whose agent is asked to make a feature pass: the last one recorded since it did, which knows what it changed.</summary>
    public WorkTask? FixerOf(Project p, string feature)
        => p.Checked.GetValueOrDefault(feature)?.Tasks.Select(book.Task).OfType<WorkTask>().LastOrDefault(t => t.Feature == feature && t.Project == p.Id && !book.IsQuestion(t));

    /// <summary>
    /// Has the agent make a feature pass its check: in the last task recorded since it did, which is opened again, or in a
    /// new task when there is none.
    /// </summary>
    public async Task FixCheck(string projectId, string feature)
    {
        if (solutions.Proj(projectId) is not { } p || tree.Node(Tree.NodeId(projectId, feature)) is not { } n) return;
        if (!CanFix(p, feature) || p.Checked[feature] is not { Code: { } code, Failed: { } command } last)
        {
            notices.Fail(CheckOf(p, feature) == CheckState.Failed ? CheckText(p, feature) + (p.Checked[feature].Code is not null ? "" : " That isn't for an agent to fix: look at the command in the project's settings.")
                : CheckText(p, feature) is { } now ? now + " There is nothing to fix now." : $"/{feature} has no check that failed.");
            return;
        }
        var t = FixerOf(p, feature);
        var since = last.Tasks.Select(book.Task).OfType<WorkTask>().Select(x => $"- {x.Title}").ToList();
        var text = $"""
            Make “{command}” pass again

            It was run on everything recorded in this feature{(t is null ? "" : ", this task's work included")}, together with the features it uses, and ended with code {code}. Work that was put together without a clash can still not fit together.
            {(since.Count > 1 ? "\nRecorded since it last passed, oldest first:\n" + string.Join('\n', since) + "\n" : "")}
            The end of what it said:

            {last.Said}

            Find out why and fix it, so that it passes and all this work still does what it was made for. Change nothing else. Don't run it yourself: the user has spaice run it again when you have finished. If the cause isn't in the code, a missing program or setting for example, change nothing and say what the user should do.
            """;
        if (t is { Done: true })
        {
            await reopening.ToggleDone(t.Id);
            if (t.Done) return;   // the reason shows as the problem
        }
        if (t is not null) go.GoTo(t);
        else
        {
            if (data.U.Node != n.Id) go.SelectNode(n.Id);
            go.ClearTask();
        }
        if (prompts.Start(text, note: t is null ? null : $"{workers.AgentOf(t).Name} is asked to make “{command}” pass. Look at the result, test it if you like, and mark the task as done again.") is { } work) await work;
    }
}

using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.Changes;

namespace spaice.dev.Projects;

/// <summary>Has the agent plan a project's features, for the user to go over in the dialog.</summary>
[Part]
public sealed class Mapping(AppData data, Activity activity, Notices notices, Solutions solutions, Tree tree, TaskBook book, Workers workers, AgentTurns agents,
    ReadingCopies copies, ProjectForms forms)
{
    /// <summary>What the planning is doing now, for the dialog.</summary>
    public string PlanningNow { get; private set; } = "";

    /// <summary>
    /// Asks the agent, in one run that only reads, for the tree of the described project's features: what each is for, which
    /// of the files there belong to it, and what it uses. ChangeGraph reads the code first, so the agent gets the files and
    /// what they declare instead of having to find them. The answer is shown for review; nothing is made.
    /// </summary>
    public async Task PlanFeatures()
    {
        if (forms.PForm is not { Step: "describe" or "review" } f || activity.PlansFeatures || activity.MakesFeatures) return;
        var description = f.Description.Trim();
        if (description.Length == 0) { notices.Fail("Describe the project first: what it is and what it should do."); return; }
        if (f.ProjectId is { } id && workers.InUse(id) is { } use) { notices.Fail(use); return; }
        var agent = f.Worker;
        var s = f.Opened;
        var cancel = activity.Runs(Activity.PlanKey);
        notices.Problem = null;
        Step($"Reading the code in {f.Folder}…");
        void Step(string now) { PlanningNow = now; data.Commit(); }

        List<PlannedFeature>? plan = null;
        string? error = null;
        try
        {
            var trunk = f.FromMain && s?.Ahead is { CanMove: true };
            var copy = s is not null && s.Head.Length > 0 && !s.IsTrunk(s.Head) ? copies.CopyFolder(f.ProjectId ?? "new", s.Trunk) : null;
            f.Code = await Task.Run(() =>
            {
                if (copy is not null) s!.ExportStart(copy, trunk);
                return Solution.ReadCode(f.Folder, s?.StartCommit(trunk));
            }, cancel.Token);
            Step($"{agent.Name} is planning the features…");
            var there = Existing(f);
            var asked = book.Task(f.Asked) is { Session: { } session } q && workers.AgentOf(q).Id == agent.Id ? session : null;
            var request = new AgentRequest(f.Folder, FeaturePlans.PlanPrompt(description, f.Code, there, copy), asked, [], AgentMode.ReadOnly, Fork: asked is not null,
                Schema: FeaturePlans.PlanSchema, Model: f.Setup.Model, Effort: f.Setup.Effort, Read: copy, Home: data.DataFolder, Rules: f.Way?.Rules);
            var result = await agents.Runner(agent).RunAsync(request, _ => { }, cancel.Token);
            plan = result.Error is null ? FeaturePlans.ParsePlan(result.Reply) : null;
            error = result.Error;
            if (plan is { Count: > 0 })
            {
                plan = FeaturePlans.Beside(plan, there);
                if (plan.Count(x => x.Depth == 0) > FeaturePlans.MostTopFeatures && plan.Exists(x => x is { Depth: 0, Exists: false }) && !cancel.IsCancellationRequested)
                {
                    Step($"{agent.Name} is grouping the features…");
                    var again = await agents.Runner(agent).RunAsync(request with { Prompt = FeaturePlans.GroupPrompt(plan), Session = null, Fork = false }, _ => { }, cancel.Token);
                    // One more try, not a must: what came of the first is shown if this gave nothing better.
                    if (again.Error is null && FeaturePlans.ParsePlan(again.Reply) is { Count: > 0 } grouped && FeaturePlans.Beside(grouped, there) is var better
                        && better.Count(x => x.Depth == 0) < plan.Count(x => x.Depth == 0))
                        plan = FeaturePlans.WithFilesOf(better, plan);
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        activity.Ran(Activity.PlanKey);
        if (forms.PForm != f) return;   // closed meanwhile
        if (plan is null or { Count: 0 })
        {
            notices.Fail($"{agent.Name} couldn't plan the features: " + (error ?? "its answer had no usable features."), "Try again", () => _ = PlanFeatures());
            return;
        }
        f.Plan = plan;
        f.Step = "review";
        data.Commit();
    }

    /// <summary>The features the form's project has already, in the order the tree shows them.</summary>
    private List<PlannedFeature> Existing(ProjectForm f)
    {
        if (f.Opened is not { } s) return [];
        var p = solutions.Proj(f.ProjectId);
        if (p is null) return s.WorkFeatures().Select(x => new PlannedFeature { Path = x.Name, Exists = true }).ToList();
        return tree.Subtree(Tree.NodeId(p.Id, s.Trunk)).Skip(1).Select(id => tree.Node(id)!.Feature)
            .Select(x => new PlannedFeature { Path = x, Purpose = p.Purposes.GetValueOrDefault(x, ""), Files = [.. p.Files.GetValueOrDefault(x, [])], Exists = true }).ToList();
    }

    /// <summary>
    /// Keeps or drops a proposed feature: dropping one drops what is under it; keeping one keeps the features above it.
    /// </summary>
    public void KeepPlanned(string path, bool keep)
    {
        if (forms.PForm is not { Step: "review" } f) return;
        foreach (var x in f.Plan.Where(x => !x.Exists))
            if (keep ? path == x.Path || path.StartsWith(x.Path + "/", StringComparison.Ordinal) : x.Path == path || x.Path.StartsWith(path + "/", StringComparison.Ordinal))
                x.Keep = keep;
        data.Refresh();
    }

    /// <summary>
    /// Moves a proposed feature, with what is under it: "under" another one (or main, for the top level), or "before" or
    /// "after" one, beside it. Nothing is made yet, so any place will do; one that is there already keeps its parent.
    /// </summary>
    public bool MovePlanned(string path, string where, string target)
    {
        if (forms.PForm is not { Step: "review" } f || activity.PlansFeatures || activity.MakesFeatures || f.Plan.Find(x => x.Path == path) is not { } x) return false;
        var top = target.Length == 0 || f.Plan.TrueForAll(y => y.Path != target);
        if (top && (where != "under" || target.Length > 0 && target != (f.Opened?.Trunk ?? "main"))) return false;
        bool In(string p, string at) => p == at || p.StartsWith(at + "/", StringComparison.Ordinal);
        if (!top && In(target, path)) return false;
        var parent = where == "under" ? top ? null : target : FeaturePlans.ParentOf(target);
        var to = parent is null ? x.Name : parent + "/" + x.Name;
        var moved = f.Plan.Where(y => In(y.Path, path)).ToList();
        if (to != path)
        {
            if (moved.Exists(y => y.Exists)) { notices.Fail($"/{path} is there already, so it stays where it is. Only new features can be moved into another one."); return false; }
            if (f.Plan.Exists(y => string.Equals(y.Path, to, StringComparison.OrdinalIgnoreCase))) { notices.Fail($"There is a {x.Name} there already."); return false; }
        }
        f.Plan.RemoveAll(moved.Contains);
        var at = top ? f.Plan.Count : f.Plan.FindIndex(y => y.Path == target);
        // Under a feature, or after it, is after all that is under it.
        if (!top && where != "before") while (at < f.Plan.Count && In(f.Plan[at].Path, target)) at++;
        f.Plan.InsertRange(at, moved);
        string Map(string p) => In(p, path) ? to + p[path.Length..] : p;
        foreach (var y in f.Plan) y.Uses = y.Uses.Select(Map).ToList();
        foreach (var y in moved) y.Path = Map(y.Path);
        foreach (var y in f.Plan) y.Uses.RemoveAll(u => !FeatureMap.Usable(y.Path, u));
        // What is kept needs the features it is in now.
        if (x.Keep) foreach (var y in f.Plan.Where(y => In(x.Path, y.Path))) y.Keep = true;
        notices.Problem = null;
        data.Refresh();
        return true;
    }

    /// <summary>
    /// Moves a proposed feature with the keyboard: "up" or "down" among those beside it, "in" to the one above it, or "out"
    /// of the one it is in. Returns the command that amounts to, or null when it can't go there.
    /// </summary>
    public string? NudgePlanned(string path, string way)
    {
        if (forms.PForm is not { Step: "review" } f) return null;
        var parent = FeaturePlans.ParentOf(path);
        var beside = f.Plan.Where(x => FeaturePlans.ParentOf(x.Path) == parent).Select(x => x.Path).ToList();
        var at = beside.IndexOf(path);
        (string Where, string Target)? to = way switch
        {
            "up" when at > 0 => ("before", beside[at - 1]),
            "down" when at >= 0 && at < beside.Count - 1 => ("after", beside[at + 1]),
            "in" when at > 0 => ("under", beside[at - 1]),
            "out" when parent is not null => ("after", parent),
            _ => null,
        };
        return to is { } t && MovePlanned(path, t.Where, t.Target) ? $"/project move {path} {t.Where} {t.Target}" : null;
    }
}

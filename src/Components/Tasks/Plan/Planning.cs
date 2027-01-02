using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Changes;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>
/// A new task's plan: before anything is made, the agent (reading only) decides which features its work belongs in,
/// reusing features that fit (an empty one especially) and proposing new ones where none does. When it all fits the
/// task's own feature the task just starts. When it spreads, the plan waits for approval; then each part in another
/// feature becomes its own task there, built and recorded once those it needs are (so those that don't need each other are
/// built at the same time), and the features that use one are linked to it: the agent gets its code to read, and it goes
/// along when they are published or released. The task itself comes last and stays open, like any task.
/// </summary>
[Part]
public sealed class Planning(AppData data, Activity activity, Notices notices, Solutions solutions, Tree tree, TaskBook book, Workers workers, AgentTurns agents,
    FeatureMap map, TaskFolders folders, JobList jobs, Navigation go, Runs runs, Removing removing, Plans plans) : IStartsTasks
{
    /// <summary>Plans a new task, then starts it in its feature, or leaves the plan for approval when it spreads. Without features there is nothing to plan.</summary>
    public Task<bool>? Starts(WorkTask t, Project p, Solution s, string prompt, CancellationTokenSource cancel)
        => Ways.Of(p).HasFeatures ? PlanThenRun(t, p, s, prompt, cancel) : null;

    public string? Asks(WorkTask t) => t.Plan is null ? null : "Review the plan first: /plan go, /plan here or /plan cancel.";

    private async Task<bool> PlanThenRun(WorkTask task, Project p, Solution s, string text, CancellationTokenSource cancel)
    {
        var planning = activity.Plans(task.Id);
        data.Commit();
        var agent = workers.AgentOf(task);
        void Ends()
        {
            planning.Dispose();
            activity.Ran(task.Id);
            agents.EndTurn(task);
        }
        try
        {
            if (await agents.Turn(task, cancel.Token)) await folders.Prepare(task, p, s, cancel.Token);
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            Ends();
            task.Say("error", ex.Message);
            jobs.JobEnds(task, JobEnd.Problem);
            data.Commit();
            return false;
        }
        AgentResult result;
        try
        {
            var request = new AgentRequest(folders.WorkFolder(task), TaskPlanPrompt(task, p, s, text), null, [], AgentMode.ReadOnly, Schema: TaskPlans.TaskPlanSchema);
            result = cancel.IsCancellationRequested ? new AgentResult(null, null, "Stopped.") : await agents.Ask(agent, p, request, _ => { }, cancel.Token, task.Feature);
        }
        catch (Exception ex)
        {
            result = new AgentResult(null, null, ex.Message);
        }
        planning.Dispose();
        if (cancel.IsCancellationRequested)
        {
            Ends();
            task.Say("note", "Stopped while planning: nothing was made. Send a prompt to work on it here.");
            jobs.JobEnds(task, null);
            data.Commit();
            return false;
        }
        if (task.Unnamed && result.Error is null && TaskNames.Clean(JsonReply.Text(result.Reply, "name")) is { } name) task.Call(name);
        var feature = task.Feature;
        var parts = result.Error is null ? Safely(() => TaskPlans.ParseTaskPlan(result.Reply, feature, s.WorkFeatures().Select(f => f.Name).ToHashSet(StringComparer.Ordinal), s.Trunk), null) : null;
        if (parts is not null) parts = Safely(() => TaskPlans.WithUsesNow(parts, feature, f => s.HasFeature(f) ? FeatureMap.AllUses(s, f) : []), parts);
        if (parts is null)
            task.Say("note", $"{agent.Name} couldn't plan where this work goes ({result.Error ?? "its answer had no plan"}), so it works on it all in /{feature}.");
        else if (TaskPlans.Spreads(parts))
        {
            Ends();
            task.Plans(parts, text);
            task.Say("note", $"This work spreads beyond /{feature}. Review where {agent.InText} suggests each part goes: nothing is made until you go ahead.");
            jobs.JobEnds(task, JobEnd.Waiting);
            data.Commit();
            return false;
        }
        return await runs.Run(task, p, s, text, cancel);
    }

    private string TaskPlanPrompt(WorkTask task, Project p, Solution s, string text)
    {
        var feature = task.Feature;
        var sb = new StringBuilder()
            .AppendLine("Plan where the work of a new task belongs in this solution, before anyone changes a file. Read only: change nothing.")
            .AppendLine().AppendLine($"The task, started in the feature /{feature}:").AppendLine(text).AppendLine()
            .AppendLine("The solution's features, with what each is for and the files it has made itself. A sub-feature builds on its parent and holds its parent's files; " +
                        "features side by side don't see each other's files unless one uses the other:");
        foreach (var f in s.WorkFeatures().OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            var own = Safely(() => f.Changes.Select(s.ChangeById).OfType<VersionControl.Model.Change>()
                .SelectMany(s.PathsOf).Distinct().Take(8).ToList(), []);
            var purpose = p.Purposes.GetValueOrDefault(f.Name) is { Length: > 0 } why ? OneLine(why, 200) : "no purpose given";
            var code = p.Files.GetValueOrDefault(f.Name, []);
            sb.AppendLine($"- /{f.Name}: {purpose}. " + (own.Count > 0 ? "Files: " + string.Join(", ", own) + "." : code.Count > 0 ? "No files of its own yet." : "No files yet.")
                          + (code.Count > 0 ? $" Of the original code: {string.Join(", ", code.Take(8))}{(code.Count > 8 ? ", …" : "")}." : ""));
        }
        sb.AppendLine()
            .AppendLine("Decide which features the work belongs in:")
            .AppendLine("- Put each part in the feature whose purpose fits it best. Reuse an existing feature that fits, an empty one especially, rather than building its work into /" + feature + ".")
            .AppendLine("- Something other features could use too (a button, a call to action, a form field) belongs in its own feature, not inside the first one that needs it.")
            .AppendLine("- Before proposing a new feature, check every feature above by name and by purpose. If one already covers the part, even in other words " +
                        "(a call to action and a CTA button are the same thing; an image and a picture are), use that one. " +
                        "Features are made to be reused: a new one that duplicates an existing one splits the work in two.")
            .AppendLine("- Only when no feature covers a part, propose a new one (\"new\": true): a sub-feature where it belongs, or a new top-level feature. " +
                        "Names use letters, digits, - _ or . (no spaces); give it a one-sentence purpose.")
            .AppendLine("- For the new ones together: " + Rules.TreeRules)
            .AppendLine("- When what a part is about is in the solution's code already and nothing in it has to change, leave its \"work\" empty: the feature is made, and nobody is sent to build what is there. " +
                        "A task that only asks to find or list features is such a one: all its parts have empty \"work\", but the last.")
            .AppendLine("- \"files\": for a new feature, the files and folders (with a / at the end) of the code there already that mainly belong to it, if any.")
            .AppendLine($"- The part for /{feature} is this task itself: put it last. The other parts come first, each before the parts that use it.")
            .AppendLine("- \"uses\" lists the features a part builds on (existing ones, or new ones in the plan), other than its own parent features. " +
                        "Whatever a part uses goes along with it when it is published or released.")
            .AppendLine("- Parts that don't use each other are built at the same time, by agents who don't see each other's work. So when a part needs something another one makes, say so in \"uses\"; " +
                        "and don't say so when it doesn't, since it would wait for nothing.")
            .AppendLine($"- If all the work fits /{feature}, reply with that one part and nothing in \"uses\".")
            .AppendLine("- \"work\" says what to build in that feature, in a few sentences, for someone who hasn't seen the task.")
            .AppendLine("- \"name\" is what the task is called, and in each part what that part is called: " + TaskNames.Rule + ".")
            .Append("""Reply with JSON only, features as full paths: {"name":"...","parts":[{"feature":"/Components/CallToAction","new":false,"purpose":"","name":"...","work":"...","uses":[]},""")
            .Append($$"""{"feature":"/{{feature}}","new":false,"purpose":"","name":"...","work":"...","uses":["/Components/CallToAction"]}]}""");
        return sb.ToString();
    }

    /// <summary>
    /// Goes ahead with a task's plan: makes its new features, a task in each other feature for its part, and builds them
    /// (<see cref="Plans.ContinuePlan"/>).
    /// </summary>
    public async Task ApproveTaskPlan(string id)
    {
        if (book.Task(id) is not { Plan: { } plan } t || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        if (activity.Shaping(p.Id) is { } use) { notices.Fail(use); return; }
        var made = plan.Where(x => x.New).ToList();
        if (made.Count > 0)
        {
            try
            {
                foreach (var x in made.Where(x => !s.HasFeature(x.Feature))) s.NewFeature(x.Feature);
            }
            catch (CgException ex) { tree.ForgetTree(); notices.Fail(ex.Message); return; }
            foreach (var x in made.Where(x => x.Purpose.Length > 0)) p.Purposes[x.Feature] = x.Purpose;
            // Files another feature has already stay with that one.
            var taken = p.Files.Where(x => x.Key != s.Trunk).SelectMany(x => x.Value).Select(x => x.TrimEnd('/')).ToHashSet(StringComparer.Ordinal);
            foreach (var x in made)
                if (x.Files.Where(f => taken.Add(f.TrimEnd('/'))).ToList() is { Count: > 0 } files) p.Files[x.Feature] = files;
            map.Tidy(p);
            if (made.Exists(x => x.Files.Count > 0)) _ = map.FindLinks(p, s);
            tree.ForgetTree();
        }
        foreach (var x in plan)
        {
            if (x.Feature == t.Feature) { x.Task = t.Id; t.Uses = x.Uses; continue; }
            if (x.Work.Length == 0) continue;   // a new feature made only as a parent, or whose code is there already
            var part = new WorkTask
            {
                Id = NewId("t-"), Node = Tree.NodeId(p.Id, x.Feature), Title = x.Name.Length > 0 ? x.Name : TitleOf(x.Work), Unnamed = x.Name.Length == 0, Time = Now,
                PartOf = t.Id, Queued = x.Work, Uses = x.Uses,
            };
            part.Say("note", $"Part of “{t.Title}”, planned from /{t.Feature}.");
            data.D.Tasks.Add(part);
            x.Task = part.Id;
        }
        t.Follows(plan);
        var steps = plan.Where(x => x.Task is not null && x.Task != t.Id).ToList();
        t.Say("note", (made.Count > 0 ? $"Made {Plural(made.Count, "feature")}: {string.Join(", ", made.Select(x => "/" + x.Feature))}. " : "")
                       + (steps.Count > 0
                           ? $"Building {Plural(steps.Count, "part")} first, each as its own task in its feature and recorded there when {workers.AgentOf(t).Name} finishes it: "
                             + string.Join("; ", steps.Select(x => $"/{x.Feature}")) + "." + (plans.ReadyParts(t).Count > 1 ? " Those that don't need each other are built at the same time." : "") + " Then this task, building on them."
                           : "Working on it here" + (t.Uses.Count > 0 ? ", building on " + string.Join(", ", t.Uses.Select(f => "/" + f)) : "") + "."));
        data.Commit();
        await plans.ContinuePlan(t.Id);
    }

    /// <summary>Drops a task's plan: works on it all in its own feature instead.</summary>
    public async Task AllHere(string id)
    {
        if (book.Task(id) is not { Plan: not null } t) return;
        t.Plan = null;
        t.Say("note", $"Working on it all in /{t.Feature}, as planned by you.");
        data.Commit();
        if (solutions.Proj(t.Project) is { } p && solutions.Sol(p.Id) is { } s) await runs.RunQueued(t, p, s);
    }

    /// <summary>Drops a task whose plan wasn't approved: nothing was made.</summary>
    public void CancelTaskPlan(string id)
    {
        if (book.Task(id) is not { Plan: not null } t) return;
        removing.RemoveTasks([t.Id]);
        go.SelectTask(null);
        data.Commit();
    }

    /// <summary>
    /// Puts a part of a plan under review in another feature: one that's there, or the new one it proposed. Into a feature
    /// another part is in, the two become one part. The parts that used it use the new place.
    /// </summary>
    public void MovePart(string taskId, string from, string to)
    {
        if (book.Task(taskId) is not { Plan: { } plan } t || from == to || from == t.Feature || solutions.Sol(t.Project) is not { } s) return;
        if (plan.FirstOrDefault(x => x.Feature == from) is not { } part) return;
        if (plan.FirstOrDefault(x => x.Feature == to) is { } same)
        {
            same.Work = (same.Work + "\n" + part.Work).Trim();
            same.Uses = same.Uses.Union(part.Uses).ToList();
            plan.Remove(part);
        }
        else
        {
            if (!s.HasFeature(to) || s.IsTrunk(to)) return;
            part.Feature = to;
            part.New = false;
            part.Purpose = "";
        }
        foreach (var x in plan)
            x.Uses = x.Uses.Select(u => u == from ? to : u).Distinct().Where(u => FeatureMap.Usable(x.Feature, u)).ToList();
        // A new feature that only held the moved one goes too.
        plan.RemoveAll(x => x.New && x.Work.Length == 0 && !plan.Any(y => y.Feature.StartsWith(x.Feature + "/", StringComparison.Ordinal)));
        // What the parts use may have changed, and with it which come first.
        t.Plan = Safely(() => TaskPlans.WithUsesNow(plan, t.Feature, f => s.HasFeature(f) ? FeatureMap.AllUses(s, f) : []), plan);
        data.Commit();
    }
}

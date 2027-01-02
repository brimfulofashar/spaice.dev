using System.Text;
using System.Text.RegularExpressions;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Changes;
using VersionControl.Storage;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>Where a change that a task asked for in another feature is, for the task's chat.</summary>
/// <param name="Task">The task it is recorded with, in the other feature.</param>
/// <param name="Begun">Whether it was begun; before that it can still be done otherwise.</param>
/// <param name="Asks">Whether it goes on only when the user says how.</param>
/// <param name="CanWait">Whether waiting for the edits that are in the way is one of the answers.</param>
public sealed record HandOverStatus(string Text, WorkTask Task, bool Begun, bool Asks, bool CanWait);

/// <summary>
/// Agents that hand work over. What a task changes is recorded in its own feature. When it needs a change in another
/// one, its agent ends its reply with a request (<see cref="HandOverIn"/>), and the change becomes a small task there:
/// <list type="bullet">
/// <item>Nobody works in the other feature: the agent that asked makes the change itself, in that task's folder.</item>
/// <item>An agent is at work there: the change waits for that run to end, and is then made in that feature's own role, while
/// the agent that asked isn't running.</item>
/// <item>There are edits not recorded yet, and nobody at work: the user says whether to go ahead beside them or to wait.</item>
/// </list>
/// Either way it is recorded in the other feature, and the task that asked goes on in the same conversation. Agents never
/// talk to each other: what one asks and the other answers goes through here, and shows in both chats.
/// </summary>
[Part]
public sealed partial class HandOvers(AppData data, Activity activity, Notices notices, Solutions solutions, TaskBook book, Workers workers, TaskFolders folders,
    ReadingCopies copies, JobList jobs, Runs runs, Removing removing, Completing completing) : IFollowsProjects, IFollowsTasks, IBriefs, IKnowsTasks, IStops
{
    int IHook.Order => 1;   // after the checks, and before a plan goes on

    /// <summary>The most changes in other features that may follow from a task before the user is asked.</summary>
    public const int HandOversMost = 5;

    // ---------- the request ----------

    [GeneratedRegex(@"^[ \t]*(?<fence>`{3,}|~{3,})[ \t]*hand-?over[ \t]*\r?\n(?<in>.*?)(?:^[ \t]*\k<fence>[ \t]*\r?$|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Request();

    [GeneratedRegex(@"^\s*feature\s*:[ \t]*(?<feature>[^\r\n]+)\r?\n(?:\s*name\s*:[ \t]*(?<name>[^\r\n]*)\r?\n)?\s*change\s*:\s*(?<work>.+)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Asked();

    /// <summary>The change in another feature that a reply asks for, with the rest of the reply; null when it asks for none.</summary>
    /// <remarks>Its name is what the task there is called; null when the agent didn't say.</remarks>
    public static (string Said, string Feature, string? Name, string Work)? HandOverIn(string? reply)
    {
        if (reply is null || Request().Match(reply) is not { Success: true } block || Asked().Match(block.Groups["in"].Value) is not { Success: true } asked) return null;
        var feature = asked.Groups["feature"].Value.Trim().Trim('`', '"').Trim('/');
        if (feature.StartsWith("main/", StringComparison.Ordinal)) feature = feature[5..];
        var work = asked.Groups["work"].Value.Trim();
        return feature.Length == 0 || work.Length == 0 ? null : (reply.Remove(block.Index, block.Length).Trim(), feature, TaskNames.Clean(asked.Groups["name"].Value), work);
    }

    /// <summary>What an agent is told of the other features: whose code is whose, and how to ask for a change there. Null when there are none.</summary>
    public static string? OthersFor(Solution s, string feature, Dictionary<string, string> purposes, Dictionary<string, List<string>> files)
    {
        var others = s.WorkFeatures().Select(f => f.Name).Where(f => f != feature && !feature.StartsWith(f + "/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        if (others.Count == 0) return null;
        var sb = new StringBuilder("Other features of this solution, whose code isn't yours to change:").AppendLine();
        AppendFitting(sb, others.Select(f =>
        {
            var has = files.GetValueOrDefault(f, []).Concat(Safely(() => s.OwnFiles(f).Keys.ToList(), [])).Distinct(StringComparer.Ordinal).ToList();
            return $"- /{f}: {OneLine(purposes.GetValueOrDefault(f) ?? "no purpose given", 160)}" + (has.Count > 0 ? $" Files: {string.Join(", ", has.Take(6))}{(has.Count > 6 ? ", …" : "")}" : "");
        }), 3_000, n => $"- and {Plural(n, "more feature")}.");
        sb.AppendLine($"What you change is recorded in /{feature} alone. When this task can't do without a change in the code of one of the features above, don't make it here and don't work around it: end your reply with the lines below, and stop there.")
          .AppendLine("```handover")
          .AppendLine("feature: /" + others[0])
          .AppendLine("name: what the change comes to, in at most eight words, with nothing private in it")
          .AppendLine("change: what to change there and why, with the names, for someone who hasn't seen this task")
          .AppendLine("```")
          .Append("The change is then made and recorded there, and you are told when to go on. Ask only for what this task needs, and for one feature at a time.");
        return sb.ToString();
    }

    public enum Held { No, Many, Paused, Busy, Edits, Loop, Wait }

    /// <summary>What keeps a change that wasn't begun yet from being made, and the task that does.</summary>
    public (Held Why, WorkTask? By) HeldBy(WorkTask t, WorkTask r)
    {
        var h = t.Handing!;
        if (h.Hold is not null) return (h.Hold == "many" ? Held.Many : Held.Paused, null);
        if (h.Way == "go") return (Held.No, null);
        var others = InTheWay(r);
        if (h.Way != "wait" && others.Find(IsAtWork) is { } busy) return (Held.Busy, busy);
        if (h.Way == "theirs" || others.Count == 0) return (Held.No, null);
        return (Needs(others[0], t, []) ? Held.Loop : h.Way == "wait" ? Held.Wait : Held.Edits, others[0]);
    }

    /// <summary>The other tasks in the same feature that are at work, or have edits not recorded yet.</summary>
    public List<WorkTask> InTheWay(WorkTask r) => data.D.Tasks.Where(x => x != r && x.Node == r.Node && !x.Done && (IsAtWork(x) || book.HasEdits(x))).ToList();

    /// <summary>A part of a plan that is building is at work until it is recorded.</summary>
    private bool IsAtWork(WorkTask t) => workers.IsBusy(t) || t.Queued is null && t.PartOf is not null && workers.IsBuilding(t);

    /// <summary>Whether a task can't end before another one goes on.</summary>
    private bool Needs(WorkTask t, WorkTask other, HashSet<string> seen)
        => t == other || seen.Add(t.Id) && book.WaitsFor(t) is { } r && (Needs(r, other, seen) || r.Queued is not null && InTheWay(r).Exists(x => Needs(x, other, seen)));

    /// <summary>How far the change is that a task waits for; null when it waits for none.</summary>
    public HandOverStatus? HandOverOf(WorkTask t)
    {
        if (book.WaitsFor(t) is not { } r) return null;
        var (agent, there) = (workers.AgentOf(t).Name, "/" + r.Feature);
        if (r.Queued is not { } work)
        {
            if (workers.IsBusy(r)) return new($"“{r.Title}” is being {(activity.IsRecording(r.Id) ? "recorded" : "worked on")} in {there}. {agent} goes on here when it is done.", r, true, false, false);
            if (book.WaitsFor(r) is { } next) return new($"“{r.Title}” in {there} waits itself, for a change in /{next.Feature}. {agent} goes on here when both are done.", r, true, false, false);
            return new($"Waiting for “{r.Title}” in {there}: it isn't marked as done (it was stopped, had a problem, or needs a look). Check it and mark it as done to record it; {agent} then goes on here by itself.", r, true, true, false);
        }
        var what = $"{agent} needs a change in {there}: {OneLine(work, 400)}";
        var (why, by) = HeldBy(t, r);
        return why switch
        {
            Held.Many => new($"{what}\n\nThis would be change number {book.Root(t).Asked} in other features since your last prompt. Should it go on?", r, false, true, false),
            Held.Paused => new($"{what}\n\nIt wasn't begun before the app was closed.", r, false, true, false),
            Held.Edits => new($"{what}\n\n“{by!.Title}” there has edits not recorded yet, and nobody is working on it. Go ahead beside them, or wait until they are recorded?", r, false, true, true),
            Held.Loop => new($"{what}\n\n“{by!.Title}” there has edits not recorded yet, and waits for this task itself: waiting for each other would never end.", r, false, true, false),
            Held.Wait => new($"{what}\n\nWaits until the edits of “{by!.Title}” there are recorded.", r, false, false, false),
            Held.Busy => new($"{what}\n\nIn line: it starts when the work on “{by!.Title}” there ends.", r, false, false, false),
            _ => new(what, r, false, true, false),
        };
    }

    // ---------- what the agents are told ----------

    public IEnumerable<BriefSection> Brief(WorkTask t, string? copy)
    {
        if (book.Task(t.AskedBy) is { } asker)
        {
            var asked = $"The task “{asker.Title}” in /{asker.Feature} needs this change, and waits for it. Do only what is asked, as small as it can be, so that what is there keeps working. " +
                "If it isn't needed or shouldn't be done that way, change nothing and say why. Your reply goes to whoever works there: say the names to use, and how." + Beside(InTheWay(t));
            yield return new(2, _ => asked, GoesOn: true);
        }
        if (!t.Own || t.Works || solutions.Proj(t.Project) is not { } p || !Ways.Of(p).HasFeatures || solutions.Sol(p.Id) is not { } s) yield break;
        var (feature, purposes, files) = (t.Feature, new Dictionary<string, string>(p.Purposes), p.Files.ToDictionary(x => x.Key, x => x.Value.ToList()));
        yield return new(70, _ => Safely(() => OthersFor(s, feature, purposes, files), null));
    }

    // ---------- going on ----------

    /// <summary>What it asks for in another feature is told in a note of its own.</summary>
    public string Shown(WorkTask t, string reply) => t.Own && HandOverIn(reply) is var (said, _, _, _) ? said : reply;

    /// <summary>The task isn't over while it waits for another feature, or goes on by itself.</summary>
    public AfterRun? RunEnds(WorkTask t, bool ok, string? reply)
    {
        if (solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return null;
        var (made, answer) = ok ? TakeRequest(t, t.Own ? HandOverIn(reply) : null, p, s) : (null, null);
        return new(!book.IsHanding(t) && answer is null, () => GoOn(t, ok, made, answer, p, s));
    }

    /// <summary>
    /// After a run that finished: takes what the reply asks for, and what the agent made in the other feature's folder. The
    /// first is a task there from now on. Returns the task to record, and what to tell the agent when it asked for something
    /// that can't be.
    /// </summary>
    private (WorkTask? Made, string? Answer) TakeRequest(WorkTask t, (string Said, string Feature, string? Name, string Work)? ask, Project p, Solution s)
    {
        var made = workers.MakesFor(t);
        if (made is not null) t.StopWaiting();
        if (ask is not var (_, name, called, work)) return (made, null);
        var features = s.WorkFeatures().Select(f => f.Name).ToList();
        var feature = features.Find(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (made is { Edited: false } && feature == made.Feature)
        {
            // It couldn't change files in the other folder, so an agent that works there does.
            made.Queued = work;
            t.WaitFor(made, way: "theirs");
            t.Say("note", $"{workers.AgentOf(t).Name} couldn't make the change itself, so it is made in /{feature} on its own.");
            return (null, null);
        }
        var root = book.Root(t);
        root.Asked++;
        if (feature is null || feature == t.Feature)
        {
            var why = feature is null ? $"There is no feature /{name}. The features are: {string.Join(", ", features.Where(f => f != t.Feature).Take(60).Select(f => "/" + f))}." : $"/{feature} is the feature you are working in: change its code in your own folder.";
            if (root.Asked <= HandOversMost) return (made, why + " Nothing was done. Go on with your task, and ask again only if it still needs a change in another feature.");
            t.Say("note", $"{workers.AgentOf(t).Name} asked for a change in another feature that can't be made. {why}");
            return (made, null);
        }
        var r = new WorkTask { Id = NewId("t-"), Node = Tree.NodeId(p.Id, feature), Title = called ?? TitleOf(work), Unnamed = called is null, Time = Now, AskedBy = t.Id, Queued = work, Own = true };
        r.Say("note", $"Asked for by “{t.Title}” in /{t.Feature}: {work}");
        data.D.Tasks.Add(r);
        t.WaitFor(r, hold: root.Asked > HandOversMost ? "many" : null);
        t.Say("note", $"Needs a change in /{feature}: {work}");
        return (made, null);
    }

    /// <summary>What follows from a run of a task: see <see cref="TakeRequest"/>. Returns whether the task finished in the end.</summary>
    private async Task<bool> GoOn(WorkTask t, bool ok, WorkTask? made, string? answer, Project p, Solution s)
    {
        if (!ok)
        {
            t.Auto = false;
            Stuck(t);
            return false;
        }
        if (made is { Edited: true }) await completing.MarkDone(made.Id, "here");
        else if (made is not null)
        {
            t.Say("note", $"Nothing was changed in /{made.Feature} after all.");
            removing.RemoveTasks([made.Id]);
            data.Commit();
        }
        if (answer is not null) await runs.Begin(t, p, s, answer, silent: true);
        else if (book.IsHanding(t)) await Advance(t);
        else if (t is { Auto: true, Done: false }) await completing.MarkDone(t.Id, "here");
        return !activity.IsTroubled(t.Id);
    }

    /// <summary>The change can't go on by itself: the task that waits for it says so.</summary>
    public void Stuck(WorkTask r)
    {
        if (book.Task(r.AskedBy) is not { } t || book.WaitsFor(t) != r) return;
        if (jobs.IsOn(t)) jobs.JobEnds(t, JobEnd.Waiting);
        data.Commit();
    }

    /// <summary>Goes on with the changes in a project that wait, as far as they can: something they may have waited for has ended.</summary>
    /// <param name="but">A task that is seen to already.</param>
    public void Freed(string projectId, WorkTask? but = null)
    {
        foreach (var t in data.D.Tasks.Where(t => t != but && t.Handing is not null && t.Project == projectId && book.WaitsFor(t) is { Queued: not null }).ToList())
            activity.GoesOn(Advance(t));
    }

    /// <summary>Has the change made that a task waits for, unless something is in its way.</summary>
    private async Task Advance(WorkTask t)
    {
        if (book.WaitsFor(t) is not { Queued: { } work } r || workers.IsBusy(t) || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        var h = t.Handing!;
        if (h.Hold is null && activity.Shaping(p.Id) is not null) h.Hold = "paused";
        var (why, by) = HeldBy(t, r);
        switch (why)
        {
            case Held.No: break;
            case Held.Busy:
                // While the other one is only being recorded, nobody works there: this is looked at again right after.
                if (!activity.IsRecording(by!.Id)) h.Way = "theirs";
                jobs.JobStarts(t);
                data.Commit();
                return;
            case Held.Wait: return;
            default:
                if (jobs.IsOn(t)) jobs.JobEnds(t, JobEnd.Waiting);
                data.Commit();
                return;
        }
        jobs.JobStarts(t);
        if (h.Way == "theirs")
        {
            r.Auto = true;
            await runs.RunQueued(r, p, s);
            if (r.Queued is null) return;
            h.Hold = "paused";   // it couldn't be begun, and the problem says why
            jobs.JobEnds(t, JobEnd.Waiting);
            data.Commit();
            return;
        }
        var beside = InTheWay(r);
        var (agent, there) = (workers.AgentOf(t).Name, r.Feature);
        (h.Self, r.Queued, r.Reply) = (true, null, work);
        r.Say("note", $"{agent} makes this change while working on “{t.Title}”.");
        t.Say("note", (beside.Count > 0 ? $"Goes ahead beside the edits in /{there}" : $"Nobody is working in /{there}") + $": {agent} makes the change itself, in a folder with the files of /{there}. It is recorded there.");
        await runs.Begin(t, p, s, ToMake(r, work, beside, p, s), silent: true);
    }

    /// <summary>What the agent that asked is told, to make the change itself.</summary>
    private string ToMake(WorkTask r, string work, List<WorkTask> beside, Project p, Solution s)
    {
        var there = r.Feature;
        var sb = new StringBuilder($"You asked for this change in /{there}:\n{work}\n\nMake it yourself now, in the folder {folders.FolderPath(r)}. It holds the files of /{there} for this change alone, without the work of your own feature. "
            + "Change only what was asked for there, and keep what is there working: it is recorded in that feature. Everything else of your task stays in the folder you work in. Then go on with your task.");
        AppendRole(sb, there, p, s);
        sb.Append(Beside(beside));
        return sb.Append("\n\nIf you can't change files in that folder, end your reply with the same request again.").ToString();
    }

    private static void AppendRole(StringBuilder sb, string feature, Project p, Solution s)
    {
        if (p.Purposes.GetValueOrDefault(feature) is { Length: > 0 } purpose) sb.Append($"\n\nWhat /{feature} is for: {OneLine(purpose, 600)}");
        var files = p.Files.GetValueOrDefault(feature, []).Concat(Safely(() => s.OwnFiles(feature).Keys.ToList(), [])).Distinct(StringComparer.Ordinal).ToList();
        if (files.Count > 0) sb.Append($"\n\nIts files: {string.Join(", ", files.Take(20))}{(files.Count > 20 ? $" and {files.Count - 20} more" : "")}");
        if (Roles.NotesFor(p, feature).Take(8).ToList() is { Count: > 0 } notes) sb.Append("\n\nNotes from earlier work there:\n" + string.Join('\n', notes.Select(x => "- " + x.Note)));
    }

    /// <summary>What to say of edits in the same feature that aren't recorded yet, to somebody who can't see them.</summary>
    public string Beside(List<WorkTask> others)
        => string.Concat(others.Select(x => (x, Files: folders.FolderOf(x) is { } f ? Safely(f.DirtyFiles, []) : [])).Where(x => x.Files.Count > 0)
            .Select(x => $"\n\nThe task “{x.x.Title}” has changes in the same feature that aren't recorded yet, and you don't see them. They are in {string.Join(", ", x.Files.Take(10))}{(x.Files.Count > 10 ? ", …" : "")}: keep out of the same places where you can."));

    /// <summary>
    /// The change is recorded, or it was decided that none is needed: the agent that waits for it goes on.
    /// </summary>
    public async Task Completed(WorkTask r, Recording? made)
    {
        if (book.Task(r.AskedBy) is not { } t || solutions.Proj(r.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        var recorded = made is not null;
        var (feature, there) = (t.Feature, r.Feature);
        if (t.Handing?.Task != r.Id) { data.Commit(); return; }
        if (!t.StopWaiting() || t.Done || workers.IsBusy(t)) { data.Commit(); return; }
        t.Say("note", (recorded ? $"“{r.Title}” is recorded in /{there}." : $"“{r.Title}” ended with nothing changed in /{there}.") + $" {workers.AgentOf(t).Name} goes on here.");
        var text = (recorded ? $"The change you asked for in /{there} is made and recorded there." : $"Nothing was changed in /{there}: what you asked for isn't needed there, or can't be done that way.")
            + (r.Reply is { Length: > 0 } reply ? $"\n\nWhoever works there said:\n{reply}" : "");
        if (recorded)
        {
            var files = Safely(() => s.ActsOf(r.Recordings.SelectMany(x => s.Group(x.Group))).Keys.ToList(), []);
            if (files.Count > 0) text += $"\n\nThe files: {string.Join(", ", files.Take(20))}{(files.Count > 20 ? ", …" : "")}";
            text += $"\n\nIt isn't in the folder you work in. A copy of the solution with it is in {copies.CopyFolder(p.Id, feature)}: read it there, and change nothing in it.";
        }
        await runs.Begin(t, p, s, text + (recorded ? "\n\nGo on with your task, building on it." : "\n\nGo on with your task without it, or say what the user should decide."), silent: true);
    }

    /// <summary>When the app starts: what waited, waits for the user now, and what was at work isn't recorded by itself.</summary>
    public void Starts()
    {
        foreach (var t in data.D.Tasks.Where(t => t.Handing is not null || t.Auto))
        {
            t.Auto = false;
            if (book.WaitsFor(t) is { Queued: not null } && t.Handing is { Hold: null, Way: not "wait" } h) h.Hold = "paused";
        }
    }

    // ---------- what the user can say ----------

    /// <summary>The change may be made now: beside edits that aren't recorded yet, too.</summary>
    public async Task HandOverGo(string id)
    {
        if (book.Task(id) is not { } t || book.WaitsFor(t) is not { Queued: not null }) return;
        if (activity.Shaping(t.Project) is { } why) { notices.Fail(why); return; }
        var h = t.Handing!;
        if (h.Hold is null) h.Way = "go";
        else (h.Hold, book.Root(t).Asked) = (null, 1);
        await Advance(t);
    }

    /// <summary>The change waits until the edits in its feature are recorded.</summary>
    public void HandOverWait(string id)
    {
        if (book.Task(id) is not { } t || HandOverOf(t) is not { } status) return;
        if (!status.CanWait) { notices.Fail(status.Begun ? "It is begun already." : "There are no edits to wait for, or their task waits for this one."); return; }
        t.Handing!.Way = "wait";
        jobs.JobStarts(t);
        data.Commit();
    }

    /// <summary>The task makes the change in its own feature after all.</summary>
    public async Task HandOverHere(string id)
    {
        if (book.Task(id) is not { } t || book.WaitsFor(t) is not { Queued: { } work } r || solutions.Proj(t.Project) is not { } p || solutions.Sol(p.Id) is not { } s) return;
        if (activity.Shaping(p.Id) is { } why) { notices.Fail(why); return; }
        var there = r.Feature;
        t.StopWaiting();
        removing.RemoveTasks([r.Id]);
        t.Say("note", $"{workers.AgentOf(t).Name} makes the change here, as you said: it is recorded in /{t.Feature}, not in /{there}.");
        await runs.Begin(t, p, s, $"The user wants this change made in your own folder, with your task, and not in /{there}:\n{work}\n\nMake it there, as small as it can be. Then go on with your task.", silent: true);
    }

    /// <summary>Stops the work on the change a task waits for; one that nobody has begun isn't made.</summary>
    public string? StopFor(WorkTask t)
    {
        if (book.WaitsFor(t) is not { } waited) return null;
        if (!activity.IsRunning(waited.Id))
        {
            HandOverDrop(t.Id);
            return "";
        }
        activity.Stop(waited.Id);
        return $"Stopping the work on “{waited.Title}” in /{waited.Feature}.";
    }

    /// <summary>Nothing waits for a rejected task, and it waits for nothing.</summary>
    public void Rejected(WorkTask x)
    {
        // The change it waited for: one that nobody has begun was only for it.
        if (x.Handing is not null)
        {
            var waited = book.WaitsFor(x);
            x.StopWaiting();
            if (waited is { Queued: not null }) removing.RemoveTasks([waited.Id]);
        }
        if (book.Task(x.AskedBy) is { } asker && asker.Handing?.Task == x.Id)
            LetGo(asker, $"“{x.Title}” in /{x.Feature}, which this one waited for, was rejected. Say how to go on.");
    }

    public void Removed(WorkTask gone)
    {
        foreach (var t in data.D.Tasks.Where(t => t.Handing?.Task == gone.Id).ToList()) LetGo(t, "The task with the change this one waited for was deleted. Say how to go on.");
    }

    private void LetGo(WorkTask t, string why)
    {
        if (!t.StopWaiting()) return;
        t.Say("note", why);
        jobs.JobEnds(t, null);
    }

    /// <summary>The task doesn't wait for the change any more, and takes prompts again. One that was begun stays a task of its own.</summary>
    public void HandOverDrop(string id)
    {
        if (book.Task(id) is not { } t || book.WaitsFor(t) is not { } r) return;
        t.StopWaiting();
        if (r.Queued is not null) removing.RemoveTasks([r.Id]);
        t.Say("note", r.Queued is not null ? $"The change in /{r.Feature} isn't made. Say how to go on." : $"Doesn't wait for “{r.Title}” in /{r.Feature} any more. Say how to go on.");
        jobs.JobEnds(t, null);
        data.Commit();
    }

    // ---------- how the task that waits is doing ----------

    public string? Refuses(WorkTask t) => book.WaitsFor(t) is { } waited ? Rules.HandingText(waited) : t is { AskedBy: not null, Queued: not null } ? Rules.QueuedText(t) : null;

    public IEnumerable<TaskState> StatesOf(WorkTask t)
    {
        if (HandOverOf(t) is not { } asked) yield break;
        var there = asked.Task.Feature;
        if (asked.Asks)
        {
            yield return new(50, $"needs an answer about /{there}", WorkKind.You, $"needs an answer about /{there}", asked.Begun ? $"“{asked.Task.Title}” there isn't marked as done" : OneLine(asked.Task.Queued ?? asked.Task.Title, 160));
            yield break;
        }
        var (_, by) = asked.Begun ? default : HeldBy(t, asked.Task);
        yield return new(50, $"waits for a change in /{there}", WorkKind.Waiting, $"waiting for a change in /{there}",
            $"waits for “{asked.Task.Title}” there" + (by is null ? "" : $", which starts when “{by.Title}” is out of the way"));
    }
}

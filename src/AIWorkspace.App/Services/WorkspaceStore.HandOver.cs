using System.Text;
using System.Text.RegularExpressions;
using AIWorkspace.App.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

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
public sealed partial class WorkspaceStore
{
    /// <summary>The most changes in other features that may follow from a task before the user is asked.</summary>
    public const int HandOversMost = 5;

    /// <summary>The requests that went on by themselves when what they waited for ended: done when none is under way.</summary>
    public Task HandingOver { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>The tasks whose last run failed or was stopped.</summary>
    private readonly HashSet<string> _troubled = new(StringComparer.Ordinal);

    // ---------- the request ----------

    [GeneratedRegex(@"^[ \t]*(?<fence>`{3,}|~{3,})[ \t]*hand-?over[ \t]*\r?\n(?<in>.*?)(?:^[ \t]*\k<fence>[ \t]*\r?$|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Request();

    [GeneratedRegex(@"^\s*feature\s*:[ \t]*(?<feature>[^\r\n]+)\r?\n\s*change\s*:\s*(?<work>.+)$", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex Asked();

    /// <summary>The change in another feature that a reply asks for, with the rest of the reply; null when it asks for none.</summary>
    public static (string Said, string Feature, string Work)? HandOverIn(string? reply)
    {
        if (reply is null || Request().Match(reply) is not { Success: true } block || Asked().Match(block.Groups["in"].Value) is not { Success: true } asked) return null;
        var feature = asked.Groups["feature"].Value.Trim().Trim('`', '"').Trim('/');
        if (feature.StartsWith("main/", StringComparison.Ordinal)) feature = feature[5..];
        var work = asked.Groups["work"].Value.Trim();
        return feature.Length == 0 || work.Length == 0 ? null : (reply.Remove(block.Index, block.Length).Trim(), feature, work);
    }

    /// <summary>What an agent is told of the other features: whose code is whose, and how to ask for a change there. Null when there are none.</summary>
    private static string? OthersFor(Solution s, string feature, Dictionary<string, string> purposes, Dictionary<string, List<string>> files)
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
          .AppendLine("change: what to change there and why, with the names, for someone who hasn't seen this task")
          .AppendLine("```")
          .Append("The change is then made and recorded there, and you are told when to go on. Ask only for what this task needs, and for one feature at a time.");
        return sb.ToString();
    }

    // ---------- who waits for what ----------

    /// <summary>The task with the change this one waits for; null when it waits for none, or makes it itself.</summary>
    private WorkTask? WaitsFor(WorkTask t) => t.Handing is { Self: false } h ? Task(h.Task) : null;

    /// <summary>Whether a task waits for a change in another feature.</summary>
    public bool IsHanding(WorkTask t) => WaitsFor(t) is not null;

    /// <summary>The task in another feature whose change this one makes itself, in that task's folder.</summary>
    private WorkTask? MakesFor(WorkTask t)
        => t.Handing is { Self: true } h && Task(h.Task) is { Done: false } r && !_running.ContainsKey(r.Id) && !_recording.Contains(r.Id) ? r : null;

    /// <summary>The task whose agent is at work in this one's folder, making the change it asked for.</summary>
    private WorkTask? MakerOf(WorkTask t)
        => t.AskedBy is { } by && _running.ContainsKey(by) && Task(by) is { Handing: { Self: true } h } asker && h.Task == t.Id ? asker : null;

    /// <summary>The task the user prompted, that this one followed from.</summary>
    private WorkTask Root(WorkTask t)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (seen.Add(t.Id) && Task(t.AskedBy) is { } by) t = by;
        return t;
    }

    private enum Held { No, Many, Paused, Busy, Edits, Loop, Wait }

    /// <summary>What keeps a change that wasn't begun yet from being made, and the task that does.</summary>
    private (Held Why, WorkTask? By) HeldBy(WorkTask t, WorkTask r)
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
    private List<WorkTask> InTheWay(WorkTask r) => D.Tasks.Where(x => x != r && x.Node == r.Node && !x.Done && (IsAtWork(x) || HasEdits(x))).ToList();

    /// <summary>A part of a plan that is building is at work until it is recorded.</summary>
    private bool IsAtWork(WorkTask t) => IsBusy(t) || t.Queued is null && t.PartOf is not null && IsBuilding(t);

    /// <summary>Whether a task can't end before another one goes on.</summary>
    private bool Needs(WorkTask t, WorkTask other, HashSet<string> seen)
        => t == other || seen.Add(t.Id) && WaitsFor(t) is { } r && (Needs(r, other, seen) || r.Queued is not null && InTheWay(r).Exists(x => Needs(x, other, seen)));

    /// <summary>How far the change is that a task waits for; null when it waits for none.</summary>
    public HandOverStatus? HandOverOf(WorkTask t)
    {
        if (WaitsFor(t) is not { } r) return null;
        var (agent, there) = (AgentOf(t).Name, "/" + FeatureOf(r));
        if (r.Queued is not { } work)
        {
            if (IsBusy(r)) return new($"“{r.Title}” is being {(_recording.Contains(r.Id) ? "recorded" : "worked on")} in {there}. {agent} goes on here when it is done.", r, true, false, false);
            if (WaitsFor(r) is { } next) return new($"“{r.Title}” in {there} waits itself, for a change in /{FeatureOf(next)}. {agent} goes on here when both are done.", r, true, false, false);
            return new($"Waiting for “{r.Title}” in {there}: it isn't marked as done (it was stopped, had a problem, or needs a look). Check it and mark it as done to record it; {agent} then goes on here by itself.", r, true, true, false);
        }
        var what = $"{agent} needs a change in {there}: {OneLine(work, 400)}";
        var (why, by) = HeldBy(t, r);
        return why switch
        {
            Held.Many => new($"{what}\n\nThis would be change number {Root(t).Asked} in other features since your last prompt. Should it go on?", r, false, true, false),
            Held.Paused => new($"{what}\n\nIt wasn't begun before the app was closed.", r, false, true, false),
            Held.Edits => new($"{what}\n\n“{by!.Title}” there has edits not recorded yet, and nobody is working on it. Go ahead beside them, or wait until they are recorded?", r, false, true, true),
            Held.Loop => new($"{what}\n\n“{by!.Title}” there has edits not recorded yet, and waits for this task itself: waiting for each other would never end.", r, false, true, false),
            Held.Wait => new($"{what}\n\nWaits until the edits of “{by!.Title}” there are recorded.", r, false, false, false),
            Held.Busy => new($"{what}\n\nIn line: it starts when the work on “{by!.Title}” there ends.", r, false, false, false),
            _ => new(what, r, false, true, false),
        };
    }

    // ---------- going on ----------

    /// <summary>
    /// After a run that finished: takes what the reply asks for, and what the agent made in the other feature's folder. The
    /// first is a task there from now on. Returns the task to record, and what to tell the agent when it asked for something
    /// that can't be.
    /// </summary>
    private (WorkTask? Made, string? Answer) TakeRequest(WorkTask t, (string Said, string Feature, string Work)? ask, Project p, Solution s)
    {
        var made = MakesFor(t);
        if (made is not null) t.Handing = null;
        if (ask is not var (_, name, work)) return (made, null);
        var features = s.WorkFeatures().Select(f => f.Name).ToList();
        var feature = features.Find(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (made is { Edited: false } && feature == FeatureOf(made))
        {
            // It couldn't change files in the other folder, so an agent that works there does.
            made.Queued = work;
            t.Handing = new HandOver { Task = made.Id, Way = "theirs" };
            Say(t, "note", $"{AgentOf(t).Name} couldn't make the change itself, so it is made in /{feature} on its own.");
            return (null, null);
        }
        var root = Root(t);
        root.Asked++;
        if (feature is null || feature == FeatureOf(t))
        {
            var why = feature is null ? $"There is no feature /{name}. The features are: {string.Join(", ", features.Where(f => f != FeatureOf(t)).Take(60).Select(f => "/" + f))}." : $"/{feature} is the feature you are working in: change its code in your own folder.";
            if (root.Asked <= HandOversMost) return (made, why + " Nothing was done. Go on with your task, and ask again only if it still needs a change in another feature.");
            Say(t, "note", $"{AgentOf(t).Name} asked for a change in another feature that can't be made. {why}");
            return (made, null);
        }
        var r = new WorkTask { Id = NewId("t-"), Node = NodeId(p.Id, feature), Title = TitleOf(work), Time = Now, AskedBy = t.Id, Queued = work, Own = true };
        Say(r, "note", $"Asked for by “{t.Title}” in /{FeatureOf(t)}: {work}");
        D.Tasks.Add(r);
        t.Handing = new HandOver { Task = r.Id, Hold = root.Asked > HandOversMost ? "many" : null };
        Say(t, "note", $"Needs a change in /{feature}: {work}");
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
        if (made is { Edited: true }) await ToggleDone(made.Id, "here");
        else if (made is not null)
        {
            Say(t, "note", $"Nothing was changed in /{FeatureOf(made)} after all.");
            RemoveTasks([made.Id]);
            Commit();
        }
        if (answer is not null) await Begin(t, p, s, answer, silent: true);
        else if (IsHanding(t)) await Advance(t);
        else if (t is { Auto: true, Done: false }) await ToggleDone(t.Id, "here");
        return !_troubled.Contains(t.Id);
    }

    /// <summary>The change can't go on by itself: the task that waits for it says so.</summary>
    private void Stuck(WorkTask r)
    {
        if (Task(r.AskedBy) is not { } t || WaitsFor(t) != r) return;
        if (_jobs.Exists(j => j.Task == t.Id && j.End is null)) JobEnds(t, JobEnd.Waiting);
        Commit();
    }

    /// <summary>Goes on with the changes in a project that wait, as far as they can: something they may have waited for has ended.</summary>
    /// <param name="but">A task that is seen to already.</param>
    private void NextAsked(string projectId, WorkTask? but = null)
    {
        foreach (var t in D.Tasks.Where(t => t != but && t.Handing is not null && ProjectOf(t) == projectId && WaitsFor(t) is { Queued: not null }).ToList())
            HandingOver = System.Threading.Tasks.Task.WhenAll(HandingOver, Advance(t));
    }

    /// <summary>Has the change made that a task waits for, unless something is in its way.</summary>
    private async Task Advance(WorkTask t)
    {
        if (WaitsFor(t) is not { Queued: { } work } r || IsBusy(t) || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        var h = t.Handing!;
        if (h.Hold is null && Shaping(p.Id) is not null) h.Hold = "paused";
        var (why, by) = HeldBy(t, r);
        switch (why)
        {
            case Held.No: break;
            case Held.Busy:
                // While the other one is only being recorded, nobody works there: this is looked at again right after.
                if (!_recording.Contains(by!.Id)) h.Way = "theirs";
                JobStarts(t);
                Commit();
                return;
            case Held.Wait: return;
            default:
                if (_jobs.Exists(j => j.Task == t.Id && j.End is null)) JobEnds(t, JobEnd.Waiting);
                Commit();
                return;
        }
        JobStarts(t);
        if (h.Way == "theirs")
        {
            r.Auto = true;
            await RunQueued(r, p, s);
            if (r.Queued is null) return;
            h.Hold = "paused";   // it couldn't be begun, and the problem says why
            JobEnds(t, JobEnd.Waiting);
            Commit();
            return;
        }
        var beside = InTheWay(r);
        var (agent, there) = (AgentOf(t).Name, FeatureOf(r));
        (h.Self, r.Queued, r.Reply) = (true, null, work);
        Say(r, "note", $"{agent} makes this change while working on “{t.Title}”.");
        Say(t, "note", (beside.Count > 0 ? $"Goes ahead beside the edits in /{there}" : $"Nobody is working in /{there}") + $": {agent} makes the change itself, in a folder with the files of /{there}. It is recorded there.");
        await Begin(t, p, s, ToMake(r, work, beside, p, s), silent: true);
    }

    /// <summary>What the agent that asked is told, to make the change itself.</summary>
    private string ToMake(WorkTask r, string work, List<WorkTask> beside, Project p, Solution s)
    {
        var there = FeatureOf(r);
        var sb = new StringBuilder($"You asked for this change in /{there}:\n{work}\n\nMake it yourself now, in the folder {FolderPath(r)}. It holds the files of /{there} for this change alone, without the work of your own feature. "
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
        if (NotesFor(p, feature).Take(8).ToList() is { Count: > 0 } notes) sb.Append("\n\nNotes from earlier work there:\n" + string.Join('\n', notes.Select(x => "- " + x.Note)));
    }

    /// <summary>What to say of edits in the same feature that aren't recorded yet, to somebody who can't see them.</summary>
    private string Beside(List<WorkTask> others)
        => string.Concat(others.Select(x => (x, Files: FolderOf(x) is { } f ? Safely(f.DirtyFiles, []) : [])).Where(x => x.Files.Count > 0)
            .Select(x => $"\n\nThe task “{x.x.Title}” has changes in the same feature that aren't recorded yet, and you don't see them. They are in {string.Join(", ", x.Files.Take(10))}{(x.Files.Count > 10 ? ", …" : "")}: keep out of the same places where you can."));

    /// <summary>
    /// The change is recorded, or it was decided that none is needed: the feature that asked is linked to it, and the agent
    /// that waits for it goes on.
    /// </summary>
    private async Task HandBack(WorkTask r, bool recorded, Project p, Solution s)
    {
        if (Task(r.AskedBy) is not { } t) return;
        var (feature, there) = (FeatureOf(t), FeatureOf(r));
        if (recorded && s.HasFeature(feature) && Usable(feature, there))
        {
            try
            {
                if (s.Link(feature, [there]).Count > 0) Say(t, "note", $"/{feature} uses /{there} from now on: it goes along when /{feature} is published or released.");
            }
            catch (CgException ex) { Say(t, "error", $"/{feature} couldn't be linked to /{there}: {ex.Message}"); }
        }
        if (t.Handing?.Task != r.Id) { Commit(); return; }
        var self = t.Handing.Self;
        t.Handing = null;
        if (self || t.Done || IsBusy(t)) { Commit(); return; }
        Say(t, "note", (recorded ? $"“{r.Title}” is recorded in /{there}." : $"“{r.Title}” ended with nothing changed in /{there}.") + $" {AgentOf(t).Name} goes on here.");
        var text = (recorded ? $"The change you asked for in /{there} is made and recorded there." : $"Nothing was changed in /{there}: what you asked for isn't needed there, or can't be done that way.")
            + (r.Reply is { Length: > 0 } reply ? $"\n\nWhoever works there said:\n{reply}" : "");
        if (recorded)
        {
            var files = Safely(() => s.ActsOf(r.Recordings.SelectMany(x => s.Group(x.Group))).Keys.ToList(), []);
            if (files.Count > 0) text += $"\n\nThe files: {string.Join(", ", files.Take(20))}{(files.Count > 20 ? ", …" : "")}";
            text += $"\n\nIt isn't in the folder you work in. A copy of the solution with it is in {CopyFolder(p.Id, feature)}: read it there, and change nothing in it.";
        }
        await Begin(t, p, s, text + (recorded ? "\n\nGo on with your task, building on it." : "\n\nGo on with your task without it, or say what the user should decide."), silent: true);
    }

    /// <summary>When the app starts: what waited, waits for the user now, and what was at work isn't recorded by itself.</summary>
    private void PauseHandOvers()
    {
        foreach (var t in D.Tasks.Where(t => t.Handing is not null || t.Auto))
        {
            t.Auto = false;
            if (WaitsFor(t) is { Queued: not null } && t.Handing is { Hold: null, Way: not "wait" } h) h.Hold = "paused";
        }
    }

    // ---------- what the user can say ----------

    /// <summary>The change may be made now: beside edits that aren't recorded yet, too.</summary>
    public async Task HandOverGo(string id)
    {
        if (Task(id) is not { } t || WaitsFor(t) is not { Queued: not null }) return;
        if (Shaping(ProjectOf(t)) is { } why) { Fail(why); return; }
        var h = t.Handing!;
        if (h.Hold is null) h.Way = "go";
        else (h.Hold, Root(t).Asked) = (null, 1);
        await Advance(t);
    }

    /// <summary>The change waits until the edits in its feature are recorded.</summary>
    public void HandOverWait(string id)
    {
        if (Task(id) is not { } t || HandOverOf(t) is not { } status) return;
        if (!status.CanWait) { Fail(status.Begun ? "It is begun already." : "There are no edits to wait for, or their task waits for this one."); return; }
        t.Handing!.Way = "wait";
        JobStarts(t);
        Commit();
    }

    /// <summary>The task makes the change in its own feature after all.</summary>
    public async Task HandOverHere(string id)
    {
        if (Task(id) is not { } t || WaitsFor(t) is not { Queued: { } work } r || Proj(ProjectOf(t)) is not { } p || Sol(p.Id) is not { } s) return;
        if (Shaping(p.Id) is { } why) { Fail(why); return; }
        var there = FeatureOf(r);
        t.Handing = null;
        RemoveTasks([r.Id]);
        Say(t, "note", $"{AgentOf(t).Name} makes the change here, as you said: it is recorded in /{FeatureOf(t)}, not in /{there}.");
        await Begin(t, p, s, $"The user wants this change made in your own folder, with your task, and not in /{there}:\n{work}\n\nMake it there, as small as it can be. Then go on with your task.", silent: true);
    }

    /// <summary>The task doesn't wait for the change any more, and takes prompts again. One that was begun stays a task of its own.</summary>
    public void HandOverDrop(string id)
    {
        if (Task(id) is not { } t || WaitsFor(t) is not { } r) return;
        t.Handing = null;
        if (r.Queued is not null) RemoveTasks([r.Id]);
        Say(t, "note", r.Queued is not null ? $"The change in /{FeatureOf(r)} isn't made. Say how to go on." : $"Doesn't wait for “{r.Title}” in /{FeatureOf(r)} any more. Say how to go on.");
        JobEnds(t, null);
        Commit();
    }

    /// <summary>/handover: what the task waits for in another feature, or how that goes on.</summary>
    internal async Task CmdHandOver(string args)
    {
        if (Task(U.Task) is not { } t) { Err("Open a task first."); return; }
        if (HandOverOf(t) is not { } status) { Out("This task waits for no change in another feature."); return; }
        var verb = args.Trim().ToLowerInvariant();
        if (verb is "go" or "wait" or "here" && status.Begun) { Err($"It is begun already. /handover open goes to “{status.Task.Title}”."); return; }
        switch (verb)
        {
            case "":
                Out(status.Text + (status.Begun ? "\n/handover open goes there; /handover drop stops waiting for it."
                    : $"\nAnswer with /handover go{(status.CanWait ? ", /handover wait" : "")}, /handover here (in /{FeatureOf(t)} after all) or /handover drop."));
                break;
            case "go": await HandOverGo(t.Id); break;
            case "wait" when !status.CanWait: Err("There are no edits to wait for, or their task waits for this one."); break;
            case "wait": HandOverWait(t.Id); break;
            case "here": await HandOverHere(t.Id); break;
            case "open": GoTo(status.Task); break;
            case "drop": HandOverDrop(t.Id); break;
            default: Err("/handover [go | wait | here | open | drop]"); break;
        }
    }

    // ---------- edits that belong elsewhere ----------

    private readonly Dictionary<string, List<(string Path, string Feature)>> _strays = new(StringComparer.Ordinal);

    /// <summary>The edited files of a task that mainly belong to other features, since it was to be marked as done: the user says where they go.</summary>
    public IReadOnlyList<(string Path, string Feature)> StraysOf(WorkTask t) => t.Done || IsBusy(t) ? [] : _strays.GetValueOrDefault(t.Id) ?? [];

    /// <summary>Which edits of a task are in files that mainly belong to a feature beside its own, and that its feature hasn't changed before.</summary>
    private List<(string Path, string Feature)> FindStrays(WorkTask t, TaskFolder folder, Solution s)
    {
        var feature = FeatureOf(t);
        var owners = OwnersOf(ProjectOf(t));
        if (owners.Count == 0) return [];
        return Safely(() =>
        {
            var found = folder.DirtyFiles().Where(f => owners.TryGetValue(f, out var o) && o != feature && s.HasFeature(o)
                    && !feature.StartsWith(o + "/", StringComparison.Ordinal) && !o.StartsWith(feature + "/", StringComparison.Ordinal))
                .Select(f => (Path: f, Feature: owners[f])).ToList();
            if (found.Count == 0) return found;
            var own = s.OwnFiles(feature);
            return found.Where(x => !own.ContainsKey(x.Path)).ToList();
        }, []);
    }

    /// <summary>Asks where edits go that a task made in other features' files.</summary>
    private void AskStrays(WorkTask t, List<(string Path, string Feature)> strays)
    {
        _strays[t.Id] = strays;
        Fail(StrayText(t, strays) + " /done here records them with this task.", strays.Select(x => x.Feature).Distinct().ToList() is [var one] ? $"Move to /{one}" : "Move them there", () => _ = ToggleDone(t.Id, "move"));
    }

    public static string StrayText(WorkTask t, IReadOnlyList<(string Path, string Feature)> strays)
        => $"“{t.Title}” changed files that mainly belong to {(strays.Select(x => x.Feature).Distinct().Count() == 1 ? "another feature" : "other features")}: "
           + string.Join("; ", strays.GroupBy(x => x.Feature).Select(g => $"{string.Join(", ", g.Take(5).Select(x => x.Path))}{(g.Count() > 5 ? $" and {g.Count() - 5} more" : "")} (/{g.Key})")) + ".";

    /// <summary>Moves edits into tasks of the features their files belong to, and records them there. False when they can't be: why is told.</summary>
    private async Task<bool> MoveStrays(WorkTask t, TaskFolder folder, List<(string Path, string Feature)> strays, Project p, Solution s)
    {
        var made = new List<WorkTask>();
        _recording.Add(t.Id);
        // The window doesn't close while edits are between two folders.
        var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Recording = System.Threading.Tasks.Task.WhenAll(Recording, moved.Task);
        try
        {
            Commit();
            foreach (var group in strays.GroupBy(x => x.Feature))
            {
                var r = new WorkTask { Id = NewId("t-"), Node = NodeId(p.Id, group.Key), Title = t.Title, Time = Now, AskedBy = t.Id, Own = true, Reply = t.Reply };
                var there = await System.Threading.Tasks.Task.Run(() => s.MakeFolder(FolderPath(r), group.Key));
                (_folders[r.Id], r.Base) = (there, there.Commit);
                made.Add(r);
                if (group.Select(x => x.Path).FirstOrDefault(f => there.DiskText(f) != folder.BaseText(f)) is { } other)
                    throw new CgException($"{other} is another file in /{group.Key} by now, so the edit can't be moved there as it is. /done here records it with this task.");
            }
            foreach (var r in made)
            {
                var files = strays.Where(x => x.Feature == FeatureOf(r)).Select(x => x.Path).ToList();
                await System.Threading.Tasks.Task.Run(() => folder.Give(_folders[r.Id], files));
                r.Edited = true;
                Say(r, "note", $"Moved here from “{t.Title}” in /{FeatureOf(t)}: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}.");
                Say(t, "note", $"Moved to /{FeatureOf(r)}, and recorded there: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? ", …" : "")}.");
                D.Tasks.Add(r);
            }
            await LookAt(t);
            // They are described while this one is recorded.
            foreach (var r in made) HandingOver = System.Threading.Tasks.Task.WhenAll(HandingOver, ToggleDone(r.Id, "here"));
            return true;
        }
        catch (Exception ex) when (IsTrouble(ex))
        {
            foreach (var r in made.Where(r => !D.Tasks.Contains(r))) DropFolder(r);
            Fail(ex.Message);
            return false;
        }
        finally
        {
            _recording.Remove(t.Id);
            moved.SetResult();
        }
    }
}

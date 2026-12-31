using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Checks;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Chat;

/// <summary>
/// What the chat shows. Everything said or typed has a place, and the chat shows the one it is in with those below it, in
/// the order things happened, so that new lines come at the end as in a terminal.
/// </summary>
[Part]
public sealed class Conversation(AppData data, Activity activity, Solutions solutions, Tree tree, TaskBook book, Places places, CommandLog log, Workers workers,
    AgentTurns agents, Overlaps overlaps, TaskChanges changes, StrayEdits strayEdits, HandOvers handOvers, FeatureChecks checks)
{
    /// <summary>How many blocks a feature's or a project's chat shows, and how many more /more adds.</summary>
    private const int BlocksShown = 30;

    private (Place At, int Blocks) _more;

    /// <summary>What a task is waiting for or doing, in a few words; null when nothing is going on.</summary>
    public string? StateOf(WorkTask t)
    {
        var running = activity.IsRunning(t.Id);
        if (activity.IsClosing(t.Id)) return Workers.ClosingText(t);
        if (t.Rejected) return "rejected";
        var states = new[]
        {
            agents.IsWaiting(t.Id) ? "waits for its turn" : activity.IsPreparing(t.Id) ? "its folder is being made" : activity.IsPlanning(t.Id) ? "planning" : running ? workers.AgentOf(t).Name + " is working" : workers.MakerOf(t) is not null ? workers.AgentOf(t).Name + " is making it" : null,
            handOvers.HandOverOf(t) is { } asked ? (asked.Asks ? "needs an answer about /" : "waits for a change in /") + asked.Task.Feature : null,
            t.Plan is not null ? "plan to review" : null,
            t is { Queued: not null, Done: false } && t.Plan is null && !running ? t.AskedBy is null ? "waits for its turn in the plan" : "not begun yet" : null,
            strayEdits.StraysOf(t).Count > 0 ? "changed other features' files" : null,
            overlaps.OverlapsOf(t) is [{ Clash: true } same, ..] ? $"changes the same places as “{book.Task(same.Other)!.Title}”" : null,
            activity.IsRecording(t.Id) ? "being recorded" : book.HasEdits(t) ? "edits not recorded yet" : null,
        }.OfType<string>().ToList();
        return states.Count == 0 ? null : string.Join(" · ", states);
    }

    /// <summary>The chat's place in a few words, under its title: how many tasks there are, or how the task is doing.</summary>
    public string PlaceStatus()
    {
        if (book.Task(data.U.Task) is { } t) return (book.IsQuestion(t) ? "Question" : t.Parent is null ? "Task" : "Sub-task") + " · " + (StateOf(t) ?? (t.Done ? "done" : "open"));
        if (tree.Node(data.U.Node) is not { } n) return "Commands work anywhere: /help lists them";
        var under = tree.Subtree(n.Id).ToHashSet(StringComparer.Ordinal);
        var tasks = data.D.Tasks.Where(x => under.Contains(x.Node)).ToList();
        var asked = n.IsTrunk ? tasks.Count(x => x.Node == n.Id) : 0;
        var (work, open) = (tasks.Count - asked, tasks.Count(x => !x.Done && !(n.IsTrunk && x.Node == n.Id)));
        var rejected = tasks.Count(x => x.Rejected);
        return (work == 0 ? "No tasks yet" : $"{Plural(work, "task")}, {(open > 0 ? open + " open" : rejected > 0 ? "none open" : "all done")}{(rejected > 0 ? $", {rejected} rejected" : "")}")
               + (asked > 0 ? $" · {Plural(asked, "question")}" : "")
               + (solutions.Proj(n.Project) is { } p && checks.CheckOf(p, n.Feature) is CheckState.Failed ? " · doesn't pass its check" : "");
    }

    /// <summary>The files a task has changed so far, to say how much it did.</summary>
    public int FileCount(WorkTask t) => changes.FilesOf(t).Count;

    /// <summary>
    /// What the chat shows now. With <paramref name="taskOnly"/> (the chat under the tasks) and no task picked, only what
    /// was typed in the feature itself.
    /// </summary>
    public ChatView Chat(bool taskOnly = false)
    {
        var at = places.Place;
        var own = book.Task(at.Task);
        // How far below the chat's place each feature is: only the place itself, when a task is open.
        var depths = own is null ? places.Depths(at.Node) : [];
        var tasks = own is null && taskOnly ? [] : places.Below(at);

        int? DepthOf(Place place)
            => place == at ? 0
                : place.Task is { } id ? tasks.TryGetValue(id, out var t) ? t.Depth : null
                : own is null && !taskOnly && place.Node is { } node && depths.TryGetValue(node, out var d) ? d : null;

        // On a tie the prompt's line comes first, then the order they were added in.
        var all = new List<(long Time, int Kind, int Order, ChatEntry Entry, WorkTask? Task, string? Node, int Depth, int Steps)>();
        AddLines();
        foreach (var (t, depth, _) in tasks.Values) AddMessages(t, depth);
        all.Sort((a, b) => a.Time != b.Time ? a.Time.CompareTo(b.Time) : a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : a.Order.CompareTo(b.Order));

        void Put(int kind, long time, ChatEntry entry, WorkTask? task, string? node, int depth, int steps = 0)
            => all.Add((time, kind, all.Count, entry, task, node, depth, steps));

        void AddLines()
        {
            // The last command of each place one level down, until it has answered: without an answer it isn't shown there.
            var asked = new Dictionary<Place, ShellLine>();
            // Of several moves to here in a row, only the last shows: the others led nowhere else.
            var passed = new HashSet<ShellLine>();
            ShellLine? next = null;
            foreach (var line in log.Shell.Reverse().Where(l => l.At == at))
            {
                if (line is { Moved: true, Who: "cmd" } && next is { Moved: true, Who: "cmd" }) passed.Add(line);
                next = line;
            }
            foreach (var line in log.Shell)
            {
                if (DepthOf(line.At) is not { } depth || depth > 1) continue;
                if (depth == 0)
                {
                    if (!passed.Contains(line)) Put(0, line.Time, new(null, line), own, at.Node, 0);
                }
                else if (line.Moved) continue;
                else if (line.Who == "cmd") asked[line.At] = line;
                else if (line.Who is "out" or "err" && line.Text.Length > 0 && asked.Remove(line.At, out var command))
                    Put(0, command.Time, new(null, command, line), book.Task(line.At.Task), line.At.Node, 1);
            }
        }

        void AddMessages(WorkTask t, int depth)
        {
            var (time, steps, before) = (0L, 0, all.Count);
            foreach (var m in t.Messages)
            {
                time = Math.Max(time, m.Time);   // a task's messages stay in their order
                if (depth == 0 || (depth == 1 ? m.Who is "you" or "claude" or "error" || IsRecorded(m) : m.Who == "you"))
                {
                    Put(1, time, new(m, null), t, t.Node, depth, steps);
                    steps = 0;
                }
                else if (m.Who is "step" or "tool") steps++;
            }
            if (depth == 0) return;
            // A task nobody prompted here: recorded elsewhere, or not started. One that waits for its turn in a plan comes last.
            if (all.Count == before) Put(1, t.Queued is not null ? long.MaxValue : Math.Max(t.Time, t.Messages.FirstOrDefault()?.Time ?? 0), new(new Message { Who = "none", Time = t.Time }, null), t, t.Node, depth);
            else if (steps > 0) all[^1] = all[^1] with { Steps = all[^1].Steps + steps };   // what it is doing now
        }

        var blocks = new List<ChatBlock>();
        foreach (var x in all)
        {
            var block = blocks.Count > 0 ? blocks[^1] : null;
            if (block is null || block.Task != x.Task || block.Node != x.Node || block.Depth != x.Depth)
                blocks.Add(block = new ChatBlock { Task = x.Task, Node = x.Node, Depth = x.Depth, IsPart = x.Task is { } part && tasks[part.Id].IsPart });
            if (x.Entry.Message?.Who != "none") block.Entries.Add(x.Entry);
            if (x.Entry.Message?.Who == "you") block.Prompts++;
            block.Steps += x.Steps;
            block.Time = x.Time == long.MaxValue ? x.Entry.Time : x.Time;
        }

        var last = all.FindLast(x => x.Time < long.MaxValue);
        var stamp = (all.Count, last.Time, last.Entry is null ? 0 : (last.Entry.Message?.Text ?? last.Entry.Line!.Text).Length);
        var earlier = own is not null ? 0 : Math.Max(0, blocks.Count - BlocksShown - (_more.At == at ? _more.Blocks : 0));
        if (earlier > 0) blocks.RemoveRange(0, earlier);
        // A feature is named where it changes: at the start it is the chat's own.
        var feature = at.Node;
        foreach (var b in blocks)
        {
            if (b.Node == feature || b.IsPart) continue;
            feature = b.Node;
            if (b.Entries is [{ Line: { Moved: true, Who: "cmd" } }, ..]) continue;   // the command that led there says where
            b.Feature = "/" + tree.Node(b.Node)?.Feature;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = blocks.Count - 1; i >= 0; i--) blocks[i].Newest = blocks[i].Task is { } t && seen.Add(t.Id);
        return new(blocks, earlier, stamp);
    }

    private static bool IsRecorded(Message m) => m.Who == "note" && m.Text.StartsWith(RepositoryNotes.RecordedNote, StringComparison.Ordinal);

    /// <summary>Shows more of what happened earlier in this place, until the chat moves to another.</summary>
    public void ShowEarlier()
    {
        _more = (places.Place, (_more.At == places.Place ? _more.Blocks : 0) + BlocksShown);
        data.Refresh();
    }
}

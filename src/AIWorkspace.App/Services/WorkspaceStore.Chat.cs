using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

/// <summary>
/// Where something in the chat belongs: a task, else a feature, else a project; all null before any is picked. The chat
/// is always in a place, as a shell is in a folder.
/// </summary>
public readonly record struct Place(string? Project, string? Node, string? Task);

/// <summary>One thing the chat shows: a message of a task, or a line of the prompt.</summary>
/// <param name="Answer">For a command shown in short: what it answered.</param>
public sealed record ChatEntry(Message? Message, ShellLine? Line, ShellLine? Answer = null)
{
    public long Time => Message?.Time ?? Line!.Time;
}

/// <summary>
/// What happened in one place without anything elsewhere in between. How much of it shows depends on how far below the
/// chat's own place it is: there everything, one level down the prompts and the answers, deeper only that it happened.
/// </summary>
public sealed class ChatBlock
{
    /// <summary>The task it is in; null for what was typed in a feature.</summary>
    public WorkTask? Task { get; init; }
    public string? Node { get; init; }
    /// <summary>0 for the chat's own place, 1 for one level below it, and so on.</summary>
    public int Depth { get; init; }
    /// <summary>The feature to name above it ("/Site/Guide"), when it is another than the block's above; else null.</summary>
    public string? Feature { get; internal set; }
    /// <summary>It shows under the task whose plan it is a part of, or that asked for it, not under its own feature.</summary>
    public bool IsPart { get; init; }
    public List<ChatEntry> Entries { get; } = [];
    /// <summary>How many of the agent's steps are left out.</summary>
    public int Steps { get; internal set; }
    /// <summary>How many prompts it holds.</summary>
    public int Prompts { get; internal set; }
    /// <summary>When the last of it happened.</summary>
    public long Time { get; internal set; }
    /// <summary>It is the task's newest one here.</summary>
    public bool Newest { get; internal set; }
}

/// <param name="Earlier">How many blocks before these are left out (see <see cref="WorkspaceStore.ShowEarlier"/>).</param>
/// <param name="Stamp">Differs when something was added at the end, not when earlier blocks are shown.</param>
public sealed record ChatView(IReadOnlyList<ChatBlock> Blocks, int Earlier, (int, long, int) Stamp);

/// <summary>
/// What the chat shows. Everything said or typed has a place, and the chat shows the one it is in with those below it, in
/// the order things happened, so that new lines come at the end as in a terminal.
/// </summary>
public sealed partial class WorkspaceStore
{
    /// <summary>How many blocks a feature's or a project's chat shows, and how many more /more adds.</summary>
    private const int BlocksShown = 30;

    /// <summary>The note a recording leaves in its task begins with this. Of a task's notes it is the one its feature's chat shows.</summary>
    private const string RecordedNote = "Recorded ";

    private (Place At, int Blocks) _more;

    /// <summary>Where the chat and its prompt are: in the picked task, else the picked feature, else the project's root.</summary>
    public Place Place => Task(U.Task) is { } t ? PlaceOf(t) : new(U.Project, U.Node ?? RootOf(U.Project)?.Id, null);

    public static Place PlaceOf(WorkTask t) => new(t.Project, t.Node, t.Id);

    /// <summary>
    /// The feature the prompt is in: the open task's, which can be one below the feature picked in the tree, else that one.
    /// Commands that act on "this feature" mean it.
    /// </summary>
    private FeatureNode? Here => Node(Task(U.Task)?.Node ?? U.Node);

    /// <summary>What a task is waiting for or doing, in a few words; null when nothing is going on.</summary>
    public string? StateOf(WorkTask t)
    {
        var running = Activity.IsRunning(t.Id);
        if (Activity.IsClosing(t.Id)) return ClosingText(t);
        if (t.Rejected) return "rejected";
        var states = new[]
        {
            IsWaiting(t.Id) ? "waits for its turn" : Activity.IsPreparing(t.Id) ? "its folder is being made" : Activity.IsPlanning(t.Id) ? "planning" : running ? AgentOf(t).Name + " is working" : MakerOf(t) is not null ? AgentOf(t).Name + " is making it" : null,
            HandOverOf(t) is { } asked ? (asked.Asks ? "needs an answer about /" : "waits for a change in /") + asked.Task.Feature : null,
            t.Plan is not null ? "plan to review" : null,
            t is { Queued: not null, Done: false } && t.Plan is null && !running ? t.AskedBy is null ? "waits for its turn in the plan" : "not begun yet" : null,
            StraysOf(t).Count > 0 ? "changed other features' files" : null,
            OverlapsOf(t) is [{ Clash: true } same, ..] ? $"changes the same places as “{Task(same.Other)!.Title}”" : null,
            Activity.IsRecording(t.Id) ? "being recorded" : HasEdits(t) ? "edits not recorded yet" : null,
        }.OfType<string>().ToList();
        return states.Count == 0 ? null : string.Join(" · ", states);
    }

    /// <summary>The chat's place in a few words, under its title: how many tasks there are, or how the task is doing.</summary>
    public string PlaceStatus()
    {
        if (Task(U.Task) is { } t) return (IsQuestion(t) ? "Question" : t.Parent is null ? "Task" : "Sub-task") + " · " + (StateOf(t) ?? (t.Done ? "done" : "open"));
        if (Node(U.Node) is not { } n) return "Commands work anywhere: /help lists them";
        var under = Subtree(n.Id).ToHashSet(StringComparer.Ordinal);
        var tasks = D.Tasks.Where(x => under.Contains(x.Node)).ToList();
        var asked = n.IsTrunk ? tasks.Count(x => x.Node == n.Id) : 0;
        var (work, open) = (tasks.Count - asked, tasks.Count(x => !x.Done && !(n.IsTrunk && x.Node == n.Id)));
        var rejected = tasks.Count(x => x.Rejected);
        return (work == 0 ? "No tasks yet" : $"{Plural(work, "task")}, {(open > 0 ? open + " open" : rejected > 0 ? "none open" : "all done")}{(rejected > 0 ? $", {rejected} rejected" : "")}")
               + (asked > 0 ? $" · {Plural(asked, "question")}" : "")
               + (Proj(n.Project) is { } p && CheckOf(p, n.Feature) is CheckState.Failed ? " · doesn't pass its check" : "");
    }

    /// <summary>The files a task has changed so far, to say how much it did.</summary>
    public int FileCount(WorkTask t) => FilesOf(t).Count;

    /// <summary>
    /// What the chat shows now. With <paramref name="taskOnly"/> (the chat under the tasks) and no task picked, only what
    /// was typed in the feature itself.
    /// </summary>
    public ChatView Chat(bool taskOnly = false)
    {
        var at = Place;
        var own = Task(at.Task);
        // How far below the chat's place each feature is: only the place itself, when a task is open.
        var depths = own is null ? Depths(at.Node) : [];
        var tasks = own is null && taskOnly ? [] : Below(at);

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
            foreach (var line in _shell.AsEnumerable().Reverse().Where(l => l.At == at))
            {
                if (line is { Moved: true, Who: "cmd" } && next is { Moved: true, Who: "cmd" }) passed.Add(line);
                next = line;
            }
            foreach (var line in _shell)
            {
                if (DepthOf(line.At) is not { } depth || depth > 1) continue;
                if (depth == 0)
                {
                    if (!passed.Contains(line)) Put(0, line.Time, new(null, line), own, at.Node, 0);
                }
                else if (line.Moved) continue;
                else if (line.Who == "cmd") asked[line.At] = line;
                else if (line.Who is "out" or "err" && line.Text.Length > 0 && asked.Remove(line.At, out var command))
                    Put(0, command.Time, new(null, command, line), Task(line.At.Task), line.At.Node, 1);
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
            b.Feature = "/" + Node(b.Node)?.Feature;
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = blocks.Count - 1; i >= 0; i--) blocks[i].Newest = blocks[i].Task is { } t && seen.Add(t.Id);
        return new(blocks, earlier, stamp);
    }

    /// <summary>
    /// The tasks a place shows, with how far below it each one is: the open task with its sub-tasks, or the tasks of the
    /// feature and those under it. The parts of a task's plan, and what it asked for in other features, are under that task too.
    /// </summary>
    private Dictionary<string, (WorkTask Task, int Depth, bool IsPart)> Below(Place at)
    {
        var tasks = new Dictionary<string, (WorkTask Task, int Depth, bool IsPart)>(StringComparer.Ordinal);
        var kids = D.Tasks.Where(t => t.Parent is not null).ToLookup(t => t.Parent!, StringComparer.Ordinal);
        if (Task(at.Task) is { } own) Add(own, 0, false);
        else
        {
            var depths = Depths(at.Node);
            foreach (var t in D.Tasks)
                if (depths.TryGetValue(t.Node, out var depth) && !(Task(t.Parent) is { } parent && depths.ContainsKey(parent.Node))) Add(t, depth + 1, false);
        }
        // A part in the place's own feature is a task of that feature like any other.
        foreach (var part in D.Tasks.Where(t => (t.PartOf ?? t.AskedBy) is not null && t.Node != at.Node))
            if (tasks.TryGetValue((part.PartOf ?? part.AskedBy)!, out var whole)) Add(part, whole.Depth + 1, true);
        return tasks;

        void Add(WorkTask t, int depth, bool isPart)
        {
            if (tasks.TryGetValue(t.Id, out var was) && (was.IsPart || !isPart)) return;
            tasks[t.Id] = (t, was.Task is null ? depth : Math.Min(was.Depth, depth), isPart);
            foreach (var kid in kids[t.Id]) Add(kid, depth + 1, isPart);
        }
    }

    private static bool IsRecorded(Message m) => m.Who == "note" && m.Text.StartsWith(RecordedNote, StringComparison.Ordinal);

    /// <summary>The feature and those below it, each with how far below it is.</summary>
    private Dictionary<string, int> Depths(string? node)
    {
        var depths = new Dictionary<string, int>(StringComparer.Ordinal);
        if (node is null) return depths;
        var kids = Nodes().Values.ToLookup(n => n.Parent, n => n.Id);
        var next = new Queue<string>([node]);
        depths[node] = 0;
        while (next.TryDequeue(out var id))
            foreach (var kid in kids[id])
                if (depths.TryAdd(kid, depths[id] + 1)) next.Enqueue(kid);
        return depths;
    }

    /// <summary>Shows more of what happened earlier in this place, until the chat moves to another.</summary>
    public void ShowEarlier()
    {
        _more = (Place, (_more.At == Place ? _more.Blocks : 0) + BlocksShown);
        Changed?.Invoke();
    }

    // ---------- where the prompt's lines belong ----------

    /// <summary>A command that is running, with the lines it has put in the chat.</summary>
    private sealed class CommandRun
    {
        public Place At { get; set; }
        /// <summary>It took the user to another place.</summary>
        public bool Moved { get; set; }
        public List<ShellLine> Lines { get; } = [];
    }

    /// <summary>
    /// The command this code runs for. It follows the command across its waits, so that an answer that comes late still
    /// goes where the command was given, wherever the user is by then.
    /// </summary>
    private readonly AsyncLocal<CommandRun?> _run = new();

    /// <summary>The command a click showed last, for when the click moves the user.</summary>
    private ShellLine? _clicked;

    /// <summary>
    /// After the user is taken to another place: the command that did it (typed, or shown for a click) goes along, so the
    /// chat there says how they came.
    /// </summary>
    private void Arrived()
    {
        SeeJobs();
        var to = Place;
        if (_run.Value is { } run)
        {
            if (run.At == to) return;
            (run.At, run.Moved) = (to, true);
            foreach (var line in run.Lines) (line.At, line.Moved) = (to, true);
        }
        else if (_clicked is { } c && _shell.Count > 0 && ReferenceEquals(_shell[^1], c) && c.At != to)
            (c.At, c.Moved) = (to, true);
    }

    /// <summary>What is typed and not sent yet, by the chat it is in (the Chat blade, or the one under the tasks) and its place.</summary>
    private readonly Dictionary<(string Chat, Place At), string> _drafts = [];

    /// <summary>
    /// What is typed and not sent yet in a chat, in the place it is in: what was meant for one task never goes to another.
    /// Kept here, so folding a chat keeps it.
    /// </summary>
    public string DraftOf(string chat) => _drafts.GetValueOrDefault((chat, Place), "");

    public void KeepDraft(string chat, string text)
    {
        if (text.Length > 0) _drafts[(chat, Place)] = text;
        else _drafts.Remove((chat, Place));
    }

    /// <summary>After a feature was renamed: what names it here follows.</summary>
    private void MovePlaces(Func<string, string> map)
    {
        Place To(Place p) => p.Node is { } node ? p with { Node = map(node) } : p;
        foreach (var line in _shell) line.At = To(line.At);
        foreach (var (key, text) in _drafts.ToList())
        {
            _drafts.Remove(key);
            _drafts[(key.Chat, To(key.At))] = text;
        }
        _more = (To(_more.At), _more.Blocks);
    }
}

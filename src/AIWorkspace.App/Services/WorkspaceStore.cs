using System.Text.Json;
using AIWorkspace.App.Model;
using ChangeGraph.Model;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>The days the period slider covers, from the project's first activity to today, with the activity on each day.</summary>
public sealed record Span(long Start, int Days, int[] Counts);

/// <summary>A message for the bar under the top bar: what went wrong, with something to do about it when there is.</summary>
/// <summary>What the bar under the top bar says: a problem, or (<paramref name="Good"/>) how something went.</summary>
public sealed record Problem(string Text, string? ActionLabel = null, Action? Action = null, bool Good = false);

/// <summary>
/// The workspace and everything the blades ask of it. The app's own data (projects, tasks, prompts) is saved to a JSON
/// file; features and file changes come from each project's ChangeGraph repository. Every change goes through here and
/// raises <see cref="Changed"/> so the page renders again.
/// </summary>
public sealed partial class WorkspaceStore
{
    public const long Day = 86_400_000;

    private readonly string _file;
    private readonly Dictionary<string, Solution?> _solutions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _openErrors = new(StringComparer.Ordinal);
    private Dictionary<string, FeatureNode>? _nodes;

    /// <param name="file">Where the app's data is saved.</param>
    /// <param name="agent">What runs prompts: the chosen agent's CLI unless a test gives a stand-in for all of them.</param>
    public WorkspaceStore(string file, IAgent? agent = null)
    {
        _file = file;
        Runner = agent is null ? a => a.Create() : _ => agent;
        D = Load(file) ?? new Workspace();
        // Opening each project's repository now adopts what was recorded outside the app since it last ran, before
        // anything is drawn (see Adopt).
        foreach (var p in D.Projects.ToList()) Sol(p.Id);
        TidyFolders();
        PauseHandOvers();
    }

    public Workspace D { get; private set; }

    public UiState U => D.Ui;

    /// <summary>What runs an agent's prompts.</summary>
    public Func<AgentInfo, IAgent> Runner { get; set; }

    public event Action? Changed;

    /// <summary>What went wrong last, until the user dismisses it.</summary>
    public Problem? Problem { get; private set; }

    /// <summary>Saves and asks the page to render again.</summary>
    public void Commit()
    {
        _soon = false;
        _nodes = null;
        Save();
        Changed?.Invoke();
        _committed = Environment.TickCount64;
    }

    /// <summary>When the last <see cref="Commit"/> was done, and whether one is waiting to follow it.</summary>
    private long _committed;
    private bool _soon;

    /// <summary>
    /// <see cref="Commit"/>, a few times a second at most: for an agent's steps, which can come faster than the window can
    /// be drawn. The last of them is never left out: when it comes too early, it is saved and shown a moment later.
    /// </summary>
    private async void CommitSoon()
    {
        const int apart = 250;
        var wait = _committed + apart - Environment.TickCount64;
        if (wait <= 0) { Commit(); return; }
        if (_soon) return;
        _soon = true;
        await System.Threading.Tasks.Task.Delay((int)wait);
        if (_soon) Commit();
    }

    public void Fail(string text, string? actionLabel = null, Action? action = null)
    {
        Problem = new Problem(text, actionLabel, action);
        Commit();
    }

    public void DismissProblem()
    {
        Problem = null;
        Changed?.Invoke();
    }

    /// <summary>Runs the problem's action, then dismisses it.</summary>
    public void SolveProblem()
    {
        var p = Problem;
        Problem = null;
        p?.Action?.Invoke();
        Changed?.Invoke();
    }

    // ---------- loading and saving ----------

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private static Workspace? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var w = JsonSerializer.Deserialize<Workspace>(File.ReadAllText(file), Json);
            if (w is { Version: 2 }) return w;
            // The prototype's data (simulated changes) isn't read, but it is kept beside the new file, not overwritten.
            var kept = Path.ChangeExtension(file, ".v1.json");
            if (!File.Exists(kept)) File.Copy(file, kept);
            return null;
        }
        catch (Exception)
        {
            // An unreadable file starts again empty rather than stopping the app.
            return null;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(D, Json));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another program has the file for a moment. Keep working in memory; the next save tries again.
        }
    }

    // ---------- small helpers ----------

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..7];

    public static DateTime Local(long t) => DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime;

    public static long Millis(DateTimeOffset t) => t.ToUnixTimeMilliseconds();

    /// <summary>"17 Dec, 21:54".</summary>
    public static string When(long t) => Local(t).ToString("d MMM, HH:mm");

    public static string FormatDay(long t) => Local(t).ToString("d MMM");

    /// <summary>The start of the local day of <paramref name="t"/>, <paramref name="add"/> days later.</summary>
    public static long DayStart(long t, int add = 0)
    {
        var d = Local(t).Date.AddDays(add);
        return new DateTimeOffset(d, TimeZoneInfo.Local.GetUtcOffset(d)).ToUnixTimeMilliseconds();
    }

    public static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    public static string Plural(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";

    // ---------- solutions ----------

    /// <summary>The project's ChangeGraph repository, or null when its folder can't be opened (see <see cref="ProjectProblem"/>).</summary>
    public Solution? Sol(string? projectId)
    {
        if (projectId is null || Proj(projectId) is not { } p) return null;
        if (_solutions.TryGetValue(p.Id, out var open)) return open;
        Solution? s = null;
        try
        {
            if (!Directory.Exists(p.Folder)) _openErrors[p.Id] = $"The folder {p.Folder} is not there.";
            else if (Solution.IsRepository(p.Folder)) s = Solution.Open(p.Folder);
            else _openErrors[p.Id] = Solution.HasEarlierData(p.Folder)
                ? $"{p.Folder} was made with an earlier ChangeGraph (its .cg folder), which spaice no longer reads. To start it afresh, remove the project here and open the folder again: the .cg folder is left as it is."
                : $"ChangeGraph hasn't been started in {p.Folder}. Remove the project here and open the folder again to start it.";
        }
        catch (Exception e)
        {
            _openErrors[p.Id] = e.Message;
        }
        if (s is not null)
        {
            _openErrors.Remove(p.Id);
            if (Safely(() => Adopt(p, s), false)) Save();
        }
        return _solutions[p.Id] = s;
    }

    /// <summary>Why the project's folder could not be opened, if it couldn't.</summary>
    public string? ProjectProblem(string projectId) => Sol(projectId) is null ? _openErrors.GetValueOrDefault(projectId) : null;

    // ---------- the feature tree, from ChangeGraph ----------

    public static string NodeId(string projectId, string feature) => projectId + ":" + feature;

    private Dictionary<string, FeatureNode> Nodes()
    {
        if (_nodes is not null) return _nodes;
        var nodes = new Dictionary<string, FeatureNode>(StringComparer.Ordinal);
        foreach (var p in D.Projects)
        {
            if (Sol(p.Id) is not { } s) continue;
            List<ChangeGraph.Model.Feature> features;
            try { features = s.Features(); }
            catch (Exception e) when (e is CgException or IOException) { _openErrors[p.Id] = e.Message; continue; }
            foreach (var f in features)
                nodes[NodeId(p.Id, f.Name)] = new FeatureNode
                {
                    Id = NodeId(p.Id, f.Name),
                    Project = p.Id,
                    // Top-level features branch off main at the original code, so that's where they are shown.
                    Parent = s.IsTrunk(f.Name) ? null : NodeId(p.Id, f.Parent ?? s.Trunk),
                    Name = f.ShortName,
                    Feature = f.Name,
                    IsTrunk = s.IsTrunk(f.Name),
                };
        }
        return _nodes = nodes;
    }

    public FeatureNode? Node(string? id) => id is not null && Nodes().TryGetValue(id, out var n) ? n : null;

    public IEnumerable<FeatureNode> Kids(string id)
        => Arranged(Nodes().Values.Where(n => n.Parent == id));

    /// <summary>The project's top-level features: the roots of its tree.</summary>
    public List<FeatureNode> TopNodes(string? project)
        => Nodes().Values.Where(n => n.Project == project && n.Parent is null).OrderBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The root of the project's tree: "main", which holds its releases.</summary>
    public FeatureNode? RootOf(string? project) => TopNodes(project).OrderByDescending(n => n.IsTrunk).FirstOrDefault();

    public List<string> Subtree(string id)
    {
        var output = new List<string> { id };
        for (var i = 0; i < output.Count; i++) output.AddRange(Kids(output[i]).Select(k => k.Id));
        return output;
    }

    /// <summary>The node and its ancestors, root first.</summary>
    public List<FeatureNode> Chain(string? id)
    {
        var output = new List<FeatureNode>();
        for (var n = Node(id); n is not null; n = Node(n.Parent)) output.Insert(0, n);
        return output;
    }

    /// <summary>Why a feature name can't be used, or null when it can: ChangeGraph's rule for feature names.</summary>
    public static string? FeatureNameProblem(string? name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        if (name is "." or "..") return "A feature can't be called . or ..";
        if (name.FirstOrDefault(ch => !char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.')) is var bad and not '\0')
            return bad == ' ' ? "No spaces: use letters, digits, - _ or ." : $"“{bad}” isn't allowed: use letters, digits, - _ or .";
        return null;
    }

    // ---------- projects and tasks ----------

    public Project? Proj(string? id) => id is null ? null : D.Projects.Find(p => p.Id == id);

    public WorkTask? Task(string? id) => id is null ? null : D.Tasks.Find(t => t.Id == id);

    public static string ProjectOf(WorkTask t) => t.Node[..t.Node.IndexOf(':')];

    /// <summary>The ChangeGraph feature a task works in.</summary>
    public static string FeatureOf(WorkTask t) => t.Node[(t.Node.IndexOf(':') + 1)..];

    /// <summary>A task's sub-tasks, oldest first.</summary>
    public List<WorkTask> TaskKids(string id) => D.Tasks.Where(t => t.Parent == id).OrderBy(t => t.Time).ToList();

    /// <summary>The task and all its sub-tasks, at any depth.</summary>
    public List<string> TaskSubtree(string id)
    {
        var output = new List<string> { id };
        for (var i = 0; i < output.Count; i++) output.AddRange(TaskKids(output[i]).Select(k => k.Id));
        return output;
    }

    /// <summary>The task and its parent tasks, the top one first.</summary>
    public List<WorkTask> TaskChain(WorkTask t)
    {
        var output = new List<WorkTask>();
        for (var x = t; x is not null; x = x.Parent is null ? null : Task(x.Parent)) output.Insert(0, x);
        return output;
    }

    /// <summary>The task that made a ChangeGraph recording, if one of this workspace's did.</summary>
    public WorkTask? TaskOfGroup(string group) => D.Tasks.Find(t => t.Recordings.Any(r => r.Group == group));

    public Recording? RecordingOf(string group) => D.Tasks.SelectMany(t => t.Recordings).FirstOrDefault(r => r.Group == group);

    /// <summary>Every change a task and its sub-tasks recorded.</summary>
    public List<Change> RecordedChanges(WorkTask t)
    {
        if (Sol(ProjectOf(t)) is not { } s) return [];
        return TaskSubtree(t.Id).Select(Task).OfType<WorkTask>().SelectMany(x => x.Recordings).SelectMany(r => s.Group(r.Group)).ToList();
    }

    // ---------- what uses what (see Solution.UsesOf) ----------

    /// <summary>
    /// Outside the picked feature's subtree: the features it uses (<c>Uses</c>) and those that use it (<c>UsedBy</c>),
    /// as node ids.
    /// </summary>
    public (HashSet<string> Uses, HashSet<string> UsedBy) LinksOf(string nodeId)
    {
        if (Node(nodeId) is not { } n || Proj(n.Project) is not { } p || Sol(n.Project) is not { } s) return ([], []);
        var inside = Subtree(nodeId).Select(id => Node(id)!.Feature).ToHashSet(StringComparer.Ordinal);
        var uses = new HashSet<string>();
        var by = new HashSet<string>();
        foreach (var (f, from) in AllLinks(p, s))
        {
            if (inside.Contains(f) && !inside.Contains(from)) uses.Add(NodeId(n.Project, from));
            if (inside.Contains(from) && !inside.Contains(f)) by.Add(NodeId(n.Project, f));
        }
        return (uses, by);
    }

    /// <summary>Whether any feature uses another.</summary>
    public bool HasDependencies(string? project) => Proj(project) is { } p && Sol(project) is { } s && AllLinks(p, s).Any();

    // ---------- period filter ----------

    private (long From, long To) Range()
    {
        if (U.Project is not null && U.Range.TryGetValue(U.Project, out var r) && r.Length == 2)
            return (r[0] ?? long.MinValue, r[1] ?? long.MaxValue);
        return (long.MinValue, long.MaxValue);
    }

    public bool InPeriod(long t)
    {
        var (a, b) = Range();
        return t >= a && t <= b;
    }

    public bool Filtering
        => U.Project is not null && U.Range.TryGetValue(U.Project, out var r) && r.Length == 2 && (r[0] is not null || r[1] is not null);

    /// <summary>A task is in the period when it started in it, or any of its messages or recordings falls inside it.</summary>
    public bool TaskInPeriod(WorkTask t)
        => InPeriod(t.Time) || t.Messages.Any(m => InPeriod(m.Time)) || t.Recordings.Any(r => InPeriod(r.Time));

    public Span? SpanOf(string? project)
    {
        if (project is null) return null;
        var ts = new List<long>();
        foreach (var t in D.Tasks.Where(t => ProjectOf(t) == project))
        {
            ts.Add(t.Time);
            ts.AddRange(t.Messages.Select(m => m.Time));
            ts.AddRange(t.Recordings.Select(r => r.Time));
        }
        if (ts.Count == 0) return null;
        long a = DayStart(ts.Min()), b = DayStart(Math.Max(Now, ts.Max()));
        var days = (int)Math.Round((double)(b - a) / Day) + 1;
        var counts = new int[days];
        foreach (var t in ts) counts[Math.Clamp((int)Math.Round((double)(DayStart(t) - a) / Day), 0, days - 1)]++;
        return new Span(a, days, counts);
    }

    public static int DayIndex(Span span, long t)
        => Math.Clamp((int)Math.Round((double)(DayStart(t) - span.Start) / Day), 0, span.Days - 1);

    /// <summary>The slider positions of the current period, as day indexes.</summary>
    public (int From, int To) PeriodDays(Span span)
    {
        long?[] r = U.Project is not null && U.Range.TryGetValue(U.Project, out var x) ? x : [null, null];
        return (r[0] is { } a ? DayIndex(span, a) : 0, r[1] is { } b ? DayIndex(span, b) : span.Days - 1);
    }

    public void SetPeriod(Span span, int from, int to, bool movingFrom)
    {
        if (U.Project is null) return;
        if (from > to) { if (movingFrom) from = to; else to = from; }
        U.Range[U.Project] = [from <= 0 ? null : DayStart(span.Start, from), to >= span.Days - 1 ? null : DayStart(span.Start, to + 1) - 1];
        Commit();
    }

    public void ClearPeriod()
    {
        if (U.Project is not null) U.Range.Remove(U.Project);
        Commit();
    }

    /// <summary>New work happens now: a period that ends before today stretches to today, so the new work isn't greyed out.</summary>
    private void StretchPeriodToNow()
    {
        if (U.Project is not null && U.Range.TryGetValue(U.Project, out var r) && r.Length == 2 && r[1] is { } end && end < Now)
            r[1] = null;
    }

    // ---------- diff ----------

    /// <summary>How many lines a change adds and removes, by the same line diff (DiffPlex) the Changes blade draws.</summary>
    public static (int Added, int Removed) LineStat(string? before, string? after)
    {
        if (IsBinary(before) || IsBinary(after)) return (0, 0);
        if (string.IsNullOrEmpty(before)) return (LineCount(after), 0);
        if (string.IsNullOrEmpty(after)) return (0, LineCount(before));
        var result = DiffPlex.Differ.Instance.CreateLineDiffs(before, after, ignoreWhitespace: false);
        return (result.DiffBlocks.Sum(d => d.InsertCountB), result.DiffBlocks.Sum(d => d.DeleteCountA));
    }

    private static int LineCount(string? text) => string.IsNullOrEmpty(text) ? 0 : text.TrimEnd('\n').Split('\n').Length;

    /// <summary>Whether a file's text, as ChangeGraph keeps it, stands for a binary file (an image, a font).</summary>
    public static bool IsBinary(string? text) => Solution.IsBinary(text);

    /// <summary>
    /// What a change did to a binary file, in place of a line diff: "binary, 12 KB" when it was added, "binary, 12 KB →
    /// 14 KB" when it was replaced, "binary, was 12 KB" when it was deleted. Null for a text file.
    /// </summary>
    /// <param name="path">The file, whose size is read from the folder when it isn't recorded yet.</param>
    public string? BinaryNote(string? before, string? after, string path)
    {
        if (!IsBinary(before) && !IsBinary(after)) return null;
        var s = Sol(U.Project);
        var folder = Task(U.Task) is { } its ? PendingIn(its, path)?.Folder ?? s : s;
        string Size(string t) => !IsBinary(t) ? SizeText(System.Text.Encoding.UTF8.GetByteCount(t)) : Safely(() => s?.BinarySize(t, path, folder!), null) is { } n ? SizeText(n) : "size unknown";
        if (string.IsNullOrEmpty(before)) return $"binary, {Size(after!)}";
        if (string.IsNullOrEmpty(after)) return $"binary, was {Size(before)}";
        return before == after ? $"binary, {Size(after)}, the same" : $"binary, {Size(before)} → {Size(after)}";
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}

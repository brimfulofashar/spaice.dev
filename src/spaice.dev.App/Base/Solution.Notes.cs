using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>What spaice has on a task, for ChangeGraph to keep.</summary>
/// <param name="Key">The task's id in spaice.</param>
/// <param name="Id">Its id in ChangeGraph, once it has one.</param>
/// <param name="Title">What it is called where others can read it.</param>
/// <param name="Renamed">Whether it was renamed here since ChangeGraph last had its title.</param>
/// <param name="Judged">Whether it was rejected or taken up again here since ChangeGraph was told; Rejected says which.</param>
/// <param name="By">The agent that works on it, with its model when one was chosen.</param>
/// <param name="ChatName">What ChangeGraph calls its chat, once that is kept.</param>
/// <param name="Chat">What was said so far; null when that isn't spaice's to keep.</param>
public sealed record TaskNotes(string Key, string? Id, string Title, bool Renamed, bool Judged, bool Rejected, string Feature, string Agent, string By, List<WorkNotes> Work, string? ChatName, string? Chat);

/// <param name="Time">When it was recorded.</param>
/// <param name="Reply">The agent's final reply: what the recording does for the task.</param>
/// <param name="About">What the files it created or changed are for, by path.</param>
public sealed record WorkNotes(string Group, long Time, string? Reply, IReadOnlyDictionary<string, string> About);

/// <summary>A task as ChangeGraph has it now.</summary>
public sealed record KeptTask(string Key, string Id, string Title, bool Rejected, string? ChatName);

/// <param name="Mine">Whether it was kept under the name this computer records with.</param>
/// <param name="Shared">Whether it goes to GitHub with the next push, or is there.</param>
public sealed record Talk(string Id, string Task, string Name, bool Mine, bool Shared);

/// <summary>Everything ChangeGraph has been told about tasks: their names, what each recording does for one, and chats.</summary>
public sealed record ToldNotes(Dictionary<string, Note> Tasks, Dictionary<string, Note> Descriptions, List<Talk> Talks);

/// <summary>
/// Tasks, the agent's replies, what files are for, and chats, as ChangeGraph keeps them beside the changes (.git/cg).
/// Replies and descriptions go along with every push, and so do tasks that recorded something or were rejected. All others,
/// questions among them, stay on this computer, as a chat does until the user shares it.
/// </summary>
public sealed partial class Solution
{
    /// <summary>The longest text ChangeGraph takes for a reply or a file's purpose.</summary>
    private const int MostText = 64 << 10;

    private static string? Fitting(string? text) => text?.Trim() is { Length: > 0 } t ? t.Length <= MostText ? t : t[..(MostText - 1)] + "…" : null;

    /// <summary>A task's title as ChangeGraph takes it.</summary>
    public static string TitleOf(string title) => title.Trim() is var t && t.Length <= 1000 ? t : t[..1000].TrimEnd();

    /// <summary>What was said about tasks and recordings, here and by others: the last word about each.</summary>
    public ToldNotes Notes()
        => Cached("notes", r =>
        {
            var shared = r.Store.GetNotes().Shared.ToHashSet(StringComparer.Ordinal);
            var talks = new Dictionary<(string, string), Talk>();
            foreach (var n in r.AllNotes().Where(n => n.Kind == NoteKind.Conversation))
                talks[(n.Task!, n.Title)] = new Talk(n.Id, n.Task!, n.Title, n.Author == r.DefaultAuthor, shared.Contains(n.Id));
            return new ToldNotes(r.Tasks(), r.Descriptions(), talks.Values.ToList());
        });

    public string TextOf(Talk talk) => Cached("talk:" + talk.Id, r => r.TaskRead(talk.Id).Text);

    /// <summary>Lets a chat go to GitHub with the next push. That can't be taken back once it has.</summary>
    public void Share(Talk talk) => Change(r => { r.TaskShare(talk.Id); });

    /// <summary>
    /// Records the folder's edits for a task, with the agent's reply as what they do for it; null when there are none. When
    /// ChangeGraph can't keep the task, the edits are recorded all the same, and <see cref="Keep"/> says why. The folder is
    /// checked once, for the edits and for recording them, and only the edited files are read again.
    /// </summary>
    public Recorded? Record(TaskNotes task, string? reply)
        => Change(r => r.Together("record", () =>
        {
            var files = r.DirtyFiles().Count;
            if (files == 0) return null;
            if (r.Head != task.Feature) throw new CgException($"The folder holds /{r.Head}, not this task's /{task.Feature}, so its edits can't be recorded here.");
            string? id = null;
            try { id = Named(r, task); }
            catch (CgException) { /* only the notes */ }
            var result = r.Record(task.Title, about: Fitting(reply), task: id, by: task.By);
            Finish(r, id);
            return new Recorded(files, result, id);
        }));

    /// <summary>What a recording made of the edits in some files, and the task's id in ChangeGraph.</summary>
    public sealed record Recorded(int Files, Repository.RecordResult Result, string? Id)
    {
        /// <summary>The files where the work clashes with other work recorded meanwhile: nothing was recorded then.</summary>
        public List<string> Clashing { get; init; } = [];
    }

    /// <summary>What is recorded in the task's feature from now on isn't for the task any more.</summary>
    private static void Finish(Repository r, string? id)
    {
        if (id is not null && r.CurrentTask == id) r.TaskStart(null);
    }

    /// <summary>
    /// Tells ChangeGraph what it doesn't have yet about these tasks: their names, what their recordings do, what files are
    /// for, and what was said. What it has already isn't said again, so this can be done at any time.
    /// </summary>
    /// <param name="start">Whether work on them starts now: what is recorded in the folder's feature is for the task, also with cg.</param>
    public List<KeptTask> Keep(IReadOnlyList<TaskNotes> tasks, bool start = false)
        => Change(r =>
        {
            var said = r.Descriptions();
            var kept = new List<KeptTask>();
            foreach (var t in tasks)
            {
                var id = Named(r, t);
                if (t.Judged) r.TaskReject(id, t.Rejected ? t.Feature : null, null);
                if (start && r.Store.HasHead && r.Head == t.Feature && r.CurrentTask != id) r.TaskStart(id);
                foreach (var w in t.Work)
                {
                    var was = said.GetValueOrDefault(w.Group);
                    if (was?.Task is null && Group(w.Group).Count > 0) r.Describe(w.Group, was is null ? Fitting(w.Reply) : null, id, t.By, null);
                }
                var name = t.ChatName;
                if (t.Chat is { } chat)
                {
                    name ??= $"{t.Agent} in /{t.Feature}, {r.DefaultAuthor}";
                    var last = r.AllNotes().LastOrDefault(n => n.Kind == NoteKind.Conversation && n.Task == id && n.Title == name);
                    if (last?.Body != Hashing.Sha256(chat)) r.TaskSay(id, name, chat, t.By, share: false, null);
                }
                var now = r.Tasks()[id];
                kept.Add(new KeptTask(t.Key, id, now.Title, now.RejectedIn is not null, name));
            }
            // Only the latest word on each file, unless something was said about it since.
            foreach (var x in tasks.SelectMany(t => t.Work.SelectMany(w => w.About.Select(a => (t.Feature, Path: a.Key, w.Time, Text: a.Value, t.By)))).GroupBy(x => (x.Feature, x.Path)).Select(g => g.MaxBy(x => x.Time)))
            {
                if (!HasFeature(x.Feature) || Fitting(x.Text) is not { } text || !FilesOf(x.Feature).Contains(x.Path)) continue;
                if (PurposeOf(x.Path, SetOf(x.Feature)) is { } there && there.Time.ToUnixTimeMilliseconds() >= x.Time) continue;
                r.SetPurpose(x.Path, text, x.By, null, x.Feature);
            }
            return kept;
        });

    /// <summary>The ids of tasks made here, by spaice's own: who asks next may not have heard of one yet.</summary>
    private readonly Dictionary<string, string> _made = new(StringComparer.Ordinal);

    /// <summary>The task's id in ChangeGraph: made when it has none there, and renamed when it was renamed here.</summary>
    private string Named(Repository r, TaskNotes t)
    {
        var tasks = r.Tasks();
        if ((t.Id ?? _made.GetValueOrDefault(t.Key)) is { } id && tasks.TryGetValue(id, out var was))
        {
            if (t.Renamed && was.Title != t.Title) r.TaskEdit(id, t.Title, null, null, null);
            r.TaskHold(id);   // one that ChangeGraph had before it could hold any back
            return id;
        }
        // A new task takes over the folder's feature, which may be another one, or be busy with another task.
        var current = r.CurrentTask;
        var made = _made[t.Key] = r.TaskNew(t.Title, null, null, null, hold: true).Id;
        if (r.Store.HasHead && r.CurrentTask != current) r.TaskStart(current is not null && tasks.ContainsKey(current) ? current : null);
        return made;
    }

    /// <summary>
    /// What a file was last said to be for, among a set of changes: a purpose counts from the version of the file it was
    /// said of, so an earlier version keeps the one it had. Null when nothing was said.
    /// </summary>
    public (string Text, DateTimeOffset Time)? PurposeOf(string path, HashSet<string> set)
        => Purposes().GetValueOrDefault(path)?.Where(x => x.Needs.IsSubsetOf(set)).Select(x => ((string, DateTimeOffset)?)(x.Text, x.Time)).LastOrDefault();

    /// <summary>The files something was said about, at any time.</summary>
    public IReadOnlyCollection<string> DescribedFiles() => Purposes().Keys;

    private sealed record Purpose(string Text, DateTimeOffset Time, HashSet<string> Needs);

    /// <summary>Everything said about what files are for, by path, oldest first, each with the changes the file had then.</summary>
    private Dictionary<string, List<Purpose>> Purposes()
        => Cached("purposes", r =>
        {
            var output = new Dictionary<string, List<Purpose>>(StringComparer.Ordinal);
            var notes = r.AllNotes().Where(n => n is { Kind: NoteKind.Purpose, Commit: not null }).ToList();
            if (notes.Count == 0) return output;
            var paths = UnitPaths();
            var releases = r.Store.AllReleases().ToDictionary(x => x.Name, x => x.ChangeSet, StringComparer.Ordinal);
            var sets = notes.Select(n => n.Commit!).Distinct().ToDictionary(c => c, c => ChangesAt(r, c, releases), StringComparer.Ordinal);
            foreach (var n in notes)
            {
                if (sets[n.Commit!] is not { } had) continue;   // of work that isn't here
                var path = paths.GetValueOrDefault(n.Unit!) ?? n.Title;
                if (!output.TryGetValue(path, out var list)) output[path] = list = [];
                list.Add(new Purpose(n.Text, n.Time, ChangesOfFile(path).Select(c => c.Id).Where(had.Contains).ToHashSet(StringComparer.Ordinal)));
            }
            return output;
        });

    /// <summary>Every change a commit has, or null when ChangeGraph doesn't know that commit here.</summary>
    private static HashSet<string>? ChangesAt(Repository r, string commit, Dictionary<string, List<string>> releases)
    {
        var way = new Stack<KnownCommit>();
        for (string? at = commit; at is not null; at = way.Peek().From)
        {
            if (r.Store.GetCommit(at) is not { } known) return null;
            way.Push(known);
        }
        List<string>? under = [];
        if (way.Last().Base is { Length: > 0 } release && !releases.TryGetValue(release, out under)) return null;
        var own = new HashSet<string>(StringComparer.Ordinal);
        while (way.TryPop(out var known))
        {
            own.ExceptWith(known.Removed);
            own.UnionWith(known.Added);
        }
        own.UnionWith(under);
        return own;
    }
}

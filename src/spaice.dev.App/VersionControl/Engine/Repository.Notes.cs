using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <param name="About">What was said about it, if anything.</param>
/// <param name="Feature">The feature that has it; null when none has any more.</param>
/// <param name="Files">The files it is about, as they are called there now; one that is gone has the name it had.</param>
public sealed record TaskWork(string Group, string Intent, string Author, DateTimeOffset Time, Note? About, string? Feature, IReadOnlyList<string> Files);

/// <param name="Shared">Whether others get it with a push, or have it.</param>
public sealed record TaskTalk(Note Note, bool Shared);

public sealed record TaskReport(string Id, Note Task, IReadOnlyList<TaskWork> Work, IReadOnlyList<TaskTalk> Talks, IReadOnlyList<string> CurrentIn);

/// <param name="Since">How many recordings have changed the file since it was written.</param>
public sealed record FilePurpose(string Path, Note? Purpose, int Since);

/// <summary>
/// Why code is as it is: the task it was written for, what was said with a language model on the way, what a change does for
/// the task, and what a file is for. No commit says it and cg makes none of it up: whoever writes the code, a person or a
/// model, hands it over. Like decisions these are named by what they say and never edited; what was said last counts.
/// </summary>
public sealed partial class Repository
{
    private const int MostText = 64 << 10, MostTalk = 32 << 20;

    private static char LetterOf(NoteKind kind) => kind switch { NoteKind.Task => 't', NoteKind.Conversation => 'k', NoteKind.Description => 'e', _ => 'p' };

    private static string NameOf(Note n)
    {
        var bare = Json.Unpack<Note>(Json.Pack(n));
        bare.Id = "";
        return Ids.Of(LetterOf(n.Kind), System.Text.Encoding.UTF8.GetString(Json.Pack(bare)));
    }

    /// <summary>Whether something that came from elsewhere is a note, named by what it says.</summary>
    private static bool IsWhole(Note? n)
        => n is { Author: not null, Title.Length: <= 1000, Text.Length: <= MostText, RejectedIn: null or { Length: > 0 and <= 1000 } } && Enum.IsDefined(n.Kind) && IsId(n.Id)
           && (n.Task == null || IsId(n.Task)) && (n.Edits == null || IsId(n.Edits)) && n.Kind switch
           {
               NoteKind.Task => n.Title.Length > 0,
               NoteKind.Conversation => n.Task != null && n.Title.Length > 0 && n.Body is { Length: 64 } b && b.All(char.IsAsciiHexDigitLower),
               NoteKind.Description => IsId(n.Group),
               _ => IsId(n.Unit) && n.Text.Length > 0,
           } && (n.Commit == null || n.Commit.Length == 40 && n.Commit.All(char.IsAsciiHexDigitLower)) && NameOf(n) == n.Id;

    /// <summary>Every note, oldest first.</summary>
    public List<Note> AllNotes() => Store.GetNotes().Known.Select(Store.GetNote).OfType<Note>().OrderBy(n => n.Time).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();

    /// <summary>What counts among them: the last word about each thing.</summary>
    private static Dictionary<string, Note> Last(IEnumerable<Note> notes, NoteKind kind, Func<Note, string> about)
    {
        var last = new Dictionary<string, Note>(StringComparer.Ordinal);
        foreach (var n in notes.Where(n => n.Kind == kind)) last[about(n)] = n;
        return last;
    }

    private static Dictionary<string, Note> TasksIn(IEnumerable<Note> notes) => Last(notes, NoteKind.Task, n => n.Edits ?? n.Id);

    /// <summary>What was said about recordings, by their groups.</summary>
    public Dictionary<string, Note> Descriptions() => Last(AllNotes(), NoteKind.Description, n => n.Group!);

    /// <summary>Tasks as they are called now, by their ids.</summary>
    public Dictionary<string, Note> Tasks() => TasksIn(AllNotes());

    /// <summary>A task by its id, the beginning of that, its link (an address, or the key of an issue) or its title.</summary>
    public string TaskCalled(string name)
    {
        var all = Tasks();
        if (name.Length == 0) throw new CgException("Say which task");
        var found = all.Where(t => t.Key == name || t.Value.Link == name || t.Value.Title == name).Select(t => t.Key).ToList();
        if (found.Count == 0) found = all.Keys.Where(k => k.StartsWith(name, StringComparison.Ordinal)).ToList();
        if (found.Count == 0) found = all.Where(t => t.Value.Title.Equals(name, StringComparison.OrdinalIgnoreCase) || t.Value.Link?.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase) == true || name.Equals(t.Value.Link, StringComparison.OrdinalIgnoreCase)).Select(t => t.Key).ToList();
        return found.Count == 1 ? found[0] : throw new CgException(found.Count == 0 ? $"There is no task '{name}': 'cg task list' shows them, 'cg task new <title>' makes one" : $"'{name}' is more than one task: {string.Join(", ", found.Take(5).Select(Ids.Short))}");
    }

    /// <summary>The task that recordings of the current feature are for.</summary>
    public string? CurrentTask => Store.HasHead && Store.HasFeature(Head) ? Store.GetFeature(Head).Task : null;

    // ---- writing them down --------------------------------------------------------------------------------

    private Note Finish(Note n, string? author)
    {
        (n.Author, n.Time) = (author ?? DefaultAuthor, NextNoteTime());
        if (n.Title.Length > 1000) throw new CgException("The title is too long: give the details with -m");
        if (n.Text.Length > MostText) throw new CgException($"The text is longer than {MostText / 1024} KB; 'cg task talk' takes long ones");
        n.Id = NameOf(n);
        return n;
    }

    /// <summary>Later than every one there is, so that the last word is the last.</summary>
    private DateTimeOffset NextNoteTime()
    {
        var now = DateTimeOffset.UtcNow;
        return AllNotes().Select(n => n.Time).DefaultIfEmpty().Max() is var last && last >= now && last < now.AddMinutes(10) ? last.AddTicks(1) : now;
    }

    /// <summary>Within a command.</summary>
    private Note Add(Note n, bool shared = false)
    {
        Store.SaveNote(n);
        var table = Store.GetNotes();
        if (!table.Known.Contains(n.Id)) table.Known.Add(n.Id);
        if (shared && !table.Shared.Contains(n.Id)) table.Shared.Add(n.Id);
        Store.SaveNotes(table);
        return n;
    }

    private void SetTask(string? task)
    {
        var f = Store.GetFeature(Head);
        if (f.Task == task) return;
        f.Task = task;
        Store.SaveFeature(f);
    }

    /// <summary>A task to do; recordings of the current feature are for it from now on.</summary>
    /// <param name="hold">Whether it stays here for now: see <see cref="TaskHold"/>.</param>
    public Note TaskNew(string title, string? details, string? link, string? author, bool hold = false) => Mutate("task new", title.Trim(), () =>
    {
        if (title.Trim().Length == 0) throw new CgException("Say what is to be done: cg task new <title>");
        if (link != null && Tasks().FirstOrDefault(t => t.Value.Link == link) is { Key: not null } there) throw new CgException($"{link} is task {Ids.Short(there.Key)} already (\"{there.Value.Title}\"): 'cg task start {Ids.Short(there.Key)}'");
        var n = Add(Finish(new Note { Kind = NoteKind.Task, Title = title.Trim(), Text = details?.Trim() ?? "", Link = link }, author));
        if (hold) Hold(n.Id);
        if (Store.HasHead) SetTask(n.Id);
        return n;
    });

    /// <summary>Keeps a task on this computer until there is something for others in it: see <see cref="NotesToShare"/>.</summary>
    public void TaskHold(string task)
    {
        var id = TaskCalled(task);
        if (!Store.GetNotes().Held.Contains(id)) Mutate("task hold", Tasks()[id].Title, () => { Hold(id); return 0; });
    }

    /// <summary>Within a command.</summary>
    private void Hold(string task)
    {
        var table = Store.GetNotes();
        if (table.Held.Contains(task)) return;
        table.Held.Add(task);
        Store.SaveNotes(table);
    }

    /// <summary>Says that a task was turned down in a feature with nothing recorded for it, or, with null, that it is to be done after all.</summary>
    public void TaskReject(string task, string? feature, string? author)
    {
        var id = TaskCalled(task);
        var was = Tasks()[id];
        if (was.RejectedIn != feature)
            Mutate(feature != null ? "task reject" : "task take up", was.Title, () => Add(Finish(new Note { Kind = NoteKind.Task, Edits = id, Title = was.Title, Text = was.Text, Link = was.Link, RejectedIn = feature }, author)));
    }

    public Note TaskEdit(string task, string? title, string? details, string? link, string? author)
    {
        var id = TaskCalled(task);
        var was = Tasks()[id];
        if (title == null && details == null && link == null) throw new CgException("Say what is to be different: --title, -m or --link");
        if (title?.Trim().Length == 0) throw new CgException("A task needs a title");
        return Mutate("task edit", title?.Trim() ?? was.Title, () => Add(Finish(new Note { Kind = NoteKind.Task, Edits = id, Title = title?.Trim() ?? was.Title, Text = details?.Trim() ?? was.Text, Link = link ?? was.Link, RejectedIn = was.RejectedIn }, author)));
    }

    /// <param name="task">Null: recordings are for no task from now on.</param>
    public string? TaskStart(string? task)
    {
        var id = task != null ? TaskCalled(task) : null;
        return Mutate(id != null ? "task start" : "task stop", id != null ? $"{Tasks()[id].Title} in /{Head}" : $"in /{Head}", () => { SetTask(id); return id; });
    }

    /// <summary>Keeps what was said with a language model about a task. The same name again: it has gone on, and the longer one counts.</summary>
    public Note TaskSay(string task, string name, string text, string? by, bool share, string? author)
    {
        var id = TaskCalled(task);
        if (text.Trim().Length == 0) throw new CgException("There is nothing in it");
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MostTalk) throw new CgException($"It is larger than {MostTalk >> 20} MB");
        return Mutate("task talk", $"{name}, about {Tasks()[id].Title}", () =>
        {
            var body = Store.Objects.Put(text);
            if (AllNotes().LastOrDefault(n => n.Kind == NoteKind.Conversation && n.Task == id && n.Title == name) is { } same && same.Body == body) return share ? Add(same, true) : same;
            return Add(Finish(new Note { Kind = NoteKind.Conversation, Task = id, Title = name, Body = body, Size = System.Text.Encoding.UTF8.GetByteCount(text), By = by }, author), share);
        });
    }

    private Note TalkCalled(string id)
        => AllNotes().Where(n => n.Kind == NoteKind.Conversation && n.Id.StartsWith(id, StringComparison.Ordinal)).ToList() is { } found && id.Length > 0 && found.Count == 1 ? found[0]
            : throw new CgException($"There is no conversation '{id}': 'cg task show <task>' lists them");

    public (Note Note, string Text) TaskRead(string conversation) => TalkCalled(conversation) is var n ? (n, Store.Objects.Get(n.Body!)) : default;

    /// <summary>Lets a conversation go along with the next push. What others have got cannot be taken back.</summary>
    public Note TaskShare(string conversation)
    {
        var n = TalkCalled(conversation);
        return Mutate("task share", n.Title, () => Add(n, true));
    }

    /// <summary>Says what a recording does for its task. What is not given stays as it was said before.</summary>
    /// <param name="recording">A recording, or a change of it.</param>
    public Note Describe(string recording, string? text, string? task, string? by, string? author)
    {
        var group = Store.GetChange(Store.ResolveChanges(recording)[0]).Group;
        var id = task != null ? TaskCalled(task) : null;
        if (text == null && id == null) throw new CgException("Say what it does (-m) or which task it is for (--task)");
        return Mutate("describe", Ids.Short(group), () => Describing(group, text, id, by, author));
    }

    private Note Describing(string group, string? text, string? task, string? by, string? author)
    {
        var was = Descriptions().GetValueOrDefault(group);
        return Add(Finish(new Note { Kind = NoteKind.Description, Group = group, Text = text?.Trim() ?? was?.Text ?? "", Task = task ?? was?.Task, By = text != null ? by : was?.By }, author));
    }

    /// <summary>Says what a file is for. It stays with the file when that is renamed.</summary>
    /// <param name="feature">The feature it is in; the current one if none is named.</param>
    public Note SetPurpose(string path, string text, string? by, string? author, string? feature = null)
    {
        if (text.Trim().Length == 0) throw new CgException("Say what the file is for");
        feature ??= Head;
        var (unit, name) = FileCalled(path, feature);
        return Mutate("purpose", name, () => Add(Finish(new Note { Kind = NoteKind.Purpose, Unit = unit, Commit = Store.GetFeature(feature).Tip, Title = name, Text = text.Trim(), By = by }, author)));
    }

    private (string Unit, string Path) FileCalled(string path, string feature)
    {
        var name = path.Replace('\\', '/');
        if (name.StartsWith("./", StringComparison.Ordinal)) name = name[2..];
        var files = SnapshotAt(Store.GetFeature(feature).Tip!).Files;
        if (files.TryGetValue(name, out var unit)) return (unit, name);
        var found = files.Where(f => f.Key.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase) || f.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count == 1 ? (found[0].Value, found[0].Key) : throw new CgException(found.Count == 0 ? $"/{feature} has no file '{path}'; a new one has to be recorded first" : $"'{path}' is more than one file: {string.Join(", ", found.Take(5).Select(f => f.Key))}");
    }

    // ---- reading them -------------------------------------------------------------------------------------

    public TaskReport TaskOf(string task)
    {
        var id = TaskCalled(task);
        var notes = AllNotes();
        var shared = Store.GetNotes().Shared.ToHashSet();
        var groups = Last(notes, NoteKind.Description, n => n.Group!).Where(d => d.Value.Task == id).ToDictionary();
        var work = new List<TaskWork>();
        var snaps = new Dictionary<string, Snapshot>(StringComparer.Ordinal);
        if (groups.Count > 0)
            foreach (var g in Store.AllChangeIds().Select(Store.GetChange).Where(c => groups.ContainsKey(c.Group)).GroupBy(c => c.Group).OrderBy(g => g.Min(c => c.Time)))
            {
                var first = g.First();
                var feature = g.Select(c => OwnerOf(c.Id)).FirstOrDefault(o => o != null);
                var files = new SortedSet<string>(StringComparer.Ordinal);
                if (feature != null)
                {
                    if (!snaps.TryGetValue(feature, out var snap)) snaps[feature] = snap = SnapshotAt(Store.GetFeature(feature).Tip!);
                    var paths = snap.Files.ToDictionary(f => f.Value, f => f.Key, StringComparer.Ordinal);
                    foreach (var u in g.SelectMany(c => c.Touches))
                    {
                        var at = snap.Units.GetValueOrDefault(snap.Resolve(u));
                        while (at?.Parent != null && at.Kind != "file") at = snap.Units.GetValueOrDefault(snap.Resolve(at.Parent));
                        if (at != null && paths.TryGetValue(at.Id, out var path)) files.Add(path);
                    }
                }
                foreach (var op in g.SelectMany(c => c.Ops).Where(o => o.Path != null && files.Count == 0)) files.Add(op.Path!);
                work.Add(new TaskWork(g.Key, first.Intent.Split('\n')[0], first.Author, first.Time, groups[g.Key], feature, files.ToList()));
            }
        var talks = Last(notes.Where(n => n.Task == id), NoteKind.Conversation, n => n.Title).Values.OrderBy(n => n.Time).Select(n => new TaskTalk(n, shared.Contains(n.Id))).ToList();
        return new TaskReport(id, TasksIn(notes)[id], work, talks, Store.AllFeatures().Where(f => f.Task == id).Select(f => f.Name).ToList());
    }

    /// <summary>What the files of the current feature are for.</summary>
    /// <param name="path">One of them; null for all.</param>
    public List<FilePurpose> Purposes(string? path = null)
    {
        var said = Last(AllNotes(), NoteKind.Purpose, n => n.Unit!);
        var snap = SnapshotAt(Store.GetFeature(Head).Tip!);
        var wanted = path != null ? [FileCalled(path, Head)] : snap.Files.Select(f => (Unit: f.Value, Path: f.Key)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
        // A unit of two features may be the same file under two ids; the one it goes by here counts.
        var purposes = new Dictionary<string, Note>(StringComparer.Ordinal);
        foreach (var (unit, n) in said.OrderBy(s => s.Value.Time)) purposes[snap.Resolve(unit)] = n;
        var recorded = purposes.Count == 0 ? [] : FullSet(Store.GetFeature(Head)).Where(Store.HasChange).Select(Store.GetChange).ToList();
        if (purposes.Count > 0) FollowRenames(purposes, recorded);
        return wanted.Select(f =>
        {
            if (purposes.GetValueOrDefault(f.Unit) is not { } n) return new FilePurpose(f.Path, null, 0);
            // What was recorded since; by the clock only when that commit is not known here.
            var then = n.Commit != null && Store.KnowsCommit(n.Commit) ? Whole(StandsFor(n.Commit)) : null;
            var inside = snap.SelfAndDescendants(f.Unit).Select(u => u.Id).ToHashSet(StringComparer.Ordinal);
            return new FilePurpose(f.Path, n, recorded.Where(c => (then != null ? !then.Contains(c.Id) : c.Time > n.Time) && c.Touches.Any(u => inside.Contains(u) || inside.Contains(snap.Resolve(u)))).Select(c => c.Group).Distinct().Count());
        }).ToList();
    }

    /// <summary>
    /// A file that was renamed is recorded as one that went and one that came. It is the same one when that was in one
    /// recording and it has the same name in another folder, or at least half of the same things in it.
    /// </summary>
    private static void FollowRenames(Dictionary<string, Note> purposes, List<Change> recorded)
    {
        var added = recorded.SelectMany(c => c.Ops.Select(o => (c.Group, c.Time, Op: o))).Where(x => x.Op.Kind is OpKind.FileAdd or OpKind.UnitAdd).ToList();
        var made = added.GroupBy(x => x.Op.Unit).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var gone = recorded.SelectMany(c => c.Ops.Where(o => o.Kind == OpKind.FileRemove && made.ContainsKey(o.Unit)).Select(o => (c.Group, o.Unit))).ToLookup(x => x.Group, x => x.Unit);
        if (gone.Count == 0) return;
        var inside = added.Where(x => x.Op.Kind == OpKind.UnitAdd).GroupBy(x => { var u = x.Op; while (u.Parent != null && made.TryGetValue(u.Parent, out var up)) u = up.Op; return u.Unit; })
            .ToDictionary(g => g.Key, g => g.Select(x => x.Op.UnitKind + " " + x.Op.Name).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        static string Name(string? path) => path?[(path.LastIndexOf('/') + 1)..] ?? "";
        // The oldest first: one may have been renamed several times.
        foreach (var (group, _, file) in added.Where(x => x.Op.Kind == OpKind.FileAdd).OrderBy(x => x.Time).ToList())
        {
            if (purposes.ContainsKey(file.Unit)) continue;
            var was = gone[group].Where(purposes.ContainsKey).Select(u =>
            {
                var (a, b) = (inside.GetValueOrDefault(u) ?? [], inside.GetValueOrDefault(file.Unit) ?? []);
                return (Unit: u, Same: (Name(made[u].Op.Path) == Name(file.Path) ? 1.0 : 0) + (a.Count + b.Count == 0 ? 0 : (double)a.Intersect(b).Count() / Math.Max(a.Count, b.Count)));
            }).OrderByDescending(x => x.Same).FirstOrDefault();
            if (was.Same >= 0.5) purposes[file.Unit] = purposes[was.Unit];
        }
    }

    // ---- between computers --------------------------------------------------------------------------------

    /// <summary>
    /// The ids of what others may have: all but conversations that nobody has shared, tasks that are held here
    /// (<see cref="NoteTable.Held"/>), and what a task was called before. The last word on a task says all there is to it.
    /// </summary>
    public List<string> NotesToShare()
    {
        var table = Store.GetNotes();
        var (shared, held) = (table.Shared.ToHashSet(StringComparer.Ordinal), table.Held.ToHashSet(StringComparer.Ordinal));
        var notes = AllNotes();
        var tasks = TasksIn(notes);
        held.ExceptWith(notes.Where(n => n.Kind == NoteKind.Description || n.Kind == NoteKind.Conversation && shared.Contains(n.Id)).Select(n => n.Task).OfType<string>());
        held.ExceptWith(tasks.Where(t => t.Value.RejectedIn != null).Select(t => t.Key));
        return notes.Where(n => n.Kind switch
        {
            NoteKind.Conversation => shared.Contains(n.Id),
            NoteKind.Task => tasks[n.Edits ?? n.Id] == n && !held.Contains(n.Edits ?? n.Id),
            _ => true,
        }).Select(n => n.Id).ToList();
    }

    /// <summary>What others may have and don't yet, as it travels.</summary>
    public List<(string Id, byte[] Note)> NotesToSend(Func<string, bool> isThere) => NotesToShare().Where(id => !isThere(id)).Select(id => (id, Packed(Store.GetNote(id)!))).ToList();

    private byte[] Packed(Note n) => Json.Pack(new NoteParcel { Note = n, Text = n.Body != null ? Store.Objects.Get(n.Body) : null });

    public HashSet<string> KnownNotes() => Store.GetNotes().Known.ToHashSet(StringComparer.Ordinal);

    /// <summary>A note that was asked for, with the text of a conversation. Nothing that is not to be shared is given away.</summary>
    public byte[]? NoteToSend(string id)
    {
        var table = Store.GetNotes();
        if (!table.Known.Contains(id) || Store.GetNote(id) is not { } n) return null;
        return n.Kind switch
        {
            NoteKind.Conversation => table.Shared.Contains(id),
            // What nobody holds back needs no closer look.
            NoteKind.Task => !table.Held.Contains(n.Edits ?? n.Id) || NotesToShare().Contains(id),
            _ => true,
        } ? Packed(n) : null;
    }

    /// <summary>A note that came from elsewhere, if that is what it is.</summary>
    public static NoteParcel? ReadNote(byte[]? json)
        => Unpacked<NoteParcel>(json) is { } p && IsWhole(p.Note) && (p.Note!.Body == null ? p.Text == null : p.Text != null && Hashing.Sha256(p.Text) == p.Note.Body) ? p : null;

    /// <summary>Takes note of what others have said.</summary>
    /// <returns>What is new, for people.</returns>
    public List<string> LearnNotes(IEnumerable<NoteParcel> parcels)
    {
        var known = KnownNotes();
        var fresh = parcels.Where(p => known.Add(p.Note!.Id)).ToList();
        if (fresh.Count == 0) return [];
        var news = new List<string>();
        return Mutate("sync", () => string.Join("; ", news), () =>
        {
            var table = Store.GetNotes();
            foreach (var p in fresh)
            {
                if (p.Text != null) Store.Objects.Put(p.Text);
                Store.SaveNote(p.Note!);
                table.Known.Add(p.Note!.Id);
                if (p.Note.Kind == NoteKind.Conversation) table.Shared.Add(p.Note.Id);
            }
            Store.SaveNotes(table);
            foreach (var g in fresh.GroupBy(p => p.Note!.Kind).OrderBy(g => g.Key))
                news.Add(g.Key switch
                {
                    NoteKind.Task => $"{g.Count()} task(s): {string.Join(", ", g.Take(3).Select(p => p.Note!.Title))}{(g.Count() > 3 ? ", ..." : "")}",
                    NoteKind.Conversation => $"{g.Count()} conversation(s)",
                    NoteKind.Description => $"{g.Count()} description(s) of recordings",
                    _ => $"{g.Count()} purpose(s) of files",
                });
            return news;
        });
    }
}

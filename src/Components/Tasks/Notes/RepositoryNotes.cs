using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>What is kept of tasks in the project's repository, so that they are there on another computer; and what was recorded elsewhere, which becomes tasks here.</summary>
[Part]
public sealed class RepositoryNotes(AppData data, Activity activity, Solutions solutions, TaskBook book, Workers workers, Hooks hooks) : IFollowsProjects
{
    /// <summary>
    /// Recordings in the repository that no task here made (recorded with the cg command line, or on another computer and
    /// pulled) become done tasks in the feature they were recorded in, so their files show in Changes and History like
    /// any other. Those that ChangeGraph has a task for go together in one, with its name, the replies and, when it was
    /// shared or kept here, the chat. Each is adopted once: a task deleted afterwards doesn't come back. The original files
    /// that started the repository are not adopted (History shows them as "the original file"), nor what a release put
    /// together, nor what is on main, unless the project works there. Returns whether anything changed.
    /// </summary>
    public bool Opened(Project p, Solution s)
    {
        bool Takes(string feature) => !s.IsTrunk(feature) || !Ways.Of(p).HasFeatures;
        var owned = data.D.Tasks.Where(t => t.Project == p.Id).SelectMany(t => t.Recordings).Select(r => r.Group).ToHashSet(StringComparer.Ordinal);
        owned.UnionWith(p.Adopted);
        var features = s.Features();
        var names = features.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        var told = s.Notes();
        var added = false;
        foreach (var g in s.AllChanges().Values.Where(c => !c.Origin.StartsWith('(') && c.Group.Length > 0).GroupBy(c => c.Group)
                     .OrderBy(g => g.Min(c => c.Time)))
        {
            if (owned.Contains(g.Key)) continue;
            var changes = g.OrderBy(c => c.Time).ToList();
            var first = changes[0];
            // The feature it was recorded in or, if that's gone, one that has it now; none: it's only in a release.
            var feature = names.Contains(first.Origin) ? first.Origin
                : features.FirstOrDefault(f => changes.Any(c => f.Changes.Contains(c.Id)))?.Name;
            if (feature is null || !Takes(feature)) continue;
            var time = first.Time.ToUnixTimeMilliseconds();
            var files = changes.SelectMany(s.PathsOf).Distinct().ToList();
            var said = told.Descriptions.GetValueOrDefault(g.Key);
            var task = said?.Task is { } id ? told.Tasks.GetValueOrDefault(id) : null;
            var chat = task is null ? [] : ChatOf(s, told, said!.Task!, feature).Messages;
            var recording = new Recording { Group = g.Key, Time = time, Reply = said?.Text is { Length: > 0 } reply ? reply : null, Pushed = p.Remote is not null && s.IsThere(feature, changes) };
            var note = new Message
            {
                Who = "note", Time = time,
                Text = RecordedNote + $"{(task is null ? "outside this app" : "for this task")}{(first.Author is { Length: > 0 } a ? " by " + a : "")}, into /{first.Origin}: " +
                       $"{Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")})."
                       // The chat has the reply already, where there is one.
                       + (recording.Reply is { } what && chat.Count == 0 ? $"\n\n{what}{(said!.By is { } by ? $"\n({by})" : "")}" : ""),
            };
            var node = Tree.NodeId(p.Id, feature);
            if (data.D.Tasks.Find(t => task is not null && t.Cg == said!.Task && t.Node == node) is { } same)
            {
                // With edits kept here it stays rejected: as a done task it would no longer show them.
                if (same is { Rejected: true, Kept: null }) same.DoneElsewhere();
                same.Recordings.Add(recording);
                same.Messages.Add(note);
                same.Reply = recording.Reply ?? same.Reply;
            }
            else
                data.D.Tasks.Add(new WorkTask
                {
                    Id = NewId("t-"),
                    Node = node,
                    Title = task?.Title ?? (first.Intent is { Length: > 0 } intent ? intent : first.Summary),
                    Time = time,
                    Done = true,
                    Works = s.IsTrunk(feature),
                    Reply = recording.Reply,
                    Cg = task is null ? null : said!.Task,
                    CgTitle = task?.Title,
                    Recordings = [recording],
                    Messages = [note],
                });
            p.Adopted.Add(g.Key);
            added = true;
        }
        added |= Log(p, s, told, names.Where(Takes).ToHashSet(StringComparer.Ordinal));
        return Learn(p, s) || added;
    }

    /// <summary>
    /// Rejected tasks that aren't here become rejected tasks: they are a log of what was tried and turned down. One that
    /// was only known from there and has been taken up again goes from the list; what is recorded for it brings it back.
    /// </summary>
    private bool Log(Project p, Solution s, ToldNotes told, HashSet<string> features)
    {
        var known = data.D.Tasks.Where(t => t.Project == p.Id).Select(t => t.Cg).OfType<string>().Union(p.Adopted).ToHashSet(StringComparer.Ordinal);
        var news = told.Tasks.Where(x => x.Value.RejectedIn is { } feature && features.Contains(feature) && !known.Contains(x.Key)).ToList();
        foreach (var (id, note) in news)
        {
            var time = note.Time.ToUnixTimeMilliseconds();
            data.D.Tasks.Add(new WorkTask
            {
                Id = NewId("t-"), Node = Tree.NodeId(p.Id, note.RejectedIn!), Title = note.Title, Time = time, Done = true, Rejected = true, Works = s.IsTrunk(note.RejectedIn!), Cg = id, CgTitle = note.Title,
                Messages = [new Message { Who = "note", Time = time, Text = $"Rejected{(note.Author is { Length: > 0 } a ? " by " + a : "")}. Nothing of it was recorded." }],
            });
        }
        var back = data.D.Tasks.RemoveAll(t => t.Project == p.Id && t is { LeftNothing: true, Untold: false, Session: null, Kept: null, Cg: { } id } && t.Messages.All(m => m.Who == "note")
                                               && told.Tasks.TryGetValue(id, out var note) && note.RejectedIn is null);
        if (back > 0 && data.U.Task is { } open && !data.D.Tasks.Exists(t => t.Id == open)) (data.U.Task, data.U.File, data.U.Version, data.U.Compare) = (null, null, null, null);
        return news.Count + back > 0;
    }

    /// <summary>The note a recording leaves in its task begins with this. Of a task's notes it is the one its feature's chat shows.</summary>
    public const string RecordedNote = "Recorded ";
    /// <summary>One at a time, so that a task isn't told twice.</summary>
    private readonly SemaphoreSlim _keep = new(1, 1);

    /// <summary>What ChangeGraph is to keep of a task; null when there is nothing yet, or it isn't spaice's to tell.</summary>
    public TaskNotes? NotesOf(WorkTask t, bool start = false)
    {
        if (solutions.Proj(t.Project) is not { } p || hooks.Asks(t) is not null || activity.IsPlanning(t.Id)) return null;
        // What was recorded outside the app and adopted is as ChangeGraph has it.
        var own = t.Recordings.Where(r => !p.Adopted.Contains(r.Group)).ToList();
        // One the user turned down is kept as a log, also when it was never begun; not those that only went with another.
        if (!start && t.Session is null && own.Count == 0 && t.Cg is null && t is not { Rejected: true, RejectedWith: null }) return null;
        var agent = workers.AgentOf(t);
        var by = AgentCatalog.Of(agent.Id).Name + ((Roles.SetupOf(p, t.Feature, agent).Model ?? t.Model) is { Length: > 0 } model ? $" ({model})" : "");
        var title = Solution.TitleOf(t.PublicName);
        return new TaskNotes(t.Id, t.Cg, title, t.Cg is not null && title != t.CgTitle, t.Untold, t.LeftNothing, t.Feature, agent.Name, by,
            own.Select(r => new WorkNotes(r.Group, r.Time, r.Reply, new Dictionary<string, string>(r.About))).ToList(), t.CgChat,
            start || t.Session is null ? null : Transcript.Write(title, agent.Name, t.Feature, t.Messages));
    }

    /// <summary>
    /// Tells ChangeGraph what it doesn't have yet about one task, or all of the project's, without holding up the screen.
    /// Returns what went wrong, if anything did: the work itself isn't affected, and the next time makes up for it.
    /// </summary>
    public async Task<string?> Keep(Project p, Solution s, WorkTask? only = null, bool start = false)
    {
        await _keep.WaitAsync();
        try
        {
            var notes = (only is not null ? [only] : data.D.Tasks.Where(t => t.Project == p.Id).ToList()).Select(t => NotesOf(t, start)).OfType<TaskNotes>().ToList();
            if (notes.Count == 0) return null;
            // What is recorded with cg in the solution folder is only for a task that works there.
            var kept = await Task.Run(() => s.Keep(notes, start && only is not { Own: true }));
            foreach (var k in kept)
                if (book.Task(k.Key) is { } t)
                {
                    // Renamed elsewhere, and not here.
                    if (t.CgTitle is not null && k.Title != t.CgTitle && Solution.TitleOf(t.PublicName) == t.CgTitle) t.Call(k.Title);
                    (t.Cg, t.CgTitle, t.CgChat) = (k.Id, k.Title, k.ChatName);
                    if (k.Rejected == t.LeftNothing) t.Untold = false;
                }
            data.Save();
            return null;
        }
        catch (Exception ex) when (IsTrouble(ex)) { return ex.Message; }
        finally { _keep.Release(); }
    }

    /// <summary>What ChangeGraph is being told now: done once everything asked for so far is.</summary>
    public Task Keeping { get; private set; } = Task.CompletedTask;

    /// <summary><see cref="Keep"/> for one task, saying in its chat when it didn't work. Nothing waits for it.</summary>
    public void KeepTask(Project p, Solution s, WorkTask t, bool start = false) => Keeping = Telling(p, s, t, start);

    private async Task Telling(Project p, Solution s, WorkTask t, bool start)
    {
        if (await Keep(p, s, t, start) is not { } why) return;
        t.Say("note", "ChangeGraph couldn't keep this task's name, replies and chat with the repository: " + why);
        data.Commit();
    }

    /// <summary>Renames a task, here and in ChangeGraph.</summary>
    public void RenameTask(WorkTask t, string title)
    {
        t.Call(title);
        if (t.Cg is not null && solutions.Proj(t.Project) is { } p && solutions.Sol(p.Id) is { } s) KeepTask(p, s, t);
    }

    /// <summary>
    /// Takes over what was said about the project's tasks elsewhere (with cg, or on another computer): names, what
    /// recordings do for them, and the chat of a task that has none here. Returns whether anything changed.
    /// </summary>
    public bool Learn(Project p, Solution s)
    {
        var told = s.Notes();
        var news = false;
        foreach (var t in data.D.Tasks.Where(t => t.Project == p.Id && t.Cg is not null))
        {
            if (!told.Tasks.TryGetValue(t.Cg!, out var note)) continue;
            if (note.Title != t.CgTitle)
            {
                // Renamed here as well: that is told to ChangeGraph next, and the last word counts.
                if (Solution.TitleOf(t.PublicName) == t.CgTitle) t.Call(note.Title);
                t.CgTitle = note.Title;
                news = true;
            }
            foreach (var r in t.Recordings)
                if (told.Descriptions.GetValueOrDefault(r.Group) is { Text.Length: > 0 } said && said.Text != r.Reply)
                {
                    r.Reply = said.Text;
                    news = true;
                }
            if (t.Session is null && t.Messages.All(m => m.Who == "note") && ChatOf(s, told, t.Cg!, t.Feature) is var (chat, mine) && chat.Count > 0)
            {
                t.Messages = [.. chat, .. t.Messages];
                t.CgChat = mine;
                news = true;
            }
        }
        return news;
    }

    /// <summary>What was said about a task in a feature, as far as ChangeGraph has it, and the name of this computer's own chat among it.</summary>
    private static (List<Message> Messages, string? Mine) ChatOf(Solution s, ToldNotes told, string task, string feature)
    {
        var chats = told.Talks.Where(x => x.Task == task).Select(x => (Talk: x, Read: Transcript.Read(s.TextOf(x))))
            // A feature that isn't there was renamed.
            .Where(x => x.Read is { } read && (read.Feature == feature || !s.HasFeature(read.Feature))).ToList();
        return (chats.SelectMany(x => x.Read!.Value.Messages).OrderBy(m => m.Time).ToList(), chats.FirstOrDefault(x => x.Talk.Mine).Talk?.Name);
    }

    /// <summary>Adds to what was sent why something about the tasks wasn't, if so.</summary>
    public static Sent Told(Sent sent, string? unkept)
        => unkept is null ? sent : sent with { Note = (sent.Note is { } note ? note + " " : "") + "Not everything about the tasks went along: " + unkept };

    /// <summary>The recordings in these features are on GitHub now.</summary>
    public void MarkPushed(Project p, Solution s, IEnumerable<string> features)
    {
        var there = features.Where(s.IsPushed).ToHashSet(StringComparer.Ordinal);
        foreach (var r in data.D.Tasks.Where(t => t.Project == p.Id && there.Contains(t.Feature)).SelectMany(t => t.Recordings)) r.Pushed = true;
    }
}

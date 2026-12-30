using AIWorkspace.App.Model;

namespace AIWorkspace.App.Services;

public sealed partial class WorkspaceStore
{
    /// <summary>
    /// Recordings in the repository that no task here made (recorded with the cg command line, or on another computer and
    /// pulled) become done tasks in the feature they were recorded in, so their files show in Changes and History like
    /// any other. Those that ChangeGraph has a task for go together in one, with its name, the replies and, when it was
    /// shared or kept here, the chat. Each is adopted once: a task deleted afterwards doesn't come back. The original files
    /// that started the repository are not adopted (History shows them as "the original file"), nor what a release put
    /// together. Returns whether anything changed.
    /// </summary>
    private bool Adopt(Project p, Solution s)
    {
        var owned = D.Tasks.Where(t => ProjectOf(t) == p.Id).SelectMany(t => t.Recordings).Select(r => r.Group).ToHashSet(StringComparer.Ordinal);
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
            if (feature is null || s.IsTrunk(feature)) continue;
            var time = first.Time.ToUnixTimeMilliseconds();
            var files = changes.SelectMany(s.PathsOf).Distinct().ToList();
            var said = told.Descriptions.GetValueOrDefault(g.Key);
            var task = said?.Task is { } id ? told.Tasks.GetValueOrDefault(id) : null;
            var chat = task is null ? [] : ChatOf(s, told, said!.Task!, feature).Messages;
            var recording = new Recording { Group = g.Key, Time = time, Reply = said?.Text is { Length: > 0 } reply ? reply : null, Pushed = p.Remote is not null && s.IsPushed(feature) };
            var note = new Message
            {
                Who = "note", Time = time,
                Text = RecordedNote + $"{(task is null ? "outside this app" : "for this task")}{(first.Author is { Length: > 0 } a ? " by " + a : "")}, into /{first.Origin}: " +
                       $"{Plural(files.Count, "file")} ({string.Join(", ", files.Take(5))}{(files.Count > 5 ? ", …" : "")})."
                       // The chat has the reply already, where there is one.
                       + (recording.Reply is { } what && chat.Count == 0 ? $"\n\n{what}{(said!.By is { } by ? $"\n({by})" : "")}" : ""),
            };
            var node = NodeId(p.Id, feature);
            if (D.Tasks.Find(t => task is not null && t.Cg == said!.Task && t.Node == node) is { } same)
            {
                same.Recordings.Add(recording);
                same.Messages.Add(note);
                same.Reply = recording.Reply ?? same.Reply;
            }
            else
                D.Tasks.Add(new WorkTask
                {
                    Id = NewId("t-"),
                    Node = node,
                    Title = task?.Title ?? (first.Intent is { Length: > 0 } intent ? intent : first.Summary),
                    Time = time,
                    Done = true,
                    Reply = recording.Reply,
                    Cg = task is null ? null : said!.Task,
                    CgTitle = task?.Title,
                    Recordings = [recording],
                    Messages = [note],
                });
            p.Adopted.Add(g.Key);
            added = true;
        }
        return Learn(p, s) || added;
    }
}

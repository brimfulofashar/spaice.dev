using System.Text;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Engine;

/// <summary>
/// ChangeGraph and git hold the same thing. A feature is a branch: what is committed to it, with cg or with git, is read
/// as changes, and what cg does to a feature becomes a commit on its branch. A release is a commit and a tag. Every
/// command first reads what git has got new (TakeIn) and in the end writes what git does not have yet (HandOut).
/// </summary>
public sealed partial class Repository
{
    public GitRepo Git => Store.Git;

    /// <summary>The branch that always is at the newest release. Only 'cg release create' moves it.</summary>
    public const string LatestBranch = "latest";

    // ---- names ------------------------------------------------------------------------------------------

    /// <summary>
    /// A nested feature's branch has '+' where the feature has '/': git cannot have both a branch "main" and one called
    /// "main/login". Other slashes stay ("fix/login" is a top-level feature when there is no feature "fix").
    /// </summary>
    private static (string Name, string? Parent) FeatureOf(string branch)
        => (branch.Replace('+', '/'), branch.LastIndexOf('+') is > 0 and var at ? branch[..at].Replace('+', '/') : null);

    private string BranchOf(string name, string? parent) => parent == null ? name : Store.GetFeature(parent).Branch + "+" + name[(parent.Length + 1)..];

    // ---- what a commit stands for -------------------------------------------------------------------------

    private readonly Dictionary<string, (string Base, HashSet<string> Changes)> _stands = new(StringComparer.Ordinal);

    /// <summary>The release a known commit builds on and the changes it has on top.</summary>
    private (string Base, HashSet<string> Changes) StandsFor(string commit)
    {
        var way = new Stack<(string Id, KnownCommit Known)>();
        (string Base, HashSet<string> Changes) at = ("", new HashSet<string>());
        for (var id = commit; id != null;)
        {
            if (_stands.TryGetValue(id, out var known)) { at = known; break; }
            var c = Store.GetCommit(id) ?? throw new CgException($"What the commit {id[..9]} stands for is missing from cg's data. 'cg verify --repair' reads it again.");
            way.Push((id, c));
            id = c.From;
        }
        while (way.TryPop(out var next))
        {
            var changes = next.Known.From == null ? new HashSet<string>() : new HashSet<string>(at.Changes);
            changes.ExceptWith(next.Known.Removed);
            changes.UnionWith(next.Known.Added);
            at = (next.Known.Base, changes);
        }
        if (_stands.Count > 200) _stands.Clear();
        return _stands[commit] = at;
    }

    private void Remember(string commit, string release, HashSet<string> changes, string? from)
    {
        var known = new KnownCommit { Base = release };
        if (from != null && Store.KnowsCommit(from) && StandsFor(from) is var old && old.Base == release && old.Changes.Count > 0)
            (known.From, known.Added, known.Removed) = (from, changes.Except(old.Changes).ToList(), old.Changes.Except(changes).ToList());
        else known.Added = changes.ToList();
        Store.SaveCommit(commit, known);
        _stands[commit] = (release, changes);
    }

    private HashSet<string> Whole((string Base, HashSet<string> Changes) s)
    {
        var set = s.Base.Length > 0 ? Store.GetRelease(s.Base).ChangeSet.ToHashSet() : new HashSet<string>();
        set.UnionWith(s.Changes);
        return set;
    }

    /// <summary>The files of a known commit, as units.</summary>
    private Snapshot SnapshotAt(string commit) => _materializer.Build(Whole(StandsFor(commit)));

    // ---- reading commits ----------------------------------------------------------------------------------

    private string? _root;

    /// <summary>The commit ChangeGraph's history starts at.</summary>
    private string Root => _root ??= Store.AllReleases().First(r => r.On == null).Commit;

    private readonly Dictionary<string, bool> _sinceRoot = new(StringComparer.Ordinal);
    private bool IsSinceRoot(string commit) => _sinceRoot.TryGetValue(commit, out var known) ? known : _sinceRoot[commit] = Git.IsAncestor(Root, commit);

    private sealed class CannotRead(string message) : Exception(message);

    /// <summary>Reads a commit and all before it that are not known yet, the oldest first, and returns the changes made.</summary>
    private List<(string Commit, List<Change> Changes)> Learn(string tip, string feature)
    {
        var made = new List<(string, List<Change>)>();
        if (Store.KnowsCommit(tip)) return made;
        if (!IsSinceRoot(tip))
            throw new CannotRead(Git.Split(Root, tip) == null ? "it has no history in common with the first release" : $"it starts before {Store.AllReleases().First().Name}; 'cg feature adopt {feature}' makes it one");
        var todo = new Stack<string>(new[] { tip });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (todo.TryPeek(out var id))
        {
            if (Store.KnowsCommit(id)) { todo.Pop(); continue; }
            var parents = Git.Commit(id).Parents.Where(IsSinceRoot).ToList();
            var open = parents.Where(p => !Store.KnowsCommit(p)).ToList();
            if (open.Count > 0 && seen.Add(id)) { foreach (var p in open) todo.Push(p); continue; }
            todo.Pop();
            made.Add((id, Read(id, parents, feature)));
            if (Git.Commit(id) is var commit) Hear(commit.Message, commit.Author);
        }
        return made;
    }

    /// <summary>What a commit changed: the difference between its files and what its parents stand for.</summary>
    private List<Change> Read(string id, List<string> parents, string feature)
    {
        var commit = Git.Commit(id);
        // Whoever made it may have sent along what it stands for.
        if (Offered(id, commit, parents) is { } offered) { TakenOver++; return offered; }
        RepoStore.Progress?.Invoke($"reading commit {id[..9]} of /{feature}");
        WorkedOut++;
        var at = parents.Select(StandsFor).Aggregate(Combine);
        // cg pull, withdraw and the like move changes that are there already.
        var (takes, drops) = (Said(commit.Message, TakesLine), Said(commit.Message, DropsLine));
        if (takes.Any(c => !Store.HasChange(c)))
        {
            if (_readingOthers) throw new CannotRead("it names changes of a branch that comes later");
            ReadOthers();
        }
        if (takes.Count + drops.Count > 0 && takes.All(Store.HasChange))
        {
            var set_ = at.Changes.Union(takes).Except(drops).ToHashSet();
            var all = Whole((at.Base, set_));
            if (all.All(c => Store.GetChange(c).BuildsOn.All(all.Contains))) at.Changes = set_;
        }
        var (changes, set) = Derive(at, Git.FilesOf(id), commit, feature);
        Remember(id, at.Base, set, parents[0]);
        return changes;
    }

    private const string TakesLine = "ChangeGraph-Takes: ", DropsLine = "ChangeGraph-Drops: ";

    private bool _readingOthers;

    /// <summary>A change that a commit names is made on another branch, which may not have been read yet.</summary>
    private void ReadOthers()
    {
        if (_readingOthers) return;
        _readingOthers = true;
        try
        {
            // Those may name changes of others in turn: as long as one more can be read, it goes on.
            var left = FeatureBranches().ToList();
            for (var before = -1; left.Count > 0 && left.Count != before;)
            {
                before = left.Count;
                left.RemoveAll(b =>
                {
                    try { Learn(b.Value.Commit, FeatureOf(b.Value.Remote ? NameOfRemote(b.Key) : b.Key).Name); return true; }
                    catch (Exception e) when (e is CannotRead or CgException) { return false; } // told when it is that branch's turn
                });
            }
        }
        finally { _readingOthers = false; }
    }

    /// <summary>Everything that two lines of history have. The one with the newer release brings it along.</summary>
    private (string Base, HashSet<string> Changes) Combine((string Base, HashSet<string> Changes) a, (string Base, HashSet<string> Changes) b)
    {
        var newer = a.Base == b.Base || Store.GetRelease(a.Base).Created >= Store.GetRelease(b.Base).Created ? a.Base : b.Base;
        var release = Store.GetRelease(newer).ChangeSet.ToHashSet();
        var set = a.Changes.Union(b.Changes).Where(c => !release.Contains(c)).ToHashSet();
        // What the newer release left out and one of them needs stays with it, if it was there.
        var had = Whole(a).Union(Whole(b)).ToHashSet();
        IEnumerable<string> Had(Change c) => c.DependencyIds.Where(had.Contains);
        release.UnionWith(set);
        set.UnionWith(Closure(set.SelectMany(c => Had(Store.GetChange(c))), release, Had));
        return (newer, set);
    }

    /// <summary>What the ids of a commit's changes are made from, besides what they do.</summary>
    private static string SeedOf(GitCommitInfo commit) => $"{commit.Author}\n{commit.Email}\n{commit.Time.ToUnixTimeSeconds()}\n{commit.Message}";
    private static string IntentOf(GitCommitInfo commit) => commit.Subject.Length > 0 ? commit.Subject : "(no message)";

    /// <summary>How often a commit is gone through at most until its changes give its files.</summary>
    private const int Rounds = 6;

    /// <summary>The words at the start of a line in a commit's message that say what the code does not show: "Needs: Pay -> orders.sql: reads it".</summary>
    private const string NeedsLine = "Needs: ";

    /// <summary>Turns the files of a commit into changes. Everyone who does this with the same commit gets the same changes, with the same ids.</summary>
    private (List<Change> Changes, HashSet<string> Set) Derive((string Base, HashSet<string> Changes) at, GitFiles files, GitCommitInfo commit, string feature, bool own = false)
    {
        var set = new HashSet<string>(at.Changes);
        var release = Whole((at.Base, new HashSet<string>()));
        Snapshot Now() => _materializer.Build(release.Union(set));
        var (seed, intent) = (SeedOf(commit), IntentOf(commit));
        var needs = commit.Message.Split('\n').Where(l => l.StartsWith(NeedsLine, StringComparison.Ordinal)).Select(l => l[NeedsLine.Length..].Trim()).ToList();
        var made = new List<Change>();
        // Members that were added, moved and removed at once may not come out in the order they have in the file: the rest follows.
        for (var round = 0; round < Rounds; round++)
        {
            var snap = Now();
            var differ = Different(snap, files);
            if (differ.Count == 0) break;
            // What will not come out as it is in the commit is taken out and put in anew: nothing is worth more than the files being right.
            var to = files;
            if (round == 4 && differ.Any(snap.Files.ContainsKey))
            {
                to = files.Copy();
                foreach (var path in differ) to.Remove(path);
            }
            // The rounds follow each other.
            var time = commit.Time.ToUniversalTime().AddMilliseconds(100 * round);
            List<Change> Plan(IReadOnlyList<string>? say) => _recorder.Plan(snap, to, feature, intent, commit.Author, time, say, seed: seed + "\n" + round);
            List<Change> changes;
            try { changes = Plan(round == 0 ? needs : null); }
            // In a commit that is there already it is too late to complain about how a need is written.
            catch (CgException) when (!own && round == 0 && needs.Count > 0) { changes = Plan(null); }
            if (changes.Count == 0) break;
            foreach (var c in changes)
            {
                if (made.Count > 0) c.Group = made[0].Group;
                if (!Store.HasChange(c.Id)) Store.SaveChange(c);
                set.Add(c.Id);
                made.Add(c);
            }
        }
        return (made, set);
    }

    // ---- git → cg -----------------------------------------------------------------------------------------

    private string UnreadPath => Path.Combine(Store.CacheDir, "unread.json");

    /// <summary>Branches that could not be read: name → the commit at which that was so. They are tried again when they have moved.</summary>
    private Dictionary<string, string> Unread
    {
        get { try { return File.Exists(UnreadPath) ? Json.Read<Dictionary<string, string>>(UnreadPath) : new(); } catch (CgException) { return new(); } }
        set => Json.Write(UnreadPath, value);
    }

    /// <summary>The branches that are features: name → commit, and whether only another repository has it.</summary>
    private Dictionary<string, (string Commit, bool Remote)> FeatureBranches()
    {
        var found = new Dictionary<string, (string, bool)>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (branch, commit) in Git.Branches())
            if (branch != LatestBranch) { found[branch] = (commit, false); names.Add(branch); }
        // In a clone, the others' branches are there under the name of where they come from.
        foreach (var (branch, commit) in Git.RemoteBranches().OrderBy(b => !b.Key.StartsWith("origin/", StringComparison.Ordinal)).ThenBy(b => b.Key, StringComparer.Ordinal))
            if (branch.IndexOf('/') is > 0 and var at && branch[(at + 1)..] is var name && name is not (LatestBranch or "HEAD") && names.Add(name)) found[branch] = (commit, true);
        return found;
    }

    private static string NameOfRemote(string branch) => branch[(branch.IndexOf('/') + 1)..];

    /// <summary>Whether git has something that cg has not seen.</summary>
    private bool HasNews()
    {
        var branches = FeatureBranches();
        var features = Store.AllFeatures().ToList();
        var unread = Unread;
        return features.Any(f => !branches.TryGetValue(f.Branch, out var b) || b.Commit != f.Tip || b.Remote != f.Remote)
            || branches.Any(b => unread.GetValueOrDefault(b.Key) != b.Value.Commit && features.All(f => f.Branch != b.Key))
            || Git.HeadBranch is { } head && features.FirstOrDefault(f => f.Branch == head && !f.Remote) is { } on && (!Store.HasHead || Store.Head != on.Name)
            || Git.TagIds().Any(t => !Store.HasRelease(t.Key) && !SeenTags.Contains(t.Value));
    }

    private string TagsPath => Path.Combine(Store.CacheDir, "tags.json");
    private HashSet<string>? _seenTags;
    private HashSet<string> SeenTags
    {
        get { try { return _seenTags ??= File.Exists(TagsPath) ? Json.Read<HashSet<string>>(TagsPath) : new(); } catch (CgException) { return _seenTags = new(); } }
    }

    /// <summary>Reads what was committed, branched, fetched, deleted or switched with git since the last command.</summary>
    private void TakeIn()
    {
        if (!HasNews()) return;
        var lines = new List<string>();
        Mutate("git", () => lines.Count == 0 ? "" : string.Join("; ", lines.Take(8)) + (lines.Count > 8 ? $" and {lines.Count - 8} more" : ""), () =>
        {
            TakeReleases(lines);
            var branches = FeatureBranches();
            var unread = Unread.Where(u => branches.TryGetValue(u.Key, out var b) && b.Commit == u.Value).ToDictionary(StringComparer.Ordinal);
            foreach (var gone in Store.AllFeatures().Where(f => !branches.TryGetValue(f.Branch, out var b) || b.Remote != f.Remote).ToList())
            {
                Store.DeleteFeatureFile(gone.Name);
                // A branch that is here now and was known from elsewhere, or the other way round, is the same feature.
                if (branches.Any(b => (b.Value.Remote ? NameOfRemote(b.Key) : b.Key) == (gone.Remote ? NameOfRemote(gone.Branch) : gone.Branch))) _moved[gone.Name] = gone;
                else lines.Add($"/{gone.Name} deleted");
            }
            foreach (var (branch, (commit, remote)) in branches.OrderBy(b => b.Key.Count(c => c == '+')).ThenBy(b => b.Key, StringComparer.Ordinal))
            {
                if (unread.GetValueOrDefault(branch) == commit) continue;
                try { TakeBranch(branch, commit, remote, lines); }
                catch (Exception e) when (e is CannotRead or CgException)
                {
                    unread[branch] = commit;
                    Notes.Add($"the branch {branch} is not a feature yet: {e.Message.Split('\n')[0]}");
                }
            }
            Unread = unread;
            CloseOffers();
            lines.AddRange(Learn(_heard.Values).Select(News));
            _heard.Clear();
            if (Git.HeadBranch is { } head && Store.AllFeatures().FirstOrDefault(f => f.Branch == head && !f.Remote) is { } on && (!Store.HasHead || Store.Head != on.Name))
            {
                Store.SetHead(on.Name);
                lines.Add($"switched to /{on.Name}");
            }
            return 0;
        });
        _moved.Clear();
    }

    private readonly Dictionary<string, Feature> _moved = new(StringComparer.Ordinal);

    private void TakeBranch(string branch, string commit, bool remote, List<string> lines)
    {
        var (name, parent) = FeatureOf(remote ? NameOfRemote(branch) : branch);
        if (parent != null && !Store.HasFeature(parent)) parent = null;
        var known = Store.HasFeature(name) ? Store.GetFeature(name) : _moved.GetValueOrDefault(name);
        if (known != null && known.Branch != branch && Store.HasFeature(name)) throw new CgException($"there is a feature /{name} already, on the branch {known.Branch}");
        if (known?.Tip == commit && known.Branch == branch && known.Remote == remote) return;
        var made = Learn(commit, name);
        var now = StandsFor(commit);

        var f = known ?? new Feature { Name = name, Parent = parent, Created = DateTimeOffset.UtcNow };
        // What it had from its parent the last time does not become its own because the parent has moved on.
        var parents = new HashSet<string>();
        if (f.Parent != null) parents.UnionWith(FullSet(Store.GetFeature(f.Parent)));
        if (f.Parent != null && f.Tip != null && Store.KnowsCommit(f.Tip)) parents.UnionWith(Whole(StandsFor(f.Tip)).Except(f.Changes));
        var set = f.Parent != null ? Whole(now) : now.Changes;
        var own = set.Where(c => !parents.Contains(c)).ToHashSet();
        var changes = f.Changes.Where(own.Contains).ToList();
        var order = made.SelectMany(m => m.Changes).Select((c, i) => (c.Id, i)).GroupBy(x => x.Id).ToDictionary(g => g.Key, g => g.First().i);
        changes.AddRange(own.Except(changes).Select(Store.GetChange).OrderBy(c => c.Time.ToUnixTimeSeconds()).ThenBy(c => order.GetValueOrDefault(c.Id, -1)).ThenBy(c => c.Time).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Id));

        var first = f.Tip == null;
        (f.BaseRelease, f.Changes, f.Branch, f.Remote) = (f.Parent == null ? now.Base : null, changes, branch, remote);
        f.Tip = commit;
        Store.SaveFeature(f);
        lines.Add(first ? $"/{name}: new, {changes.Count} change(s)" : made.Count > 0 ? $"/{name}: {made.Count} commit(s), {made.Sum(m => m.Changes.Count)} change(s)" : $"/{name}: moved to {commit[..9]}");
        if (!first && made.Count is > 0 and < 50)
            try
            {
                Tell();
                if (!remote && Git.WorkDir != null) Relink(name, made.SelectMany(m => m.Changes));
            }
            catch (CgException) { /* only news to others: the branch is read */ }

        void Tell() => NotifyChangedUnderYou(name, _materializer.Build(Whole(now).Except(made.SelectMany(m => m.Changes).Select(c => c.Id))), made.SelectMany(m => m.Changes).ToList());
    }

    // ---- releases as tags ---------------------------------------------------------------------------------

    private const string ReleaseLine = "ChangeGraph-Release: ", BaseLine = "ChangeGraph-Base: ", FeatureLine = "ChangeGraph-Feature: ", AlongLine = "ChangeGraph-Along: ", WithLine = "ChangeGraph-With: ", PartLine = "ChangeGraph-Part: ", IncludesLine = "ChangeGraph-Includes: ", UpToLine = "ChangeGraph-UpTo: ", LatestLine = "ChangeGraph-Latest: ";

    /// <param name="exact">With the commits it was made from, by which others put it together again: for the tag.</param>
    private string ReleaseMessage(Release r, bool exact, IReadOnlyList<string>? loose = null)
    {
        var text = new StringBuilder($"Release {r.Name}\n\n");
        var features = r.Features.OrderBy(f => f.Key, StringComparer.Ordinal).ToList();
        if (r.On == null) text.Append("The files ChangeGraph's history starts with.\n\n");
        else
        {
            text.Append($"On top of {r.On}, with:\n");
            foreach (var w in r.With ?? []) text.Append($"  what {w} adds\n");
            foreach (var (name, f) in features) text.Append($"  {(f.Changes != null ? $"{f.Changes.Count} change(s) of " : "")}/{name}{(f.UpTo != null ? $" up to {Ids.Short(f.UpTo)}" : "")}{(f.NeededBy != null ? $" (needed by {string.Join(", ", f.NeededBy.Select(n => "/" + n))})" : "")}\n");
            if (r.Conflicts.Count > 0) text.Append($"\nWith {r.Conflicts.Count} conflict(s) that nobody has resolved.\n");
            text.Append('\n');
        }
        text.Append(ReleaseLine).Append(r.Name).Append('\n');
        if (r.On != null) text.Append(BaseLine).Append(r.On).Append('\n');
        if (r.Latest) text.Append(LatestLine).Append("yes\n");
        foreach (var w in r.With ?? []) text.Append(IncludesLine).Append(w).Append('\n');
        if (!exact) return text.ToString();
        foreach (var (name, f) in features)
            if (f.Commit.Length > 0 && f.Changes != null) text.Append(PartLine).Append(name).Append(' ').Append(f.Commit).Append(' ').Append(f.Selected ? "chosen" : string.Join(',', f.NeededBy ?? [])).Append(string.Concat(f.Changes.Select(c => " " + c))).Append('\n');
            else if (f.Commit.Length > 0) text.Append(f.Selected ? FeatureLine : AlongLine).Append(name).Append(' ').Append(f.Commit).Append(string.Concat((f.NeededBy ?? []).Select(n => " " + n))).Append('\n');
        foreach (var (name, f) in features) if (f.UpTo != null) text.Append(UpToLine).Append(name).Append(' ').Append(f.UpTo).Append('\n');
        // What one of them is nested in may be further than its own branch.
        foreach (var level in r.Features.Where(f => f.Value.Changes == null && f.Value.UpTo == null).Select(f => f.Key).Where(Store.HasFeature).SelectMany(f => Ancestry(Store.GetFeature(f))).DistinctBy(f => f.Name).Where(f => !r.Features.ContainsKey(f.Name) && f.Tip != null).OrderBy(f => f.Name, StringComparer.Ordinal))
            text.Append(WithLine).Append(level.Name).Append(' ').Append(level.Tip).Append('\n');
        foreach (var c in (loose ?? []).Order(StringComparer.Ordinal)) text.Append(TakesLine).Append(c).Append('\n');
        return text.ToString();
    }

    private static List<string> Said(string message, string what) => message.Split('\n').Where(l => l.StartsWith(what, StringComparison.Ordinal)).Select(l => l[what.Length..].Trim()).ToList();

    /// <summary>The release a commit was made as, going by what it says; null when it is none.</summary>
    public static string? ReleaseOf(GitCommitInfo commit) => Said(commit.Message, ReleaseLine) is [var name] ? name : null;

    /// <summary>The tag that names the start of ChangeGraph's history, if somebody has begun it.</summary>
    private static GitTagInfo? StartTag(GitRepo git) => git.TagList().FirstOrDefault(t => t.Message != null && Said(t.Message, ReleaseLine).Count == 1 && Said(t.Message, BaseLine).Count == 0);

    /// <summary>Whether somebody has begun ChangeGraph's history in a repository, here or where it was pushed from.</summary>
    public static bool IsStarted(GitRepo git) => StartTag(git) != null;

    /// <summary>Releases that were made elsewhere come as tags that say what is in them.</summary>
    private void TakeReleases(List<string> lines)
    {
        var fresh = Git.TagIds().Where(t => !Store.HasRelease(t.Key) && !SeenTags.Contains(t.Value)).ToDictionary(StringComparer.Ordinal);
        if (fresh.Count == 0) return;
        var tags = Git.TagList().Where(t => fresh.ContainsKey(t.Name)).ToList();
        foreach (var tag in tags.Where(t => t.Message != null && Said(t.Message, ReleaseLine) is [var name] && name == t.Name).OrderBy(t => Git.Commit(t.Commit).Committed))
            try
            {
                var from = Said(tag.Message!, BaseLine).FirstOrDefault();
                if (from == null) continue; // the start of another history
                if (!Store.HasRelease(from)) throw new CgException($"it builds on {from}, which is not here");
                var at = (Base: from, Changes: new HashSet<string>());
                var features = new Dictionary<string, ReleasedFeature>();
                foreach (var (kind, line) in new[] { FeatureLine, AlongLine, WithLine, PartLine }.SelectMany(k => Said(tag.Message!, k).Select(l => (k, l.Split(' ')))).Where(l => l.Item2.Length >= 2))
                {
                    if (!Git.Has(line[1])) throw new CgException($"the commit of /{line[0]} that it was made from is not here");
                    Learn(line[1], line[0]);
                    if (kind == PartLine)
                    {
                        var some = line[3..].ToList();
                        if (some.Any(c => !Store.HasChange(c))) throw new CgException($"changes of /{line[0]} that it was made from are not here");
                        features[line[0]] = new ReleasedFeature { Commit = line[1], Selected = line[2] == "chosen", NeededBy = line[2] == "chosen" ? null : line[2].Split(',').ToList(), Changes = some };
                        at.Changes.UnionWith(some.Except(Store.GetRelease(from).ChangeSet));
                        continue;
                    }
                    var with = StandsFor(line[1]);
                    if (kind != WithLine) features[line[0]] = new ReleasedFeature { Commit = line[1], Selected = kind == FeatureLine, NeededBy = kind == AlongLine ? line[2..].ToList() : null };
                    at.Changes.UnionWith(with.Changes.Except(Store.GetRelease(from).ChangeSet));
                }
                foreach (var line in Said(tag.Message!, UpToLine).Select(l => l.Split(' ')).Where(l => l.Length == 2)) if (features.GetValueOrDefault(line[0]) is { } some) some.UpTo = line[1];
                var includes = Said(tag.Message!, IncludesLine);
                foreach (var name in includes)
                {
                    if (!Store.HasRelease(name)) throw new CgException($"it takes in {name}, which is not here");
                    var (other, line) = (Store.GetRelease(name), Under(Store.GetRelease(from)));
                    at.Changes.UnionWith(other.ChangeSet.Except(Store.GetRelease(Under(other).First(line.Contains)).ChangeSet).Except(Store.GetRelease(from).ChangeSet));
                }
                // Of a release that one of them builds on, only what is needed is in it; the tag says what that is.
                at.Changes.UnionWith(Said(tag.Message!, TakesLine).Where(Store.HasChange).Except(Store.GetRelease(from).ChangeSet));
                var union = Whole(at);
                _materializer.AddResolutions(union);
                at.Changes.UnionWith(union.Except(Store.GetRelease(from).ChangeSet));
                var (_, set) = Derive(at, Git.FilesOf(tag.Commit), Git.Commit(tag.Commit), "(release)");
                var all = Whole((from, set));
                var snap = _materializer.Build(all);
                Store.SaveRelease(new Release
                {
                    Name = tag.Name, On = from, With = includes.Count > 0 ? includes : null, Latest = Said(tag.Message!, LatestLine).Count > 0, Features = features, ChangeSet = snap.ChangeSet.Order(StringComparer.Ordinal).ToList(), Commit = tag.Commit, Tag = fresh[tag.Name],
                    Conflicts = snap.Conflicts, Adaptations = snap.Adaptations, Created = Git.Commit(tag.Commit).Time.ToUniversalTime(),
                });
                Store.SaveCommit(tag.Commit, new KnownCommit { Base = tag.Name });
                lines.Add($"release {tag.Name}");
            }
            catch (Exception e) when (e is CannotRead or CgException) { Notes.Add($"the tag {tag.Name} is not read as a release: {e.Message.Split('\n')[0]}"); }
        SeenTags.UnionWith(fresh.Values);
        Json.Write(TagsPath, SeenTags);
    }

    // ---- cg → git -----------------------------------------------------------------------------------------

    /// <summary>
    /// A git tree of a snapshot. What a unit does not say (whether a file can be run) is taken from the commits it is
    /// made of: the first, unless one of the others has it differently.
    /// </summary>
    private string TreeOf(Snapshot snap, IReadOnlyList<string> madeOf, IReadOnlyList<string>? without = null)
    {
        var files = FilesOf(snap, madeOf);
        foreach (var path in without ?? []) files.Remove(path);
        var known = madeOf.Select(Git.FilesOf).SelectMany(f => f.Entries.Select(e => e.Value.Id)).ToHashSet(StringComparer.Ordinal);
        foreach (var (_, file) in files.Entries) if (file.Read != null && !known.Contains(file.Id)) Git.WriteBlob(file.Read());
        return Git.WriteTree(files);
    }

    private GitFiles FilesOf(Snapshot snap, IReadOnlyList<string> madeOf)
    {
        var before = madeOf.Select(Git.FilesOf).ToList();
        var files = new GitFiles();
        snap.Hashes();
        foreach (var path in snap.Files.Keys)
        {
            if (IsUnsafe(path))
                throw new CgException($"A change wants to write '{path}', which is not a place for a project's file");
            var id = snap.HashOf(path)!;
            var first = before.FirstOrDefault()?.Get(path);
            var mode = first?.Mode is GitFiles.Runnable ? GitFiles.Runnable : GitFiles.Plain;
            foreach (var other in before.Skip(1)) if (other.ModeOf(path) is GitFiles.Plain or GitFiles.Runnable && other.ModeOf(path) is { } m && m != mode) { mode = m; break; }
            if (first?.Id == id && first.Mode == mode) { files.Set(path, first); continue; }
            var text = snap.Render(path);
            if (Whole_(text) is { } whole) { files.Set(path, whole.Mode is GitFiles.Plain or GitFiles.Runnable ? whole with { Mode = mode } : whole); continue; }
            var bytes = Encoding.UTF8.GetBytes(text);
            files.Set(path, new GitFile(id, mode, () => bytes));
        }
        return files;

        static GitFile? Whole_(string text) => VersionControl.Git.Whole.Read(text);
    }

    /// <summary>The time for the next commit: later than all that cg wrote before, so that the order can be told from it.</summary>
    private DateTimeOffset NextTime()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var last = Store.AllFeatures().Select(f => f.Tip).Append(Store.AllReleases().LastOrDefault()?.Commit).Where(t => !string.IsNullOrEmpty(t)).Distinct().Select(t => Git.Commit(t!).Time).DefaultIfEmpty(now.AddDays(-1)).Max();
        return (last >= now && last < now.AddHours(1) ? last.ToUniversalTime().AddSeconds(1) : now).ToLocalTime();
    }

    /// <summary>
    /// Gives every feature a commit that stands for what it now is, where the one it has does not. A feature nested in
    /// one that has changed gets a merge of its parent, as a person would make it.
    /// </summary>
    private void HandOut(string why)
    {
        // Where people push to, their branches are theirs: only names and releases are written there.
        if (Git.WorkDir == null) return;
        foreach (var f in Store.AllFeatures().Where(f => !f.Remote).OrderBy(f => f.Depth).ToList())
        {
            var want = OnRelease(f);
            var parent = f.Parent != null ? Store.GetFeature(f.Parent) : null;
            var joined = _joining is { } j && j.Feature == f.Name;
            if (f.Branch.Length == 0) f.Branch = BranchOf(f.Name, f.Parent);
            else if (!joined && f.Tip != null && StandsFor(f.Tip) is var has && has.Base == want.Base && has.Changes.SetEquals(want.Changes)) continue;
            // Its files are being edited: it follows when they are recorded.
            else if (f.Name == Head && Edited().Count > 0) continue;

            // What is put together here for the first time takes the resolutions there are along.
            var whole = Whole(want);
            var known = whole.ToHashSet();
            _materializer.AddResolutions(whole);
            if (whole.Count > known.Count)
            {
                var more = whole.Except(known).ToList();
                f.Changes.AddRange(more);
                want.Changes.UnionWith(more);
            }

            if (f.Tip == null)
            {
                f.Tip = parent?.Tip ?? Store.GetRelease(f.BaseRelease!).Commit;
                if (StandsFor(f.Tip) is var start && start.Base == want.Base && start.Changes.SetEquals(want.Changes)) { Store.SaveFeature(f); continue; }
            }
            // Whatever it now has all of is merged as far as git is concerned.
            var had = StandsFor(f.Tip);
            var parents = new List<string> { f.Tip };
            void Merged(string? tip)
            {
                if (string.IsNullOrEmpty(tip) || parents.Contains(tip) || !Store.KnowsCommit(tip)) return;
                var other = StandsFor(tip);
                if (other.Base == want.Base && other.Changes.IsSubsetOf(want.Changes) && !(had.Base == other.Base && other.Changes.IsSubsetOf(had.Changes)) && !Git.IsAncestor(tip, f.Tip!)) parents.Add(tip);
            }
            Merged(parent?.Tip);
            foreach (var child in Store.AllFeatures().Where(c => c.Parent == f.Name && !c.Remote)) Merged(child.Tip);
            if (had.Base != want.Base) Merged(Store.GetRelease(want.Base).Commit);
            if (joined) parents.Add(_joining!.Value.Tip);

            var snap = _materializer.Build(Whole(want));
            var follows = !joined && parents.Count == 2 && parent != null && parents[1] == parent.Tip && want.Changes.SetEquals(had.Changes.Union(StandsFor(parent.Tip!).Changes));
            var message = joined ? $"Merge what {_joining!.Value.From} has of {f.Branch}" : parents.Count > 1 && parent != null && parents.Contains(parent.Tip!) ? $"Update from /{f.Parent}" : why;
            if (snap.Conflicts.Count > 0) message += $"\n\n{snap.Conflicts.Count} conflict(s) to resolve: {string.Join(", ", snap.Conflicts.Select(c => c.Path).Distinct().Take(5))}";
            // What was taken from or given back to other features is said by name, so that whoever reads the commit knows it is the same change.
            var together = parents.Select(StandsFor).Aggregate(Combine);
            if (!follows && together.Base == want.Base)
            {
                var (takes, drops) = (want.Changes.Except(together.Changes).ToList(), together.Changes.Except(want.Changes).ToList());
                if (takes.Count + drops.Count is > 0 and <= 60)
                    message += "\n" + string.Concat(takes.Order(StringComparer.Ordinal).Select(c => $"\n{TakesLine}{c}")) + string.Concat(drops.Order(StringComparer.Ordinal).Select(c => $"\n{DropsLine}{c}"));
            }
            var tree = TreeOf(snap, parents);
            // Everyone who has both branches makes this commit; made from nothing but its parents, it is one and the same.
            var commit = follows ? Git.WriteCommit(tree, parents, message, Git.Commit(parent!.Tip!)) : Git.WriteCommit(tree, parents, message, CommitAuthor, NextTime());
            Remember(commit, want.Base, want.Changes, f.Tip);
            f.Tip = commit;
            Store.SaveFeature(f);
        }
    }

    /// <summary>What a feature has on top of the release it builds on in the end, its parents' changes included.</summary>
    private (string Base, HashSet<string> Changes) OnRelease(Feature f)
    {
        var line = Ancestry(f);
        var release = line[0].BaseRelease!;
        var set = line.SelectMany(l => l.Changes).ToHashSet();
        set.ExceptWith(Store.GetRelease(release).ChangeSet);
        return (release, set);
    }

    /// <summary>Makes git's branches and tags what the features and releases say. Only names that are cg's own business are touched.</summary>
    private void MoveNames(IReadOnlyList<string> ownBranches, IReadOnlyList<string> ownTags, string why)
    {
        var (branches, tags) = (Git.Branches(), Git.TagIds());
        var moves = new List<(string, string?, string?)>();
        var features = Store.AllFeatures().Where(f => !f.Remote).ToDictionary(f => f.Branch, StringComparer.Ordinal);
        foreach (var branch in ownBranches) if (!features.ContainsKey(branch) && branches.TryGetValue(branch, out var at)) moves.Add((branch, at, null));
        foreach (var f in features.Values) if (branches.GetValueOrDefault(f.Branch) != f.Tip) moves.Add((f.Branch, branches.GetValueOrDefault(f.Branch), f.Tip));
        var releases = Store.AllReleases().ToDictionary(r => r.Name, StringComparer.Ordinal);
        foreach (var tag in ownTags) if (!releases.ContainsKey(tag) && tags.TryGetValue(tag, out var at)) { moves.Add(("refs/tags/" + tag, at, null)); SeenTags.Add(at); }
        foreach (var r in releases.Values) if (r.Tag.Length > 0 && tags.GetValueOrDefault(r.Name) != r.Tag) moves.Add(("refs/tags/" + r.Name, tags.GetValueOrDefault(r.Name), r.Tag));
        // A branch of that name that is not at a release is somebody's own.
        var newest = LatestOf(releases.Values) is { } last ? releases[last] : null;
        var latest = branches.GetValueOrDefault(LatestBranch);
        if (newest is { On: not null } && latest != newest.Commit && (latest == null || Store.GetCommit(latest) is { Added.Count: 0, From: null })) moves.Add((LatestBranch, latest, newest.Commit));
        if (newest is { On: null } && latest != null && latest != newest.Commit && Store.GetCommit(latest) is { Added.Count: 0, From: null }) moves.Add((LatestBranch, latest, null));
        if (moves.Count > 0) Git.Move(moves, "cg: " + why);
    }

    // ---- the working folder -------------------------------------------------------------------------------

    /// <summary>The commit whose files the folder holds; set once a command has the lock.</summary>
    private string? _shown;

    /// <summary>The files that were edited since that commit, or null when nobody has looked yet.</summary>
    private List<string>? _edited;

    /// <summary>What to stage to commit those edits, from the same look.</summary>
    private List<string>? _toStage;

    private List<string> Edited()
    {
        if (_edited != null) return _edited;
        if (Git.WorkDir == null) return new List<string>();
        Git.FilesOnDisk(out var edited, out var toStage);
        if (_lockDepth > 0) (_edited, _toStage) = (edited, toStage);
        return edited;
    }

    /// <summary>Commands that work with the files need git to be on the current feature's branch.</summary>
    private void OnBranch()
    {
        if (Git.WorkDir == null) throw new CgException("This repository has no working folder");
        if (Git.Unfinished is { } what) throw Waiting(what);
        if (Git.HeadBranch is not { } on) throw new CgException("git is at a commit and not on a branch; go to one with 'cg feature switch <name>'");
        if (!Store.HasHead || Store.GetFeature(Store.Head).Branch != on)
            throw new CgException($"The branch {on} is not a feature{(Unread.ContainsKey(on) ? $": it starts before the first release, or shares nothing with it; try 'cg feature adopt {on}'" : "")}");
    }

    public void EnsureClean()
    {
        if (Git.WorkDir == null) return;
        if (Git.Unfinished is { } what) throw Waiting(what);
        var dirty = Edited();
        if (dirty.Count > 0)
            throw new CgException("The working directory has unrecorded edits in: " + string.Join(", ", dirty.Take(10)) + (dirty.Count > 10 ? $" and {dirty.Count - 10} more" : "") +
                                  ". Record them (cg record) or discard them (cg discard) first.");
    }

    /// <summary>Files whose content differs from the last recording.</summary>
    public List<string> DirtyFiles() => Git.WorkDir == null ? new() : Edited().ToList();

    /// <summary>The files of the working folder as git would store them.</summary>
    public GitFiles ReadDisk() => Git.FilesOnDisk(out _);

    private static List<string> Different(Snapshot snap, GitFiles files)
        => snap.Hashes().Keys.Union(files.Keys).Where(p => snap.HashOf(p) != files.IdOf(p)).OrderBy(p => p, StringComparer.Ordinal).ToList();

    /// <summary>Puts the current feature's files into the folder. What was saved there meanwhile is left as it is.</summary>
    private void ShowHead()
    {
        if (Git.WorkDir == null || !Store.HasHead) { Store.UnfinishedWorkdir = null; return; }
        var f = Store.GetFeature(Store.Head);
        if (f.Tip != null && !f.Remote && (_shown != f.Tip || Git.HeadBranch != f.Branch))
        {
            foreach (var path in Git.Show(f.Branch, _shown, f.Tip, careful: true)) Notes.Add($"{path} was edited while cg was working: left as it is");
            (_shown, _edited) = (f.Tip, null);
        }
        Store.UnfinishedWorkdir = null;
    }

    /// <summary>Goes on with a command that was cut off while it was writing files.</summary>
    private void FinishWorkdir()
    {
        if (Store.UnfinishedWorkdir is { } left && Store.HasHead && Store.HasFeature(Store.Head))
        {
            // It may have been cut off before git's names were moved, too.
            MoveNames(left.Branches, left.Tags, "go on");
            _shown = left.Commit;
            ShowHead();
            if (Git.WorkDir is { } dir && Directory.Exists(dir))
                foreach (var folder in Git.FilesOf(_shown!).Keys.Select(f => Path.GetDirectoryName(Path.Combine(dir, f))!).Distinct().Where(Directory.Exists))
                    foreach (var part in Directory.GetFiles(folder).Where(Files.IsPartial)) Files.Delete(part);
            Notes.Add($"the last command was cut off while it was writing files; the working directory now holds '/{Store.Head}'");
        }
        Store.UnfinishedWorkdir = null;
    }

    public void Discard()
    {
        using var _ = Lock("discard");
        if (Git.WorkDir != null && Git.Unfinished != null)
        {
            Git.TakeBack();
            (_shown, _edited) = (Git.HeadCommit, null);
            TakeIn();
            return;
        }
        OnBranch();
        var tip = Store.GetFeature(Head).Tip!;
        Git.Discard(tip);
        _edited = null;
        // Something may have been waiting for the edits to be out of the way.
        Mutate("discard", "discard edits", () => 0);
    }

    // ---- the start ----------------------------------------------------------------------------------------

    private const string NotYet = "cg-init";

    /// <summary>What a new repository leaves out until somebody says otherwise.</summary>
    public const string FirstIgnores = "bin/\nobj/\nnode_modules/\n.venv/\nvenv/\n__pycache__/\n.vs/\n.idea/\n";

    /// <summary>
    /// Starts ChangeGraph's history in a git repository, which is made if there is none: the commit it starts at becomes
    /// the first release, r0, and every branch that goes on from there a feature. In a clone of a repository where
    /// somebody has done this, it starts where they did.
    /// </summary>
    public static Repository Init(string path, LanguageRegistry? languages = null, string? author = null, bool force = false, string? from = null)
    {
        var root = Path.GetFullPath(path);
        languages ??= LanguageRegistry.Default;
        var git = GitRepo.Find(root);
        var made = false;
        if (git != null && force && git.WorkDir is { } outer && !Same(outer, root)) git = null; // a repository of its own
        if (git != null && Directory.Exists(git.DataDir)) throw new CgException($"{git.WorkDir ?? git.Dir} is a ChangeGraph repository already");
        if (git != null && git.WorkDir is { } top && !Same(top, root) && !force) throw new CgException($"This folder is part of the git repository {top}; start there.");
        if (git == null)
        {
            if (WrongPlace(root) is { } why && !force) throw new CgException(why + "\nIf this really is the place, use 'cg init --force'.");
            git = GitRepo.Init(root);
            made = true;
        }
        var ignore = Path.Combine(root, ".gitignore");
        var ignored = false;
        try
        {
            if (git.HeadCommit == null && git.WorkDir != null && git.Branches().Count == 0)
            {
                if (made && !File.Exists(ignore)) { File.WriteAllText(ignore, FirstIgnores); ignored = true; }
                var tree = git.StageAll();
                var first = git.WriteCommit(tree, Array.Empty<string>(), "Start", author ?? AuthorSet);
                git.Move(new[] { (git.HeadBranch ?? "main", (string?)null, (string?)first) }, "cg init");
            }
            var repo = Make(git, languages, r => r.Begin(from, author));
            var opened = new Repository(new RepoStore(git), languages);
            opened.Notes.AddRange(repo.Notes);
            (opened.TakenOver, opened.WorkedOut) = (repo.TakenOver, repo.WorkedOut);
            using (opened.Lock("init")) { }
            return opened;
        }
        catch when (made)
        {
            try { Directory.Delete(git.Dir, recursive: true); if (ignored) File.Delete(ignore); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a git repository is no harm */ }
            throw;
        }
    }

    private void Begin(string? from, string? author)
    {
        var start = StartTag(Git);
        string first;
        if (start != null && from == null) first = start.Commit;
        else if (from != null) first = Git.Resolve(from) ?? throw new CgException($"There is no commit, branch or tag '{from}'");
        else first = FirstCommit();
        var name = start != null && from == null ? start.Name : Git.TagIds().ContainsKey("r0") ? "cg-r0" : "r0";
        var commit = Git.Commit(first);

        var before = Store.CaptureRefs();
        var changes = OfferedStart(first);
        if (changes != null) TakenOver++; else WorkedOut++;
        changes ??= StartingChanges(first);
        foreach (var c in changes) Store.SaveChange(c);
        var ids = changes.Select(c => c.Id).ToList();
        var snap = _materializer.Build(ids);
        var release = new Release
        {
            Name = name, ChangeSet = ids.Order(StringComparer.Ordinal).ToList(), Commit = first, Created = commit.Time.ToUniversalTime(),
        };
        release.Tag = start != null && from == null ? Git.TagIds()[start.Name] : Git.WriteTag(name, first, ReleaseMessage(release, false), NextTime());
        Store.SaveRelease(release);
        Store.SaveCommit(first, new KnownCommit { Base = name });
        if (Different(snap, Git.FilesOf(first)) is { Count: > 0 } differ) throw new CgException($"{differ[0]} does not come out as it is; please report this file");
        Git.IndexHistory();
        // Also when no branch can be read: everyone finds the start by this tag.
        if (Git.TagIds().GetValueOrDefault(name) != release.Tag) Git.Move([("refs/tags/" + name, Git.TagIds().GetValueOrDefault(name), release.Tag)], "cg: init");
        Store.AppendOperation("init", $"import {changes.Count} changes as release {name}", before, Store.CaptureRefs(), author ?? DefaultAuthor);
    }

    /// <summary>Everything else goes on top of these, also commits that were made before and rebased: they have no time of their own.</summary>
    private List<Change> StartingChanges(string first)
        => Git.Commit(first) is var commit ? _recorder.Plan(new Snapshot(), Git.FilesOf(first), "(import)", ImportIntent, commit.Author, DateTimeOffset.UnixEpoch, seed: "start " + first) : new();

    private const string ImportIntent = "initial import";

    /// <summary>The most commits of a branch that are read when ChangeGraph starts in a repository that is there already.</summary>
    private const int FarBack = 200;

    /// <summary>
    /// Where to start: at the commit that is checked out, or further back where a branch split off that is still worked
    /// on, so that the branches can be told apart. One that split off long ago does not count.
    /// </summary>
    private string FirstCommit()
    {
        var tips = FeatureBranches().Values.Select(b => b.Commit).Distinct().ToList();
        var first = Git.HeadCommit ?? tips.FirstOrDefault() ?? throw new CgException("This git repository has no commits yet");
        foreach (var tip in tips)
        {
            if (Git.Split(first, tip) is not { } split || split == first) continue;
            if (tips.All(t => Git.CountSince(split, t, FarBack + 1) <= FarBack)) first = split;
        }
        return first;
    }
}

using System.Text.Json;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Engine;

/// <summary>
/// What cg works out from a commit is the same for everyone, so it is enough that one does: it goes along with the
/// commit, and whoever gets both only checks that the changes are this commit's and give exactly its files. What does
/// not come along, or does not come out right, is worked out as ever.
/// </summary>
public sealed partial class Repository
{
    /// <summary>How many commits were read from what came with them, and how many had to be worked out.</summary>
    public int TakenOver { get; private set; }
    public int WorkedOut { get; private set; }

    private Offers? _offers;
    private Offers Offers_ => _offers ??= new Offers(Git.Dir);

    private void CloseOffers()
    {
        _offers?.Tidy(id => Store.Packs.Has(id));
        _offers = null;
    }

    // ---- taking what others have worked out ---------------------------------------------------------------

    private List<Change>? Offered(string id, GitCommitInfo commit, List<string> parents)
    {
        if (Known(id) is not { Base.Length: > 0 } known || !Store.HasRelease(known.Base)) return null;
        var set = new HashSet<string>();
        if (known.From != null)
        {
            if (!parents.Contains(known.From) || StandsFor(known.From) is var old && old.Base != known.Base) return null;
            set.UnionWith(old.Changes);
            set.ExceptWith(known.Removed);
        }
        set.UnionWith(known.Added);
        set.ExceptWith(Store.GetRelease(known.Base).ChangeSet);
        var seed = SeedOf(commit);
        var rounds = Enumerable.Range(0, Rounds).Select(r => seed + "\n" + r).ToList();
        var group = Ids.Of('g', rounds[0]);
        for (var again = false; ; again = true)
        {
            var others = false;
            var fresh = set.Where(c => !Store.HasChange(c)).ToList();
            var ok = Taking(fresh, Whole((known.Base, set)), id, c =>
            {
                var round = rounds.FindIndex(r => c.NameFrom(r) == c.Id);
                if (round < 0) return !(others = true); // it may be another commit's, which has not been read yet
                var time = commit.Time.ToUniversalTime().AddMilliseconds(100 * round);
                return c.Group == group && c.Author == commit.Author && c.Intent == IntentOf(commit) && c.Time >= time && c.Time < time.AddMilliseconds(100);
            });
            if (ok) break;
            if (!others || again) return null;
            if (_readingOthers) throw new CannotRead("it names changes of a branch that comes later");
            ReadOthers();
        }
        Remember(id, known.Base, set, parents[0]);
        return set.Select(Store.GetChange).Where(c => c.Group == group).OrderBy(c => c.Time).ToList();
    }

    /// <summary>The changes a new history starts with, when somebody has sent them.</summary>
    private List<Change>? OfferedStart(string first)
    {
        try
        {
            if (Known(first) is not { Base: "", Added.Count: > 0 } known) return null;
            RepoStore.Progress?.Invoke("taking over what the first release consists of");
            var commit = Git.Commit(first);
            var seed = "start " + first;
            var group = Ids.Of('g', seed);
            var ids = known.Added.Distinct().ToList();
            return Taking(ids, ids.ToHashSet(), first, c => c.Id == c.NameFrom(seed) && c.Group == group && c.Author == commit.Author && c.Intent == ImportIntent
                                                            && c.Time >= DateTimeOffset.UnixEpoch && c.Time < DateTimeOffset.UnixEpoch.AddDays(1))
                ? ids.Select(Store.GetChange).OrderBy(c => c.Time).ToList() : null;
        }
        finally
        {
            _offers?.Dispose();
            _offers = null;
        }
    }

    private KnownCommit? Known(string id) => Unpacked<KnownCommit>(Offers_.Get(id, PackKind.Commit)) is { Base: not null, Added: not null, Removed: not null } known && known.Added.Concat(known.Removed).All(IsId) ? known : null;

    /// <summary>Whether this can be the id of a change.</summary>
    private static bool IsId(string? id) => id is { Length: > 1 and < 32 } && id.All(char.IsAsciiLetterOrDigit);

    private static T? Unpacked<T>(byte[]? json) where T : class
    {
        try { return json == null ? null : Json.Unpack<T>(json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Puts offered changes into the store and keeps them if, with the others, they give the commit's files.</summary>
    private bool Taking(List<string> fresh, HashSet<string> whole, string commit, Func<Change, bool> belongs)
    {
        var taken = new List<string>();
        try
        {
            foreach (var id in fresh)
            {
                if (Unpacked<Change>(Offers_.Get(id, PackKind.Change, PackKind.Resolution)) is not { } c || c.Id != id || c.Ops == null || c.Deps == null || !belongs(c)) return Not();
                foreach (var text in TextsOf(c).Where(t => !Store.Objects.Has(t)))
                {
                    if (text.Length != 64 || Offers_.Get(text, PackKind.Object) is not { } plain) return Not();
                    Store.Packs.Add(text, PackKind.Object, plain);
                }
                taken.Add(id);
                Store.SaveChange(c);
            }
            // The files are what counts: whatever else it says, a commit never turns into other files than it has.
            return whole.All(Store.HasChange) && Different(_materializer.Build(whole), Git.FilesOf(commit)).Count == 0 || Not();
        }
        // Somebody else made these: whatever is wrong with them, the commit can still be read.
        catch (Exception e) when (e is not (OutOfMemoryException or IOException or UnauthorizedAccessException)) { return Not(); }

        bool Not()
        {
            _materializer.Forget(whole);
            foreach (var id in taken) { Store.Packs.Drop(id); Store.ForgetChange(id); }
            return false;
        }
    }

    private static IEnumerable<string> TextsOf(Change c) => c.Ops.SelectMany(o => new[] { o.Before, o.After }).OfType<string>().Distinct();

    // ---- giving it to others ------------------------------------------------------------------------------

    /// <summary>Which of these commits, changes and texts are not here.</summary>
    public List<string> Lacks(IEnumerable<string> ids) => ids.Where(id => id != ObjectStore.Empty && !Store.Packs.Has(id)).ToList();

    /// <summary>Writes these commits, changes and texts into one file, those that are here.</summary>
    public string PackUp(IEnumerable<string> ids, string folder)
        => Storage.Pack.Write(folder, ids.Distinct().Select(id => id == Root
            ? Storage.Pack.Make(id, PackKind.Commit, Json.Pack(new KnownCommit { Added = Store.AllReleases().First(r => r.Commit == id).ChangeSet }))
            : Store.Packs.Entry(id)).OfType<Pack.Entry>());

    /// <summary>The same in as many files as it takes for none to be much bigger than this.</summary>
    public IEnumerable<string> PackUp(IReadOnlyCollection<string> ids, string folder, long most)
    {
        var (these, size) = (new List<string>(), 0L);
        foreach (var id in ids.Distinct())
        {
            var bytes = id == Root ? 0 : Store.Packs.Size(id);
            if (these.Count > 0 && size + bytes > most)
            {
                yield return PackUp(these, folder);
                (these, size) = (new(), 0);
            }
            these.Add(id);
            size += bytes;
        }
        if (these.Count > 0) yield return PackUp(these, folder);
    }

    /// <summary>The features that have a branch in another repository, as of the last fetch or push.</summary>
    public List<string> FeaturesOf(string remote)
        => Git.RemoteBranches().Keys.Where(b => b.StartsWith(remote + "/", StringComparison.Ordinal)).Select(NameOfRemote).Where(b => b is not (LatestBranch or "HEAD")).Select(b => FeatureOf(b).Name).Order(StringComparer.Ordinal).ToList();

    /// <summary>The commit ChangeGraph's history starts at.</summary>
    public string Start => Root;

    /// <summary>
    /// The commits that led to these, the changes of each and the texts in them that somebody else does not have yet.
    /// They are asked about in lots: who knows a commit knows all before it.
    /// </summary>
    public List<string> WhatIsLacking(IEnumerable<string> tips, Func<List<string>, List<string>> ask)
    {
        var commits = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var on = tips.ToHashSet(StringComparer.Ordinal);
        var front = new Queue<string>(on.Where(seen.Add));
        for (var lot = 64; front.Count > 0; lot = Math.Min(lot * 4, 16384))
        {
            var these = new List<string>();
            while (these.Count < lot && front.TryDequeue(out var id))
            {
                if (!Git.Has(id) || !IsSinceRoot(id) || !Store.KnowsCommit(id)) continue;
                these.Add(id);
                foreach (var p in Git.Commit(id).Parents) if (seen.Add(p)) front.Enqueue(p);
            }
            var lacking = these.Count == 0 ? new() : ask(these);
            commits.AddRange(lacking);
            // What is left of the line of a commit that is known there is known there, too.
            on.UnionWith(lacking.SelectMany(c => Git.Commit(c).Parents));
            front = new Queue<string>(front.Where(on.Contains));
        }
        // A release says itself what is in it; the first one does not.
        var all = commits.Where(c => c == Root || Store.GetCommit(c) is { } k && (k.Added.Count > 0 || k.From != null || Store.GetRelease(k.Base).Commit != c)).ToList();
        var changes = Asked(all.SelectMany(c => c == Root ? Store.AllReleases().First(r => r.Commit == c).ChangeSet : Store.GetCommit(c)!.Added), ask);
        var texts = Asked(changes.Select(Store.GetChange).SelectMany(TextsOf).Where(t => t != ObjectStore.Empty), ask);
        return all.Concat(changes).Concat(texts).ToList();
    }

    private static List<string> Asked(IEnumerable<string> ids, Func<List<string>, List<string>> ask) => ids.Distinct().ToList() is { Count: > 0 } list ? ask(list) : new();

    // ---- getting it from others ---------------------------------------------------------------------------

    /// <summary>
    /// Gets what goes with the commits that were fetched and not read yet. It is only laid ready: the next command that
    /// reads them checks and uses it. Nothing here needs ChangeGraph to have been started.
    /// </summary>
    /// <param name="get">Writes a pack of these entries to a file, as far as they are there.</param>
    /// <returns>How many commits somebody else has worked out already.</returns>
    public static int Bring(GitRepo git, Action<List<string>, string> get)
    {
        var repo = Directory.Exists(git.DataDir) ? new Repository(new RepoStore(git), Syntax.LanguageRegistry.Default) : null;
        try
        {
            var root = repo?.Root ?? StartTag(git)?.Commit;
            if (root == null) return 0;
            var known = repo?.Store.Packs;
            var todo = new Queue<string>(git.Branches().Values.Concat(git.RemoteBranches().Values).Concat(git.TagList().Where(t => t.Message != null && Said(t.Message, ReleaseLine).Count == 1).Select(t => t.Commit)).Distinct());
            var seen = todo.ToHashSet(StringComparer.Ordinal);
            var commits = new List<string>();
            while (todo.TryDequeue(out var id))
            {
                if (known != null && known.Has(id) || id != root && !git.IsAncestor(root, id)) continue;
                commits.Add(id);
                if (id != root) foreach (var p in git.Commit(id).Parents) if (seen.Add(p)) todo.Enqueue(p);
            }
            if (commits.Count == 0) return 0;
            List<byte[]> Get(IEnumerable<string> ids, Func<PackKind, bool> kinds)
            {
                var list = ids.Distinct().Where(i => i != ObjectStore.Empty && (known == null || !known.Has(i))).ToList();
                if (list.Count == 0) return new();
                var file = Offers.NewFile(git.Dir);
                try
                {
                    get(list, file);
                    List<byte[]> read;
                    using (var pack = new Pack(file)) read = Enumerable.Range(0, pack.Count).Where(i => kinds(pack.Kind(i))).Select(pack.Read).ToList();
                    Offers.Add(git.Dir, file);
                    return read;
                }
                finally { File.Delete(file); }
            }
            var found = Get(commits, k => k == PackKind.Commit);
            var changes = Get(found.Select(Unpacked<KnownCommit>).SelectMany(k => k?.Added ?? []), k => k is PackKind.Change or PackKind.Resolution);
            Get(changes.Select(Unpacked<Change>).SelectMany(c => c?.Ops == null ? [] : TextsOf(c)).Where(t => t.Length == 64), _ => false);
            return found.Count;
        }
        finally { repo?.Store.Close(); }
    }

    /// <summary>
    /// Reads the others' branches also where there is one of the same name here, if somebody has sent what they stand
    /// for: whoever merges them has it then.
    /// </summary>
    public void ReadAhead()
    {
        var tips = Git.RemoteBranches().Where(b => NameOfRemote(b.Key) is not (LatestBranch or "HEAD") && !Store.KnowsCommit(b.Value)).ToList();
        if (tips.Count == 0) return;
        using var _ = Lock("fetch");
        foreach (var (branch, tip) in tips)
            if (Known(tip) != null)
                try { Learn(tip, FeatureOf(NameOfRemote(branch)).Name); }
                catch (Exception e) when (e is CannotRead or CgException) { /* told when it is merged */ }
        CloseOffers();
        if (_heard.Values.Any(d => !Store.GetDecisions().Known.Contains(d.Id)))
        {
            var news = new List<string>();
            Mutate("git", () => string.Join("; ", news), () => { news.AddRange(Learn(_heard.Values).Select(News)); return 0; });
        }
        _heard.Clear();
    }

    /// <summary>Takes in a pack that somebody sent, until its commits are read.</summary>
    public static void Offer(string gitDir, string file) => Offers.Add(gitDir, file);
    public static string FileForOffer(string gitDir) => Offers.NewFile(gitDir);
}

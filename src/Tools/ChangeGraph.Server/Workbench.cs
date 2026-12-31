using System.Diagnostics;
using System.Threading.Channels;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace ChangeGraph.Server;

public sealed record FeatureRow(string Name, string Branch, string? Parent, string? Base, int Changes, string Author, DateTimeOffset When, string Last, string Commit, IReadOnlyList<string> ReleasedIn, bool Newer, IReadOnlyList<string> Needs, int Revoked);
public sealed record ReleaseRow(string Name, string? Base, DateTimeOffset When, string Commit, IReadOnlyList<string> Features, int Conflicts, IReadOnlyList<string> Along, bool Latest, IReadOnlyList<string> With);
public sealed record Finding(string Kind, IReadOnlyList<string> Features, string Text)
{
    /// <summary>What a break is called, or the decision that accepted it; and what was said then.</summary>
    public string? Id { get; init; }
    public string? Note { get; init; }
}

/// <param name="Phase">"empty", "unstarted" or "ready".</param>
/// <param name="TakenOver">Commits that came with what they stand for, so that nothing had to be worked out here; WorkedOut: the others.</param>
/// <param name="Checking">The features have moved since the findings were made; they are being checked again.</param>
public sealed record State(string Phase, string Name, IReadOnlyList<FeatureRow> Features, IReadOnlyList<ReleaseRow> Releases, IReadOnlyList<Finding> Findings, bool Checking, IReadOnlyList<string> Notes, double? CheckSeconds, string? Error, int TakenOver, int WorkedOut);

public sealed record Along(string Name, IReadOnlyList<string> NeededBy, bool Updated);

/// <param name="Along">Features that come along because others need them.</param>
/// <param name="Without">What the latest release has and this one would not.</param>
/// <param name="Added">What each feature adds, by recordings.</param>
/// <param name="Pinned">Features that stop at a recording.</param>
/// <param name="Behind">Features that have more than what is in it.</param>
/// <param name="Waiting">What another repository has of these features and this one does not.</param>
/// <param name="LeftOut">Releases beside the line that have something this one would not.</param>
public sealed record Trial(string On, int Changes, int Files, IReadOnlyList<AddedWork> Added, IReadOnlyList<PinnedWork> Pinned, IReadOnlyList<BehindWork> Behind, IReadOnlyList<WaitingWork> Waiting, IReadOnlyList<MissingFix> LeftOut, IReadOnlyList<Along> Along, IReadOnlyList<string> Without, IReadOnlyList<Finding> Findings);

/// <summary>
/// Reads what is pushed and keeps what the page shows. One thing at a time touches the repository; the page is never
/// kept waiting for that, it shows what was known last.
/// </summary>
public sealed class Workbench : BackgroundService
{
    private readonly string _path;
    private readonly ILogger<Workbench> _log;
    private readonly SemaphoreSlim _one = new(1);
    private readonly Channel<int> _news = Channel.CreateBounded<int>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private volatile State _state;

    public Workbench(string path, ILogger<Workbench> log)
    {
        (_path, _log) = (path, log);
        _state = new State("empty", Path.GetFileName(path), [], [], [], true, [], null, null, 0, 0);
        News();
    }

    public State State => _state;

    /// <summary>Something was pushed.</summary>
    public void News() => _news.Writer.TryWrite(0);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        await foreach (var _ in _news.Reader.ReadAllAsync(stop))
            try
            {
                await Alone(Look);
                _moved = false;
                // Nobody who pushes has to wait for this.
                await Task.Run(() => { if (_state.Phase == "ready") With(repo => { Judge(repo); return 0; }); }, stop);
                await Alone(() => { GitRepo.Open(_path).Tidy(); });
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Something was pushed or released while the features were being compared: once more.
                if (_moved) { News(); continue; }
                _log.LogError(e, "reading the repository");
                Now(s => s with { Checking = false, Error = e.Message });
            }
    }

    private async Task<T> Alone<T>(Func<T> work)
    {
        await _one.WaitAsync();
        try { return await Task.Run(work); }
        finally { _one.Release(); }
    }

    private Task Alone(Action work) => Alone(() => { work(); return 0; });

    private T With<T>(Func<Repository, T> work)
    {
        var clock = Stopwatch.StartNew();
        var repo = Repository.Open(_path);
        try
        {
            Count(repo, clock.Elapsed);
            return work(repo);
        }
        finally { repo.Store.Close(); }
    }

    /// <summary>What reading the pushed commits took.</summary>
    private void Count(Repository repo, TimeSpan took)
    {
        if (repo.TakenOver + repo.WorkedOut == 0) return;
        _log.LogInformation("read {All} commit(s) in {Seconds:0.0} s: {Sent} from what cg sent along, {Here} worked out here", repo.TakenOver + repo.WorkedOut, took.TotalSeconds, repo.TakenOver, repo.WorkedOut);
        Now(s => s with { TakenOver = s.TakenOver + repo.TakenOver, WorkedOut = s.WorkedOut + repo.WorkedOut });
    }

    private void Begin()
    {
        var clock = Stopwatch.StartNew();
        var repo = Repository.Init(_path);
        Count(repo, clock.Elapsed);
        repo.Store.Close();
    }

    private void Look()
    {
        var git = GitRepo.Open(_path);
        git.ChooseDefaultBranch();
        if (!Directory.Exists(git.DataDir))
        {
            if (git.Branches().Count == 0) { Now(s => s with { Phase = "empty", Checking = false }); return; }
            // Whoever pushed has started it already: the tag says where. Otherwise somebody has to say so.
            if (!Repository.IsStarted(git)) { Now(s => s with { Phase = "unstarted", Checking = false }); return; }
            Begin();
        }
        With(repo => { Show(repo); return 0; });
    }

    private volatile bool _moved;

    private void Now(Func<State, State> next) { lock (_news) _state = next(_state); }

    private void Show(Repository repo)
    {
        var releases = repo.Store.AllReleases().ToList();
        var released = releases.SelectMany(r => r.ChangeSet).ToHashSet();
        var newest = repo.LatestRelease();
        var marks = repo.Store.GetStatus().Changes;
        var rows = repo.Store.AllFeatures().Select(f =>
        {
            var tip = repo.Git.Commit(f.Tip!);
            var own = f.Changes.ToHashSet();
            var latest = own.Count > 0 ? own.Select(repo.Store.GetChange).MaxBy(c => c.Time) : null;
            return new FeatureRow(f.Name, f.Branch, f.Parent, f.BaseRelease, own.Count, latest?.Author ?? tip.Author, latest?.Time ?? tip.Time, latest?.Intent ?? "", f.Tip![..9],
                releases.Where(r => r.Features.ContainsKey(f.Name)).Select(r => r.Name).ToList(), releases.LastOrDefault(r => r.Features.ContainsKey(f.Name)) != null && !own.All(released.Contains),
                f.Needs.Select(n => n.On).ToList(), own.Count(c => marks.GetValueOrDefault(c)?.State == ChangeState.Revoked));
        }).OrderByDescending(f => f.When).ToList();
        _moved = true;
        Now(s => new State("ready", s.Name, rows, releases.Select(r => new ReleaseRow(r.Name, r.On, r.Created, r.Commit[..9], r.Features.Where(f => f.Value.Selected).Select(f => (f.Value.Changes != null ? "part of /" : "/") + f.Key + (f.Value.UpTo != null ? $" up to {VersionControl.Storage.Ids.Short(f.Value.UpTo)}" : "")).ToList(), r.Conflicts.Count, r.Features.Where(f => !f.Value.Selected).Select(f => f.Key).ToList(), r.Name == newest, r.With ?? [])).Reverse().ToList(),
            s.Findings, true, s.Notes.Concat(repo.Notes).Distinct().TakeLast(5).ToList(), s.CheckSeconds, null, s.TakenOver, s.WorkedOut));
    }

    private string _judged = "";
    private readonly object _judging = new();

    /// <summary>Checks all features against each other, if any has moved.</summary>
    private void Judge(Repository repo)
    {
        lock (_judging)
        {
            var features = repo.Store.AllFeatures().ToList();
            var at = string.Join(" ", features.Select(f => f.Name + f.Tip + f.BaseRelease).Concat(repo.Store.GetDecisions().Known));
            if (at != _judged)
            {
                var clock = Stopwatch.StartNew();
                var report = repo.FeatureCheck();
                var found = Findings(repo, report.Conflicts, report.Breaks.Select(b => (b.User, b.By, b.ToString())), report.Shared, report.Skipped);
                var named = report.Breaks.GroupBy(b => b.ToString()).ToDictionary(g => g.Key, g => g.First());
                found = found.Select(f => f.Kind == "break" && named.TryGetValue(f.Text, out var b) ? f with { Id = b.Id, Note = b.Was is { } was ? $"{was.Author} accepted this ({was.Reason}), but the code has changed since." : null } : f)
                    .Concat(report.Accepted.Select(a => new Finding("accepted", [], a.Break.ToString()) { Id = a.By.Id, Note = $"{a.By.Author}: {a.By.Reason}" })).ToList();
                Now(s => s with { Findings = found, CheckSeconds = clock.Elapsed.TotalSeconds });
                _judged = at;
            }
        }
        Now(s => s with { Checking = false });
    }

    private static List<Finding> Findings(Repository repo, IEnumerable<ConflictInfo> conflicts, IEnumerable<(string? User, Change? By, string Text)> breaks, IEnumerable<SharedEdit> shared, string? skipped)
    {
        var features = repo.Store.AllFeatures().ToList();
        List<string> Holders(string change) => features.Where(f => f.Changes.Contains(change)).Select(f => f.Name).ToList();
        var found = new List<Finding>();
        foreach (var c in conflicts) found.Add(new("conflict", Holders(c.ChangeA).Concat(Holders(c.ChangeB)).Distinct().ToList(), $"{c.Path}: {c.Name} was changed differently"));
        foreach (var (user, by, text) in breaks) found.Add(new("break", new[] { user }.Concat(by != null ? Holders(by.Id) : new List<string>()).OfType<string>().Distinct().ToList(), text));
        foreach (var s in shared) found.Add(new("shared", s.Features.ToList(), s.At + ": changed by both, and combined"));
        if (skipped != null) found.Add(new("break", [], skipped));
        return found;
    }

    public Task Start() => Alone(() =>
    {
        var git = GitRepo.Open(_path);
        if (Directory.Exists(git.DataDir)) return;
        Begin();
        Look();
    });

    public Task<Trial> Try(string[] features, string? on, string[]? changes = null, string[]? with = null) => Alone(() => With(repo =>
    {
        var r = repo.TrialRelease(features.Select(f => "/" + f).ToList(), on, changes, with);
        return new Trial(r.Release.On!, r.Release.ChangeSet.Count, r.Snapshot.Files.Count, r.Added, r.Pinned, r.Behind, r.Waiting, r.LeftOut, r.Along.Select(a => new Along(a.Name, a.NeededBy, r.Updated.Contains(a.Name))).ToList(), r.Without,
            Findings(repo, r.Release.Conflicts, (r.Warnings ?? []).Except(r.LeftOut.Select(l => l.ToString())).Except(r.Waiting.Select(w => w.ToString())).Select(w => ((string?)null, (Change?)null, w)), [], null).Concat((r.Marked ?? []).Select(m => new Finding("marked", [], m))).ToList());
    }));

    /// <summary>Somebody says that a break is none, or takes that back.</summary>
    public Task Decide(string id, string who, string why, bool back) => Alone(() => With(repo =>
    {
        if (back) repo.TakeBack(id, why, who); else repo.AcceptBreak(id, why, who);
        Show(repo);
        Judge(repo);
        return 0;
    }));

    public Task Release(string name, string[] features, string? on, bool latest, string[]? changes = null, string[]? with = null) => Alone(() => With(repo =>
    {
        repo.ReleaseCreate(name, features.Select(f => "/" + f).ToList(), on, latest: latest, changes: changes, with: with);
        Show(repo);
        Judge(repo);
        return 0;
    }));

    // ---- for cg itself ------------------------------------------------------------------------------------

    private T Quick<T>(Func<Repository, T> work)
    {
        // Only looks at what has been read, and does not wait for anything.
        var repo = Repository.Open(_path, asItIs: true);
        try { return work(repo); }
        finally { repo.Store.Close(); }
    }

    private bool HasBegun => Directory.Exists(GitRepo.Open(_path).DataDir);

    /// <summary>The commit that history starts at here, if it has begun.</summary>
    public string? Beginning => HasBegun ? Quick(r => r.Start) : null;

    public List<string> Lacks(List<string> ids) => HasBegun ? Quick(r => r.Lacks(ids)) : ids;

    public Stream PackUp(List<string> ids)
        => Quick(r => new FileStream(r.PackUp(ids, Path.Combine(r.Store.CacheDir, "send")), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.DeleteOnClose));

    public async Task Offer(Stream pack, CancellationToken stop)
    {
        var dir = GitRepo.Open(_path).Dir;
        var file = Repository.FileForOffer(dir);
        try
        {
            await using (var to = File.Create(file)) await pack.CopyToAsync(to, stop);
            try { Repository.Offer(dir, file); }
            catch (InvalidDataException e) { throw new CgException("this is not a whole pack: " + e.Message); }
        }
        finally { File.Delete(file); }
    }

    public static string NameOf(SharedMarks marks) => "\"" + Hashing.Sha256(Json.Pack(marks)) + "\"";

    private T Ready<T>(Func<Repository, T> work)
    {
        // What was pushed a moment ago counts.
        if (!HasBegun) Look();
        return HasBegun ? With(work) : throw new CgException("the history has not begun here");
    }

    public Task<SharedMarks> Marks() => Alone(() => Ready(r => r.Marks()));

    public Task<List<string>> Notes() => Alone(() => Ready(r => r.NotesToShare()));
    public Task<byte[]?> Note(string id) => Alone(() => Ready(r => r.NoteToSend(id)));

    public Task AddNote(byte[] note)
        => Repository.ReadNote(note) is { } whole ? Alone(() => Ready(r => r.LearnNotes([whole]))) : throw new CgException("That is not a note that this version of cg understands");

    /// <summary>Replaces the marks if they are still called what whoever sends these has seen.</summary>
    public Task<SharedMarks?> SetMarks(string seen, SharedMarks marks) => Alone(() => Ready(r => r.Together("sync", () =>
    {
        if (NameOf(r.Marks()) != seen) return null;
        r.SetMarks(marks, "others");
        Show(r);
        News();
        return r.Marks();
    })));
}

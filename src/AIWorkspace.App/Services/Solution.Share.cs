using System.Net.Http;
using System.Text.Json;
using ChangeGraph.Engine;
using ChangeGraph.Git;
using ChangeGraph.Git.Transfer;
using ChangeGraph.Model;
using ChangeGraph.Share;
using ChangeGraph.Storage;

namespace AIWorkspace.App.Services;

/// <summary>main on GitHub has commits that didn't come from spaice.</summary>
/// <param name="items">What they are, the latest first.</param>
public sealed class OutsideChangesException(List<string> items) : Exception("main on GitHub has commits that weren't made by spaice.")
{
    public List<string> Items { get; } = items;
}

/// <param name="Branches">The features' branches that are on GitHub now.</param>
/// <param name="News">How many of them moved there.</param>
/// <param name="Note">What went less well, though the branches are there.</param>
public sealed record Sent(List<string> Branches, int News, string? Note);

/// <summary>What a release would hold, put together without making it.</summary>
/// <param name="Conflicts">What two of its features changed at once: it can't be made until that is resolved.</param>
/// <param name="Warnings">What doesn't fit together, or may be missing.</param>
/// <param name="Files">How many files it has.</param>
public sealed record ReleaseTrial(List<string> Conflicts, List<string> Warnings, int Files);

/// <summary>Releases, and the project's GitHub repository.</summary>
public sealed partial class Solution
{
    private const string Origin = "origin";

    // ---------- the GitHub repository ----------

    /// <summary>The address the folder's repository is pushed to, or null.</summary>
    public string? Remote => Cached("remote", r => r.Git.RemoteNames().Contains(Origin) ? r.Git.ShownAddressOf(Origin) : "") is { Length: > 0 } url ? url : null;

    /// <summary>Connects the repository to a git remote as "origin", replacing an earlier one.</summary>
    public void SetRemote(string? url)
        => Change(r =>
        {
            var had = r.Git.RemoteNames().Contains(Origin);
            url = url?.Trim();
            if (had && r.Git.AddressOf(Origin) == url) return;
            // Another address is another repository: what was known of the old one's branches goes.
            if (had) r.Git.RemoveRemote(Origin);
            if (url is { Length: > 0 }) r.Git.AddRemote(Origin, url);
            if (had) r.Together("git", () => 0);
        });

    private static TransferWays Ways(ILogins logins, Action<long>? progress = null) => new(logins, null, progress);

    private static bool Fails(Exception e)
        => e is CgException or HttpRequestException or IOException or InvalidDataException or JsonException;

    /// <summary>
    /// Clones a repository into the folder. Its features come along, and what ChangeGraph has worked out about them, when
    /// it was started there; if not, it is started here.
    /// </summary>
    public static Solution Clone(string url, string folder)
    {
        ILogins? logins = null;
        var (git, branch) = GitRepo.Clone(url, folder, g => Ways(logins = new Logins(g)));
        if (branch is null || !Repository.IsStarted(git)) return Init(folder);

        // Every feature gets a branch here, as if it had been made here.
        var here = git.Branches();
        var there = git.RemoteBranches().Where(b => b.Key.StartsWith(Origin + "/", StringComparison.Ordinal))
            .Select(b => (Name: b.Key[(Origin.Length + 1)..], b.Value)).Where(b => b.Name is not (Repository.LatestBranch or "HEAD") && !here.ContainsKey(b.Name)).ToList();
        git.Move(there.Select(b => (b.Name, (string?)null, (string?)b.Value)), "spaice: clone");
        foreach (var (name, _) in there) git.Follow(name, Origin);

        // Whoever pushed it has worked most of it out: that saves doing it again. Without it, it is worked out here.
        CgServer? server = null;
        HiddenData? data = null;
        try
        {
            server = Exchange.ServerOf(git, Origin, toPush: false, logins!);
            if (server is not null) Exchange.Bring(git, server);
            else
            {
                data = HiddenData.Of(git, Origin, toPush: false, anew: true);
                data?.Refresh(Ways(logins!));
            }
        }
        catch (Exception e) when (Fails(e)) { data = null; }
        using (server)
        {
            var solution = Init(folder);
            try
            {
                if (server is not null) Exchange.ShareMarks(solution._repo, server, Origin);
                else data?.TakeMarks(solution._repo);
            }
            catch (Exception e) when (Fails(e)) { /* the links it says are found again as work is recorded */ }
            return solution;
        }
    }

    /// <summary>Whether everything recorded in a feature is on GitHub, as of the last push.</summary>
    public bool IsPushed(string feature)
        => Feature(feature) is { } f && (f.Remote || Cached("there", r => r.Git.RemoteBranches()).GetValueOrDefault(Origin + "/" + f.Branch) == f.Tip);

    /// <summary>The branch a feature is, as git and GitHub name it.</summary>
    public string BranchOf(string feature)
        => Feature(feature) is not { } f ? feature : f.Remote ? f.Branch[(f.Branch.IndexOf('/') + 1)..] : f.Branch;

    /// <summary>
    /// Sends features' branches to GitHub, with the start they all go on from and what ChangeGraph knows about them, which
    /// it keeps there beside the branches (refs/cg/data). main goes first where there is none yet, at the original code: a
    /// new GitHub repository shows the first branch it gets. Releases stay here.
    /// </summary>
    public Sent Push(IReadOnlyList<string> features, Action<long>? progress = null)
        => Change(r =>
        {
            var logins = new Logins(r.Git);
            // Refused where main has got further, and that's right: only a release moves it.
            r.Git.Push(Origin, [("refs/heads/" + Trunk, Start(r).Commit)], Ways(logins, progress), follow: true);
            r.Git.Follow(Trunk, Origin);
            return Send(r, logins, features, Starts(r), progress);
        });

    /// <summary>
    /// Publishes a release: main becomes exactly that release, then its tag and the features it holds follow. With commits
    /// on GitHub's main that aren't here, nothing is sent (<see cref="OutsideChangesException"/>) unless
    /// <paramref name="replace"/> says to replace them.
    /// </summary>
    public Sent PublishRelease(string name, bool replace, Action<long>? progress = null)
        => Change(r =>
        {
            var logins = new Logins(r.Git);
            var release = r.Store.GetRelease(name);
            // main alone: whether it can move decides whether anything goes.
            var moved = r.Git.Push(Origin, [("refs/heads/" + Trunk, release.Commit)], Ways(logins, progress), force: replace, follow: false);
            if (moved.FirstOrDefault(m => m.No is not null) is { } no)
                throw no.No == GitRepo.NotHere ? new OutsideChangesException(OnTheirTrunk(r, release.Commit, logins)) : new CgException($"{Trunk} was refused: {no.No}");
            r.Git.Follow(Trunk, Origin);
            var features = release.Features.Keys.Where(f => !IsTrunk(f) && r.Store.HasFeature(f) && r.Store.GetFeature(f) is { Remote: false, Tip: not null }).ToList();
            return Send(r, logins, features, r.Store.AllReleases().Where(x => IsStart(x) || r.Git.IsAncestor(x.Commit, release.Commit)).ToList(), progress, latest: true);
        });

    /// <summary>The commits on GitHub's main that aren't in a release here, the latest first.</summary>
    private List<string> OnTheirTrunk(Repository r, string ours, ILogins logins)
    {
        r.Git.Fetch(Origin, Ways(logins));
        r.Together("git", () => 0);
        if (r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + Trunk) is not { } theirs) return [];
        var mine = r.Git.History(ours).ToHashSet(StringComparer.Ordinal);
        return r.Git.History(theirs).Where(c => !mine.Contains(c)).Select(r.Git.Commit).Select(c => $"{c.Subject} ({c.Author}, {c.Time.LocalDateTime:d MMM yyyy})").ToList();
    }

    private static Sent Send(Repository r, ILogins logins, IReadOnlyList<string> names, List<Release> releases, Action<long>? progress, bool latest = false)
    {
        var git = r.Git;
        var features = names.Select(r.Store.GetFeature).Where(f => f is { Remote: false, Tip: not null }).ToList();
        var tags = git.TagIds();
        var orders = features.Select(f => ("refs/heads/" + f.Branch, f.Tip))
            .Concat(releases.Where(x => tags.ContainsKey(x.Name)).Select(x => ("refs/tags/" + x.Name, (string?)tags[x.Name]))).ToList();
        using var server = Exchange.ServerOf(git, Origin, toPush: true, logins);
        string? note = null;
        void Try(Action share)
        {
            try { share(); }
            catch (Exception e) when (Fails(e)) { note = "What ChangeGraph knows about them wasn't sent along: " + e.Message.Split('\n')[0]; }
        }
        var ownStart = server is null || (server.Start ?? r.Start) == r.Start;
        if (server is not null && ownStart) Try(() => Exchange.Offer(r, server, features.Select(f => f.Tip!)));
        // A cg-server moves the newest release's branch itself.
        if (latest && server is null && git.Branches().TryGetValue(Repository.LatestBranch, out var newest)) orders.Add(("refs/heads/" + Repository.LatestBranch, newest));

        string? held = null;
        var moved = git.Push(Origin, orders, Ways(logins, progress), hidden: id => held = id);
        var refused = moved.Where(m => m.No is not null).ToList();
        var there = features.Where(f => refused.All(m => m.Ref != "refs/heads/" + f.Branch)).ToList();
        foreach (var f in there) git.Follow(f.Branch, Origin);
        if (server is not null && ownStart) Try(() => Exchange.ShareMarks(r, server, Origin));
        else if (server is null && HiddenData.Of(git, Origin, toPush: true) is { } data)
            Try(() =>
            {
                if (data.Send(r, there.Select(f => f.Tip!).Concat(releases.Select(x => x.Commit)), Ways(logins, progress), held).No is { } why)
                    note = "What ChangeGraph knows about them wasn't sent along: " + why;
            });
        git.Tidy();
        if (refused.Count > 0)
            throw new CgException((there.Count > 0 ? "The rest is there, but " : "") + string.Join("; ", refused.Select(m =>
                (m.IsTag ? $"the release {m.Name}" : features.Find(f => f.Branch == m.Name) is { } f ? "/" + f.Name : m.Name) + " was refused: "
                + (m.No == GitRepo.NotHere ? "GitHub has commits in it that aren't here. 'cg fetch --merge --all' at the command line brings them in" : m.No))) + ".");
        return new Sent(there.Select(f => f.Branch).ToList(), moved.Count(m => m.Ref.StartsWith("refs/heads/", StringComparison.Ordinal)), note);
    }

    // ---------- releases ----------

    public bool HasRelease(string name) => Cached("releases", r => r.Store.AllReleases().ToList()).Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every release, the latest first; the original code is the last.</summary>
    public List<Release> Releases() => Cached("releases", r => r.Store.AllReleases().ToList()).OrderByDescending(x => !IsStart(x)).ThenByDescending(x => x.Created).ToList();

    /// <summary>The features whose work a release has: its own, and those of the releases it builds on.</summary>
    public List<string> Holds(string release)
    {
        var all = Releases().ToDictionary(x => x.Name, StringComparer.Ordinal);
        var held = new HashSet<string>(StringComparer.Ordinal);
        for (var at = all.GetValueOrDefault(release); at is not null; at = at.On is { } on ? all.GetValueOrDefault(on) : null)
            held.UnionWith(at.Features.Keys.Where(f => !IsTrunk(f)));
        return held.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Puts a release of these features together on the original code, or on another release, without making it.</summary>
    public ReleaseTrial Trial(IReadOnlyList<string> features, string? on = null)
        => Cached($"trial:{on}:" + string.Join(',', features), r =>
        {
            var report = r.TrialRelease(features.Select(f => "/" + f).ToList(), on ?? Start(r).Name);
            var adds = report.Added.Select(a => a.Feature).ToHashSet(StringComparer.Ordinal);
            var had = on is null ? [] : features.Where(f => !adds.Contains(f)).Select(f => $"/{f} adds nothing: {on} has all of it");
            return new ReleaseTrial(report.Release.Conflicts.Select(c => $"{c.Path}: {c.Name}, changed by {Maker(r, c.ChangeA)} and by {Maker(r, c.ChangeB)}").Distinct().ToList(),
                [.. had, .. report.Warnings ?? []], report.Snapshot.Files.Count);
        });

    private static string Maker(Repository r, string change) => r.Store.HasChange(change) ? "/" + r.Store.GetChange(change).Origin : change;

    /// <summary>
    /// Makes a release of these features and moves main to it. On the original code, nothing from an earlier release is
    /// carried over; on another release, everything that one has stays in. Its commit follows the one before, so main only goes forward. Commits made on main here by hand stay,
    /// as a feature of their own. Returns the features it holds and, if that happened, the one that keeps those commits.
    /// </summary>
    public (List<string> Features, string? Kept) Release(string name, IReadOnlyList<string> features, string? on = null)
        => Change(r =>
        {
            var back = r.Store.HasHead && r.Head == Trunk;
            if (back && r.DirtyFiles() is { Count: > 0 } edited)
                throw new CgException($"The folder is on /{Trunk}, which only holds releases, and has edits not recorded yet ({string.Join(", ", edited.Take(5))}). Start a task in a feature to take them there, or discard them.");
            foreach (var f in features) MakeLocal(r, f);
            var report = r.ReleaseCreate(name, features.Select(f => "/" + f).ToList(), on ?? Start(r).Name, latest: true);
            // The folder follows main only while it isn't on it: ChangeGraph takes a branch that moved under it for new work.
            if (back) r.Switch("/" + features[0]);
            var was = r.Git.Branches().GetValueOrDefault(Trunk);
            string? kept = null;
            if (was is not null && r.Store.AllReleases().All(x => x.Commit != was))
            {
                kept = Trunk + "-before-" + name;
                r.Git.Move([(kept, null, was)], "spaice: commits made on " + Trunk);
            }
            r.Git.Move([(Trunk, was, report.Release.Commit)], "release " + name);
            r.Together("git", () => 0);
            if (back) r.Switch("/" + Trunk);
            return (report.Release.Features.Keys.Order(StringComparer.Ordinal).ToList(), kept);
        });
}

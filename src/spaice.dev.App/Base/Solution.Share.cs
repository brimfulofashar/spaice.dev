using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Git.Transfer;
using VersionControl.Model;
using VersionControl.Share;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>main on GitHub has commits that didn't come from spaice.</summary>
/// <param name="items">What they are, the latest first.</param>
/// <param name="tip">The commit main is at there: what may be replaced, if the user says so.</param>
public sealed class OutsideChangesException(List<string> items, string tip) : Exception("main on GitHub has commits that weren't made by spaice.")
{
    public List<string> Items { get; } = items;
    public string Tip { get; } = tip;
}

/// <summary>Someone else has released meanwhile: a release here has to come after theirs.</summary>
/// <param name="theirs">Their releases, the latest first, with who made each.</param>
public sealed class OvertakenException(List<(string Name, string By)> theirs) : Exception("Someone else has released meanwhile.")
{
    public List<(string Name, string By)> Theirs { get; } = theirs;
}

/// <summary>GitHub has work in a feature that isn't here, so what is here wasn't sent.</summary>
public sealed class BehindException(string why) : Exception(why);

/// <param name="Branches">The features' branches that are on GitHub now.</param>
/// <param name="News">How many of them moved there.</param>
/// <param name="Note">What went less well, though the branches are there.</param>
public sealed record Sent(List<string> Branches, int News, string? Note);

/// <summary>What others had sent to GitHub, once it is here.</summary>
/// <param name="Made">The features that are new.</param>
/// <param name="Changed">Those that have more in them now.</param>
/// <param name="Releases">The new releases, each with who made it.</param>
/// <param name="Clashes">The features that someone here and someone there changed in the same places: they were left as they are.</param>
/// <param name="Held">The features that couldn't be changed now, each with why.</param>
/// <param name="Unread">Why what comes with the code, such as the tasks' names, isn't here, if so.</param>
public sealed record Got(List<string> Made, List<string> Changed, List<string> Releases, List<Clash> Clashes, List<string> Held, string? Unread)
{
    /// <summary>The features with tasks that others turned down, one for each task.</summary>
    public List<string> Rejected { get; init; } = [];

    public bool HasNews => Made.Count + Changed.Count + Releases.Count + Rejected.Count > 0;
}

/// <param name="New">Whether GitHub has got further since the last look.</param>
public sealed record Clash(string Feature, List<string> Files, bool New);

/// <summary>What a release would hold, put together without making it.</summary>
/// <param name="Conflicts">What two of its features changed at once: it can't be made until that is resolved.</param>
/// <param name="Warnings">What doesn't fit together, or may be missing.</param>
/// <param name="Files">How many files it has.</param>
/// <param name="Along">Features nobody ticked that come along, because the code of others turned out to use them.</param>
public sealed record ReleaseTrial(List<string> Conflicts, List<string> Warnings, int Files, List<string> Along)
{
    /// <summary>Features that could be in it and aren't: all they build on is.</summary>
    public List<string> LeftOut { get; init; } = [];
}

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
        catch (Exception e) when (Exchange.Fails(e)) { data = null; }
        using (server)
        {
            var solution = Init(folder);
            try
            {
                if (server is not null) Exchange.ShareMarks(solution._repo, server, Origin);
                else data?.TakeMarks(solution._repo);
            }
            catch (Exception e) when (Exchange.Fails(e)) { /* the links it says are found again as work is recorded */ }
            return solution;
        }
    }

    /// <summary>Whether everything recorded in a feature is on GitHub, as of the last push.</summary>
    public bool IsPushed(string feature)
        => Feature(feature) is { } f && (f.Remote || Cached("there", r => r.Git.RemoteBranches()).GetValueOrDefault(Origin + "/" + f.Branch) == f.Tip);

    /// <summary>Whether something recorded in a feature is on GitHub, though the feature here may have more.</summary>
    public bool IsThere(string feature, IReadOnlyList<Change> changes)
        => IsPushed(feature) || Feature(feature) is { } f && Cached("there:" + feature, r =>
            r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + f.Branch) is { } tip
            && ChangesAt(r, tip, r.Store.AllReleases().ToDictionary(x => x.Name, x => x.ChangeSet, StringComparer.Ordinal)) is { } had ? had : []) is var there && changes.All(c => there.Contains(c.Id));

    /// <summary>Whether anything of the project has been sent to GitHub, or come from there: the sign-in works, then.</summary>
    public bool HasMetGitHub => Remote is not null && Cached("met", r => r.Git.RemoteBranches().Keys.Any(b => b.StartsWith(Origin + "/", StringComparison.Ordinal)));

    /// <summary>
    /// Gets what others have sent to GitHub: features, releases, and what was said about tasks. A feature that both sides
    /// went on with gets the work of both, unless they changed the same places (<see cref="Got.Clashes"/>). main moves on
    /// to their releases. Nothing is sent. Others can go on with the repository while it is on its way.
    /// </summary>
    /// <param name="trunk">Whether main takes work, as in a project without features: then it gets what others did there, like any feature.</param>
    public Got Get(Action<long>? progress = null, bool trunk = false)
    {
        var had = Releases().Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
        var git = GitRepo.Open(Folder);
        var logins = new Logins(git);
        using var there = Exchange.Fetch(git, Origin, logins, Ways(logins, progress));
        return Change(r =>
        {
            r.Together("git", () => 0);
            r.ReadAhead();
            string? unread = null;
            try { there.TakeOver(r, Origin); }
            catch (Exception e) when (Exchange.Fails(e)) { unread = e.Message.Split('\n')[0]; }

            var moved = there.Moved.Where(m => m is { IsTag: false, No: null, To: not null }).Select(m => (Branch: m.Name[(m.Name.IndexOf('/') + 1)..], New: m.From is null)).ToDictionary(m => m.Branch, m => m.New, StringComparer.Ordinal);
            var (joined, clashes, held) = (new HashSet<string>(StringComparer.Ordinal), new List<Clash>(), new List<string>());
            foreach (var (f, tip, _) in r.Behind(Origin).Where(b => trunk || !IsTrunk(b.Feature.Name)).ToList())
                try
                {
                    if (r.Join(f.Name, tip, "GitHub", clean: true) is not { } result) continue;
                    if (result.Conflicts.Count > 0) clashes.Add(new Clash(f.Name, result.Conflicts, moved.ContainsKey(f.Branch)));
                    else joined.Add(f.Name);
                }
                catch (CgException e) { held.Add($"/{f.Name}: {e.Message}"); }
            if (!trunk) FollowTrunk(r);

            // By branch, as GitHub has them: only what is a feature here counts.
            var features = r.Store.AllFeatures().Where(f => (trunk || !IsTrunk(f.Name)) && f.Tip is not null)
                .Select(f => (f.Name, f.Remote, Branch: f.Remote ? f.Branch[(f.Branch.IndexOf('/') + 1)..] : f.Branch)).ToList();
            return new Got(
                features.Where(f => f.Remote && moved.GetValueOrDefault(f.Branch)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList(),
                features.Where(f => f.Remote ? moved.TryGetValue(f.Branch, out var made) && !made : joined.Contains(f.Name)).Select(f => f.Name).Order(StringComparer.Ordinal).ToList(),
                r.Store.AllReleases().Where(x => !had.Contains(x.Name)).OrderByDescending(x => x.Created).Select(x => $"{x.Name} by {r.Git.Commit(x.Commit).Author}").ToList(),
                clashes, held, unread);
        });
    }

    /// <summary>
    /// Brings what GitHub has of a feature into it, also where someone here changed the same places: both versions are in
    /// those files then, between marks. Returns the files.
    /// </summary>
    public List<string> TakeBoth(string feature)
        => Change(r => r.Behind(Origin).FirstOrDefault(b => b.Feature.Name == feature) is { Tip: { } tip } ? r.Join(feature, tip, "GitHub")?.Conflicts ?? [] : []);

    /// <summary>Moves main on to the latest release that is on GitHub's, when it only has to go forward for that.</summary>
    private void FollowTrunk(Repository r)
    {
        if (r.Git.Branches().GetValueOrDefault(Trunk) is not { } mine || r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + Trunk) is not { } theirs) return;
        if (mine == theirs || !r.Git.IsAncestor(mine, theirs)) return;
        if (TheirLatest(r) is not { } last || last.Commit == mine || !r.Git.IsAncestor(mine, last.Commit)) return;
        // Edits made in the folder by hand stay: main follows the next time.
        if (r.Store.HasHead && r.Head == Trunk && r.DirtyFiles().Count > 0) return;
        MoveTrunk(r, mine, last.Commit, "release " + last.Name);
    }

    /// <summary>Has main name another release, and the folder show it if it holds main.</summary>
    private void MoveTrunk(Repository r, string from, string to, string why)
    {
        r.Git.Move([(Trunk, from, to)], why);
        if (r.Git.HeadBranch == Trunk) r.Git.Show(Trunk, from, to, careful: true);
        r.Together("git", () => 0);
    }

    /// <summary>The latest release on GitHub's main, as far as it is known here.</summary>
    private Release? TheirLatest(Repository r)
        => r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + Trunk) is not { } theirs ? null
            : r.Store.AllReleases().Where(x => !IsStart(x) && r.Git.IsAncestor(x.Commit, theirs)).MaxBy(x => x.Created);

    /// <summary>
    /// The release that the next one comes after, and who made it when that was someone else: the one main is at, or
    /// GitHub's when a release made here never got there. Null when there is none.
    /// </summary>
    public (Release Release, string? Other)? LatestRelease()
        => Cached("latest", r =>
        {
            var mine = r.Git.Branches().GetValueOrDefault(Trunk);
            var last = TheirLatest(r) is { } theirs && (mine is null || !r.Git.IsAncestor(theirs.Commit, mine)) ? theirs
                : r.Store.AllReleases().FirstOrDefault(x => x.Commit == mine && !IsStart(x));
            return Tuple.Create(last is null ? ((Release, string?)?)null : (last, r.Git.Commit(last.Commit) is var c && c.Email != r.Git.UserEmail ? c.Author : null));
        }).Item1;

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
    /// Publishes a release: main becomes exactly that release, with its tag, then the features it holds follow. When someone
    /// else has released meanwhile, nothing is sent (<see cref="OvertakenException"/>): a release is never replaced. With
    /// other commits on GitHub's main that aren't here, nothing is sent either (<see cref="OutsideChangesException"/>).
    /// </summary>
    /// <param name="replace">The commit main may be at on GitHub, though it isn't here: what the user said to replace.</param>
    public Sent PublishRelease(string name, string? replace = null, Action<long>? progress = null)
        => Change(r =>
        {
            var logins = new Logins(r.Git);
            var release = r.Store.GetRelease(name);
            // Without its tag, others couldn't tell what the commit on main is: whether both can go decides whether anything does.
            var moved = r.Git.Push(Origin, [("refs/heads/" + Trunk, release.Commit), ("refs/tags/" + name, release.Tag)], Ways(logins, progress), force: replace is not null, whole: true, only: replace);
            if (moved.FirstOrDefault(m => m.No is not null) is { } no)
            {
                // Someone else may have got there first, also in the moment between looking and sending.
                var (tip, theirs) = OnTheirTrunk(r, release.Commit, logins);
                if (theirs.Where(c => Repository.ReleaseOf(c) is not null).Select(c => (Repository.ReleaseOf(c)!, c.Author)).ToList() is { Count: > 0 } releases) throw new OvertakenException(releases);
                if (theirs.Count > 0) throw new OutsideChangesException(theirs.Select(c => $"{c.Subject} ({c.Author}, {c.Time.LocalDateTime:d MMM yyyy})").ToList(), tip!);
                throw new CgException($"{(no.IsTag ? "the release " + no.Name : Trunk)} was refused: {no.No}");
            }
            r.Git.Follow(Trunk, Origin);
            var features = release.Features.Keys.Where(f => !IsTrunk(f) && r.Store.HasFeature(f) && r.Store.GetFeature(f) is { Remote: false, Tip: not null }).ToList();
            return Send(r, logins, features, r.Store.AllReleases().Where(x => IsStart(x) || r.Git.IsAncestor(x.Commit, release.Commit)).ToList(), progress, latest: true);
        });

    /// <summary>
    /// Takes back a release that isn't on GitHub, since someone else's came first: main goes back to the one before, and the
    /// name is free. So does an earlier one here that never got there either and has the name of one of theirs, or theirs
    /// couldn't be here. What was recorded in features stays as it is.
    /// </summary>
    public void TakeBack(string name, IEnumerable<string> theirs)
    {
        TakeBack(name);
        foreach (var same in theirs.Where(HasRelease).ToList()) TakeBack(same);
    }

    private void TakeBack(string name)
        => Change(r =>
        {
            var release = r.Store.GetRelease(name);
            if (r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + Trunk) is { } there && r.Git.IsAncestor(release.Commit, there)) return;
            var before = r.Store.AllReleases().Where(x => x.Name != name && r.Git.IsAncestor(x.Commit, release.Commit)).MaxBy(x => x.Created)!;
            if (r.Store.HasHead && r.Head == Trunk && r.DirtyFiles() is { Count: > 0 } edited)
                throw new CgException($"The folder is on /{Trunk} and has edits not recorded yet ({string.Join(", ", edited.Take(5))}).");
            if (r.Git.Branches().GetValueOrDefault(Trunk) == release.Commit) MoveTrunk(r, release.Commit, before.Commit, "take back release " + name);
            r.ReleaseDelete(name);
        });

    /// <summary>Where GitHub's main is, and the commits on it that a release here doesn't follow, the latest first.</summary>
    private (string? Tip, List<GitCommitInfo> Commits) OnTheirTrunk(Repository r, string ours, ILogins logins)
    {
        r.Git.Fetch(Origin, Ways(logins));
        r.Together("git", () => 0);
        if (r.Git.RemoteBranches().GetValueOrDefault(Origin + "/" + Trunk) is not { } theirs) return (null, []);
        var mine = r.Git.History(ours).ToHashSet(StringComparer.Ordinal);
        return (theirs, r.Git.History(theirs).Where(c => !mine.Contains(c)).Select(r.Git.Commit).ToList());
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
            catch (Exception e) when (Exchange.Fails(e)) { note = "What ChangeGraph knows about them wasn't sent along: " + e.Message.Split('\n')[0]; }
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
        {
            var why = (there.Count > 0 ? "The rest is there, but " : "") + string.Join("; ", refused.Select(m =>
                (m.IsTag ? $"the release {m.Name}" : features.Find(f => f.Branch == m.Name) is { } f ? "/" + f.Name : m.Name) + " was refused: "
                + (m.No == GitRepo.NotHere ? "GitHub has work in it that isn't here" : m.No))) + ".";
            throw refused.Exists(m => features.Exists(f => m.Ref == "refs/heads/" + f.Branch)) ? new BehindException(why) : new CgException(why);
        }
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
            var more = report.Along.Where(a => !features.Contains(a.Name)).ToList();
            List<string> along = more.Count == 0 ? [] : [$"These come along as well, as others use them: {string.Join(", ", more.Take(8).Select(a => $"/{a.Name} (for {string.Join(", ", a.NeededBy.Take(3).Select(n => "/" + n))})"))}{(more.Count > 8 ? $" and {more.Count - 8} more" : "")}"];
            return new ReleaseTrial(ClashesOf(r, report), [.. along, .. had, .. report.Warnings ?? []], report.Snapshot.Files.Count, more.Select(a => a.Name).ToList());
        });

    /// <summary>What two features of a release both changed, with their names.</summary>
    private static List<string> ClashesOf(Repository r, ReleaseReport report)
        => report.Release.Conflicts.Select(c => $"{c.Path}: {c.Name}, changed by {Maker(r, c.ChangeA)} and by {Maker(r, c.ChangeB)}").Distinct().ToList();

    /// <summary>Writes the files of a release into a folder outside the project.</summary>
    public void WriteRelease(string name, string folder) => Change(r => r.Export(name, folder));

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
            var report = r.ReleaseCreate(name, features.Select(f => "/" + f).ToList(), on ?? Start(r).Name, latest: true,
                after: new[] { r.Git.Branches().GetValueOrDefault(Trunk), TheirLatest(r)?.Commit }.OfType<string>().ToList());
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

using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Git.Transfer;
using VersionControl.Share;
using VersionControl.Storage;

namespace ChangeGraph.Cli;

// Commands about other repositories.
public static partial class Program
{
    /// <summary>What a transfer tells the user while it goes on.</summary>
    private static TransferWays Ways(ILogins logins)
    {
        var next = Environment.TickCount64 + 500;
        return new(logins, line => Console.Error.WriteLine("remote: " + line), Console.IsErrorRedirected ? null : bytes =>
        {
            if (Environment.TickCount64 < next) return;
            next = Environment.TickCount64 + 250;
            Console.Error.Write($"\r{bytes / 1048576.0:0.0} MB\r");
        });
    }

    private static void Say(IEnumerable<RefMoved> moved, TextWriter o)
    {
        foreach (var m in moved.OrderBy(m => m.IsTag))
        {
            var what = m.No != null ? "refused" : m.To == null ? "removed" : m.From == null ? m.IsTag ? "new tag" : "new branch" : $"{m.From[..7]}{(m.Forced ? "..." : "..")}{m.To[..7]}";
            o.WriteLine($"  {what,-17} {m.Name}" + (m.No != null ? $": {m.No}" : m is { Forced: true, From: not null } ? " (moved to other commits)" : ""));
        }
    }

    /// <summary>Lays ready what the place that a clone came from knows about the commits here.</summary>
    /// <returns>The server, or the data that is kept there, or neither.</returns>
    private static (CgServer? Server, HiddenData? Data) Nearby(GitRepo git, ILogins logins)
    {
        try
        {
            var remote = Exchange.RemoteOf(git, null, git.HeadBranch);
            if (Exchange.ServerOf(git, remote, toPush: false, logins) is { } server)
            {
                Exchange.Bring(git, server);
                return (server, null);
            }
            var data = HiddenData.Of(git, remote, toPush: false, anew: true);
            data?.Refresh(Ways(logins));
            return (null, data);
        }
        catch (Exception e) when (Fails(e)) { return default; } // it is all worked out here, then
    }

    private static bool Fails(Exception e) => e is CgException or HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException;

    private static void Marks(Repository repo, CgServer server, string remote, TextWriter o)
    {
        try
        {
            foreach (var line in Exchange.ShareMarks(repo, server, remote)) o.WriteLine("  " + line);
            var (sent, news) = Exchange.ShareNotes(repo, server);
            if (sent > 0) o.WriteLine($"Shared {sent} note(s) about tasks and files with {remote}.");
            foreach (var line in news) o.WriteLine("  " + line);
        }
        catch (Exception e) when (Fails(e)) { Console.Error.WriteLine($"note: marks and dependencies were not shared with {remote}: {e.Message.Split('\n')[0]}"); }
    }

    private static void Marks(Repository repo, HiddenData data, string remote, TextWriter o)
    {
        try
        {
            foreach (var line in data.TakeMarks(repo)) o.WriteLine("  " + line);
        }
        catch (Exception e) when (Fails(e)) { Console.Error.WriteLine($"note: marks and dependencies were not taken over from {remote}: {e.Message.Split('\n')[0]}"); }
    }

    private static int Init(string cwd, bool force, string? from, TextWriter o, ILogins? logins = null)
    {
        // In a clone, whoever pushed has worked out most of it.
        var (server, data) = from == null && GitRepo.Find(cwd) is { } git && !Directory.Exists(git.DataDir) && Repository.IsStarted(git) ? Nearby(git, logins ?? new Logins(git)) : default;
        using var _ = server;
        var repo = Repository.Init(cwd, force: force, from: from);
        if (server != null) Marks(repo, server, Exchange.RemoteOf(repo.Git, null, repo.Git.HeadBranch), o);
        if (data != null) Marks(repo, data, Exchange.RemoteOf(repo.Git, null, repo.Git.HeadBranch), o);
        var r0 = repo.Store.AllReleases().First();
        foreach (var note in repo.Notes) Console.Error.WriteLine("note: " + note);
        o.WriteLine($"ChangeGraph starts at commit {r0.Commit[..9]}, now release {r0.Name}: {r0.ChangeSet.Count} change(s).");
        var features = repo.Store.AllFeatures().ToList();
        o.WriteLine($"{features.Count} branch(es) are features: {string.Join(", ", features.Take(8).Select(f => "/" + f.Name))}{(features.Count > 8 ? ", ..." : "")}" + (repo.Head.Length > 0 ? $"; current feature: /{repo.Head}" : ""));
        return 0;
    }

    private static int Clone(string cwd, string address, string? folder, TextWriter o)
    {
        var name = address.TrimEnd('/', '\\').Split('/', '\\', ':')[^1];
        if (name.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        folder ??= name.Length > 0 && name.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' or ' ') && name.Trim('.', ' ').Length > 0 ? name : throw new CgException("Give the folder to make as well: cg clone <address> <folder>");
        folder = Path.GetFullPath(folder, cwd);
        ILogins? logins = null;
        var (git, branch) = GitRepo.Clone(address, folder, g => Ways(logins = new Logins(g)));
        o.WriteLine($"Cloned into {folder}: {git.RemoteBranches().Count} branch(es), {git.TagIds().Count} tag(s)" + (branch != null ? $", now on {branch}" : "; there is nothing in it yet"));
        if (branch == null) return 0;
        if (Repository.IsStarted(git)) return Init(folder, false, null, o, logins);
        o.WriteLine("Nobody has started ChangeGraph in it yet: 'cg init' in that folder does.");
        return 0;
    }

    private static int Remote(string cwd, Args a, TextWriter o)
    {
        var git = GitRepo.Find(cwd) ?? throw new CgException("This folder is in no repository; 'cg init' makes one, 'cg clone <address>' gets one");
        switch (a.Positional(1))
        {
            case null or "list":
                foreach (var name in git.RemoteNames())
                {
                    var (from, to) = (git.ShownAddressOf(name), git.ShownAddressOf(name, toPush: true));
                    o.WriteLine($"{name,-12} {from}" + (to != from ? $" (push: {to})" : ""));
                }
                if (git.RemoteNames().Count == 0) o.WriteLine("None. 'cg remote add origin <address>' adds one.");
                return 0;
            case "add":
                git.AddRemote(a.Required(2, "name"), Full(a.Required(3, "address")));
                o.WriteLine($"Added {a.Positional(2)}. 'cg fetch {a.Positional(2)}' gets what it has, 'cg push {a.Positional(2)}' sends your feature.");
                return 0;
            case "move":
                git.SetAddress(a.Required(2, "name"), Full(a.Required(3, "address")));
                o.WriteLine($"{a.Positional(2)} is now {git.ShownAddressOf(a.Positional(2)!)}.");
                return 0;
            case "remove":
                git.RemoveRemote(a.Required(2, "name"));
                o.WriteLine($"Forgot {a.Positional(2)}. What it has stays there.");
                return 0;
            default: throw Help.Usage("remote", a.Positional(1));
        }

        // A folder is meant as seen from here, wherever cg is run later.
        string Full(string address) => !address.Contains("://", StringComparison.Ordinal) && GitRepo.At(Path.GetFullPath(address, cwd)) is { } folder ? folder : address;
    }

    private static int Push(string cwd, string? remote, bool all, bool force, string? remove, TextWriter o)
    {
        var repo = Repository.Open(cwd);
        try
        {
            var git = repo.Git;
            var logins = new Logins(git);
            if (remove != null)
            {
                if (remove == Repository.LatestBranch) throw new CgException($"{remove} belongs to the releases");
                remote = Exchange.RemoteOf(git, remote, null);
                var gone = git.Push(remote, [("refs/heads/" + remove, null)], Ways(logins));
                if (gone.Count == 0) throw new CgException($"{remote} has no branch {remove}");
                o.WriteLine($"To {git.ShownAddressOf(remote, toPush: true)}");
                Say(gone, o);
                return gone.Any(m => m.No != null) ? 1 : 0;
            }
            var features = repo.Store.AllFeatures().Where(f => !f.Remote && f.Tip != null).ToList();
            if (!all) features = features.Where(f => f.Name == repo.Head && f.Branch == git.HeadBranch).ToList();
            var orders = features.Select(f => ("refs/heads/" + f.Branch, f.Tip)).ToList();
            // A branch that is no feature, such as one that starts before the first release.
            if (!all && features.Count == 0 && git.HeadBranch is { } on) orders.Add(("refs/heads/" + on, git.HeadCommit));
            if (orders.Count == 0) throw new CgException(all ? "There is no feature to push" : "No branch is checked out; 'cg feature switch <path>' goes to a feature");
            var branches = orders.Select(x => x.Item1[11..]).ToList();
            remote = Exchange.RemoteOf(git, remote, branches.Count == 1 ? branches[0] : null);
            using var server = Exchange.ServerOf(git, remote, toPush: true, logins);
            var sent = (Commits: 0, Bytes: 0L);
            if (server is { Start: { } start } && start != repo.Start)
                Console.Error.WriteLine($"note: {remote} counts its history from another commit ({start[..9]}, here {repo.Start[..9]}), so only the commits are pushed");
            else if (server != null && features.Count > 0)
                try { sent = Exchange.Offer(repo, server, features.Select(f => f.Tip!)); }
                catch (Exception e) when (Fails(e)) { Console.Error.WriteLine($"note: only the commits are pushed, {remote} reads them itself: {e.Message.Split('\n')[0]}"); }

            if (all)
            {
                var tags = git.TagIds();
                orders.AddRange(repo.Store.AllReleases().Where(r => r.Tag.Length > 0 && tags.ContainsKey(r.Name)).Select(r => ("refs/tags/" + r.Name, (string?)tags[r.Name])));
                // A server moves this one itself.
                if (server == null && git.Branches().TryGetValue(Repository.LatestBranch, out var latest)) orders.Add(("refs/heads/" + Repository.LatestBranch, latest));
            }
            string? held = null;
            var moved = git.Push(remote, orders, Ways(logins), force, follow: true, hidden: id => held = id);
            foreach (var branch in branches.Where(b => moved.All(m => m.Name != b || m.No == null))) git.Follow(branch, remote);
            o.WriteLine(moved.Count == 0 ? $"{remote} has it all already." : $"To {git.ShownAddressOf(remote, toPush: true)}");
            Say(moved, o);
            if (moved.Any(m => m.No == GitRepo.NotHere)) o.WriteLine($"'cg fetch {(remote == "origin" ? "" : remote + " ")}--merge' brings them in; push again after that.");
            if (sent.Commits > 0 && moved.Any(m => m.No == null)) o.WriteLine($"Sent along what {sent.Commits} commit(s) stand for ({Math.Max(1, sent.Bytes / 1024):N0} KB): {remote} does not have to work it out.");
            if (server != null && (server.Start ?? repo.Start) == repo.Start) Marks(repo, server, remote, o);
            if (server == null && features.Count > 0 && HiddenData.Of(git, remote, toPush: true) is { } data)
                try
                {
                    // Nothing about what was refused, but also about what has been there for a while.
                    var tips = features.Where(f => moved.All(m => m.Ref != "refs/heads/" + f.Branch || m.No == null)).Select(f => f.Tip!);
                    var s = data.Send(repo, tips.Concat(repo.Store.AllReleases().Select(r => r.Commit)), Ways(logins), held);
                    if (s.Commits > 0) o.WriteLine($"Sent along what {s.Commits} commit(s) stand for ({Math.Max(1, s.Bytes / 1024):N0} KB): others do not have to work it out.");
                    else if (s.Marks) o.WriteLine($"Shared marks and dependencies with {remote}.");
                    if (s.Notes > 0) o.WriteLine($"Shared {s.Notes} note(s) about tasks and files with {remote}.");
                    foreach (var line in s.News) o.WriteLine("  " + line);
                    if (s.No != null) Console.Error.WriteLine($"note: the commits are pushed; what cg knows about them is not: {s.No}");
                }
                catch (Exception e) when (Fails(e)) { Console.Error.WriteLine($"note: the commits are pushed; what cg knows about them is not: {e.Message.Split('\n')[0]}"); }
            return moved.Any(m => m.No != null) ? 1 : 0;
        }
        finally
        {
            Notes(repo);
            repo.Store.Close();
            repo.Git.Tidy();
        }
    }

    private static int Fetch(string cwd, string? remote, bool merge, bool all, bool prune, TextWriter o)
    {
        var repo = Repository.Open(cwd);
        Notes(repo);
        repo.Store.Close();
        var git = repo.Git;
        var logins = new Logins(git);
        remote = Exchange.RemoteOf(git, remote, git.HeadBranch);
        var last = repo.Store.OplogHead;
        using var server = Exchange.ServerOf(git, remote, toPush: false, logins);
        var data = server == null ? HiddenData.Of(git, remote, toPush: false) : null;
        var (moved, _) = git.Fetch(remote, Ways(logins), prune, hidden: data?.Look);
        if (moved.Count > 0) o.WriteLine($"From {git.ShownAddressOf(remote)}");
        Say(moved, o);
        if (server != null)
            try { Exchange.Bring(GitRepo.Open(git.WorkDir ?? git.Dir), server); }
            catch (Exception e) when (Fails(e)) { Console.Error.WriteLine($"note: what was fetched is read here: {e.Message.Split('\n')[0]}"); }
        repo = Repository.Open(cwd);
        try
        {
            repo.ReadAhead();
            foreach (var op in repo.Store.Operations().TakeWhile(op => op.Id != last).Reverse()) o.WriteLine("  " + op.Description);
            if (server != null && server.Start == repo.Start) Marks(repo, server, remote, o);
            if (data?.Trouble is { } why) Console.Error.WriteLine($"note: what others have worked out is worked out here again: {why}");
            else if (data != null) Marks(repo, data, remote, o);
            // The current feature, and those it is part of.
            bool Meant(string name) => all || repo.Head == name || repo.Head.StartsWith(name + "/", StringComparison.Ordinal);
            var conflicts = false;
            foreach (var (f, tip, commits) in repo.Behind(remote))
            {
                if (!merge || !Meant(f.Name))
                {
                    o.WriteLine($"  /{f.Name}: {remote} has {commits} commit(s) that are not in yours; " + (Meant(f.Name) ? $"'cg fetch {(remote == "origin" ? "" : remote + " ")}--merge' brings them in" : $"'cg fetch {(remote == "origin" ? "" : remote + " ")}--merge --all' brings them in"));
                    continue;
                }
                if (repo.Join(f.Name, tip, remote) is not { } r) continue;
                o.WriteLine($"  /{f.Name}: {r.Changes} change(s) from {remote} are in it now" + (r.Moved ? "" : "; 'cg push' shares both"));
                foreach (var kept in r.Kept) o.WriteLine($"    taken out by one of you and needed by the other, so it is back: {kept}");
                if (r.Conflicts.Count == 0) continue;
                conflicts = true;
                o.WriteLine($"    you both changed the same in {string.Join(", ", r.Conflicts.Take(5))}{(r.Conflicts.Count > 5 ? ", ..." : "")}: edit it there between the marks, then 'cg record -m <how>'");
            }
            return conflicts ? 2 : 0;
        }
        finally
        {
            Notes(repo);
            repo.Store.Close();
            repo.Git.Tidy();
        }
    }
}

using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Git.Transfer;
using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Share;

/// <summary>What 'cg push' and 'cg fetch' do besides what git's push and fetch do.</summary>
public static class Exchange
{
    /// <summary>Which other repository is meant: the one that is named, the one the branch goes to, origin, or the only one.</summary>
    public static string RemoteOf(GitRepo git, string? named, string? branch)
    {
        var all = git.RemoteNames();
        if (named != null) return all.Contains(named) ? named : throw new CgException($"There is no remote '{named}'" + (all.Count > 0 ? $"; there is {string.Join(", ", all)}" : "; add one with 'cg remote add <name> <address>'"));
        if (branch != null && git.RemoteOf(branch) is { } of && all.Contains(of)) return of;
        if (all.Contains("origin")) return "origin";
        return all.Count == 1 ? all[0] : throw new CgException(all.Count == 0 ? "This repository has no remote; add one with 'cg remote add origin <address>'" : $"Which remote? There is {string.Join(", ", all)}");
    }

    public static CgServer? ServerOf(GitRepo git, string remote, bool toPush, ILogins logins) => CgServer.At(git.AddressOf(remote, toPush), logins);

    /// <summary>Sends what these commits stand for, as far as the server does not know it.</summary>
    /// <returns>How many commits, and the size of what was sent.</returns>
    public static (int Commits, long Bytes) Offer(Repository repo, CgServer server, IEnumerable<string> tips)
    {
        if (server.Start != null && server.Start != repo.Start) return (0, 0);
        var ids = repo.WhatIsLacking(tips, server.Lacks);
        var commits = ids.Count(i => i.Length == 40);
        if (commits == 0) return (0, 0);
        var folder = Path.Combine(repo.Store.CacheDir, "send");
        var pack = repo.PackUp(ids, folder);
        try
        {
            server.Offer(pack);
            return (commits, new FileInfo(pack).Length);
        }
        finally { File.Delete(pack); }
    }

    /// <summary>
    /// Fetches, with what the others have worked out about the commits: it is laid ready for whoever reads them next.
    /// Nothing here changes but what is known of the other repository, so a repository that is open need not be closed.
    /// </summary>
    public static Fetched Fetch(GitRepo git, string remote, ILogins logins, TransferWays ways, bool prune = false)
    {
        var server = ServerOf(git, remote, toPush: false, logins);
        try
        {
            var data = server == null ? HiddenData.Of(git, remote, toPush: false) : null;
            var (moved, _) = git.Fetch(remote, ways, prune, hidden: data?.Look);
            string? trouble = null;
            if (server != null)
                try { Bring(GitRepo.Open(git.WorkDir ?? git.Dir), server); }
                catch (Exception e) when (Fails(e)) { trouble = e.Message.Split('\n')[0]; }
            return new Fetched(moved, server, data, trouble ?? data?.Trouble);
        }
        catch
        {
            server?.Dispose();
            throw;
        }
    }

    /// <summary>What can go wrong with another repository or the way to it.</summary>
    public static bool Fails(Exception e) => e is CgException or HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException;

    /// <summary>Lays ready what the server knows about commits that have been fetched and not read here.</summary>
    public static int Bring(GitRepo git, CgServer server) => server.Start == null ? 0 : Repository.Bring(git, server.Get);

    /// <summary>Gives the server the notes it does not have, and gets those that are not known here.</summary>
    /// <returns>How many were sent, and what is new here.</returns>
    public static (int Sent, List<string> News) ShareNotes(Repository repo, CgServer server)
    {
        if (server.Notes() is not { } there) return (0, []);
        var mine = repo.NotesToShare().Except(there).ToList();
        foreach (var id in mine) if (repo.NoteToSend(id) is { } note) server.AddNote(note);
        var known = repo.KnownNotes();
        return (mine.Count, repo.LearnNotes(there.Where(id => !known.Contains(id)).Select(id => Repository.ReadNote(server.Note(id))).OfType<NoteParcel>().ToList()));
    }

    /// <summary>Makes the marks here and there the same.</summary>
    /// <returns>What is new here.</returns>
    public static List<string> ShareMarks(Repository repo, CgServer server, string remote) => repo.Together("sync", () =>
    {
        for (var tries = 0; ; tries++)
        {
            var (name, theirs) = server.Marks();
            var both = repo.MergeMarks(remote, theirs);
            var now = Json.Serialize(both) == Json.Serialize(theirs) ? both : server.SetMarks(name, both);
            if (now == null)
            {
                if (tries == 8) throw new CgException("others are changing the marks there all the time; try again");
                Thread.Sleep(Random.Shared.Next(50, 300));
                continue;
            }
            var news = repo.SetMarks(now, remote);
            repo.MarksAreShared(remote, now);
            return news;
        }
    });
}

/// <summary>What a fetch got.</summary>
/// <param name="Moved">The branches and tags that are new or have moved.</param>
/// <param name="Server">The cg-server it came from, if it is one.</param>
/// <param name="Data">What is kept there for cg otherwise.</param>
/// <param name="Trouble">Why what others have worked out has to be worked out here again, if so.</param>
public sealed record Fetched(List<RefMoved> Moved, CgServer? Server, HiddenData? Data, string? Trouble) : IDisposable
{
    /// <summary>Takes over marks and notes, once the repository has read what was fetched. Those that are only here go to a server.</summary>
    /// <returns>What is new here, and how many notes were sent.</returns>
    public (int Sent, List<string> News) TakeOver(Repository repo, string remote)
    {
        if (Server != null)
        {
            if (Server.Start != repo.Start) return (0, []);
            var marks = Exchange.ShareMarks(repo, Server, remote);
            var (sent, news) = Exchange.ShareNotes(repo, Server);
            return (sent, [.. marks, .. news]);
        }
        return (0, Data == null || Trouble != null ? [] : Data.TakeMarks(repo));
    }

    public void Dispose() => Server?.Dispose();
}

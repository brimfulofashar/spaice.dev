using VersionControl.Git.Transfer;
using VersionControl.Storage;

namespace VersionControl.Git;

/// <summary>A branch or tag that a transfer was about.</summary>
/// <param name="Ref">Its full name on the side that is changed.</param>
/// <param name="From">What it was, or null when it is new.</param>
/// <param name="To">What it is now, or null when it is gone.</param>
/// <param name="No">Why it was left as it is.</param>
public sealed record RefMoved(string Ref, string? From, string? To, bool Forced = false, string? No = null)
{
    public string Name => Ref.StartsWith("refs/heads/", StringComparison.Ordinal) ? Ref[11..] : Ref.StartsWith("refs/tags/", StringComparison.Ordinal) ? Ref[10..] : Ref.StartsWith("refs/remotes/", StringComparison.Ordinal) ? Ref[13..] : Ref;
    public bool IsTag => Ref.StartsWith("refs/tags/", StringComparison.Ordinal);
}

/// <summary>What a transfer needs, and whom it tells what.</summary>
/// <param name="Says">Lines that the other side has for the user.</param>
/// <param name="Progress">How many bytes have come.</param>
public sealed record TransferWays(ILogins? Logins = null, Action<string>? Says = null, Action<long>? Progress = null);

// Other repositories: which there are, and what goes to and fro.
public sealed partial class GitRepo
{
    /// <summary>The settings that count here: of the computer, the user and this repository, in this order.</summary>
    internal IReadOnlyList<GitConfigEntry> Configuration => _repo.Configuration;

    private bool IsOn(string section, string name, string? within = null) => Configuration.LastOrDefault(e => e.Section == section && e.Subsection == within && e.Name == name) is { Value: null or "true" };

    private List<string> SettingsOf(string remote, string name) => Configuration.Where(e => e.Section == "remote" && e.Subsection == remote && e.Name == name && e.Value != null).Select(e => e.Value!).ToList();

    /// <summary>The repository in a folder that a person names, which may leave out its ".git".</summary>
    public static string? At(string path)
        => IsBare(path) || Path.Exists(Path.Combine(path, ".git")) ? path : IsBare(path + ".git") ? path + ".git" : null;

    /// <summary>The other repositories that this one knows, by name.</summary>
    public List<string> RemoteNames() => _repo.Configuration.Where(e => e is { Section: "remote", Subsection: not null, Name: "url" }).Select(e => e.Subsection!).Distinct().ToList();

    /// <summary>Where one is, as it is used: with the replacements that git's settings make.</summary>
    public string AddressOf(string remote, bool toPush = false)
    {
        var url = (toPush ? SettingsOf(remote, "pushurl").FirstOrDefault() : null) is { } p ? (Text: p, Push: true) : (Text: SettingsOf(remote, "url").FirstOrDefault() ?? throw new CgException($"There is no remote '{remote}'"), Push: false);
        GitConfigEntry? Longest(string name) => Configuration.Where(s => s is { Section: "url", Subsection: not null, Value.Length: > 0 } && s.Name == name && url.Text.StartsWith(s.Value, StringComparison.Ordinal)).OrderBy(s => s.Value!.Length).LastOrDefault();
        var by = (toPush && !url.Push ? Longest("pushinsteadof") : null) ?? Longest("insteadof");
        return by is { } b ? b.Subsection + url.Text[b.Value!.Length..] : url.Text;
    }

    /// <summary>The same to show to people, without a password that may be in it.</summary>
    public string ShownAddressOf(string remote, bool toPush = false) => Connection.Shown(AddressOf(remote, toPush));

    /// <summary>The one a branch is pushed to, or null.</summary>
    public string? RemoteOf(string branch) => Setting("branch", "remote", branch);

    public void AddRemote(string name, string address)
    {
        if (!RefName.IsValid(Remotes + name) || name.StartsWith('-')) throw new CgException($"'{name}' cannot be the name of a remote");
        if (RemoteNames().Contains(name)) throw new CgException($"There is a remote '{name}' already: {Connection.Shown(AddressOf(name))}");
        Set("remote", "url", address, name);
        Set("remote", "fetch", $"+{Heads}*:{Remotes}{name}/*", name);
        Reopen();
    }

    public void SetAddress(string name, string address)
    {
        if (!RemoteNames().Contains(name)) throw new CgException($"There is no remote '{name}'");
        Set("remote", "url", address, name);
        Reopen();
    }

    /// <summary>Forgets another repository, with what is known of its branches.</summary>
    public void RemoveRemote(string name)
    {
        if (!RemoteNames().Contains(name)) throw new CgException($"There is no remote '{name}'");
        var gone = Guard(() => _repo.EnumerateReferences().Where(r => r.Name.StartsWith($"{Remotes}{name}/", StringComparison.Ordinal)).Select(r => new GitReferenceUpdate(r.Name, r.Value, null)).ToList());
        if (gone.Count > 0) Guard(() => _repo.UpdateReferences(gone, Me, "remote removed"));
        Guard(() => _repo.RemoveRemoteConfiguration(name));
        Reopen();
    }

    /// <summary>Remembers where a branch is pushed to.</summary>
    public void Follow(string branch, string remote)
    {
        Set("branch", "remote", remote, branch);
        Set("branch", "merge", Heads + branch, branch);
        Reopen();
    }

    /// <summary>Whether a fetch leaves a branch of another repository alone. What is known of it here stays as it is.</summary>
    public void LeaveOut(string remote, string branch, bool leave)
    {
        var (specs, mark) = (SettingsOf(remote, "fetch"), "^" + Heads + branch);
        if (specs.Contains(mark) == leave) return;
        if (specs.Count == 0) specs = [$"+{Heads}*:{Remotes}{remote}/*"];
        var now = leave ? specs.Append(mark) : specs.Where(s => s != mark);
        Guard(() => Patiently(() => _repo.SetConfigValues("remote", remote, "fetch", now.ToArray())));
        Reopen();
    }

    /// <summary>Settings are read when a repository is opened.</summary>
    private void Reopen() => _repo = Guard(() => GitStore.Open(WorkDir ?? Dir, _user));

    private List<FetchRefSpec> Specs(string remote)
    {
        var specs = SettingsOf(remote, "fetch");
        return Guard(() => (specs.Count > 0 ? specs : [$"+{Heads}*:{Remotes}{remote}/*"]).Select(FetchRefSpec.Parse).ToList());
    }

    /// <summary>What a branch of another repository is called here.</summary>
    private string? Tracked(string remote, string branch) => Specs(remote).Where(s => !s.Negative).Select(s => s.Map(branch)).FirstOrDefault(m => m != null);

    private Connected Connect(string address, string service, TransferWays ways)
    {
        var to = Connection.To(address, service, WorkDir ?? Dir, ways.Logins, Setting("core", "sshcommand"));
        try
        {
            var client = new GitClient(_repo, to, ways.Says, ways.Progress);
            return new(to, client, client.Greet(service));
        }
        catch { to.Dispose(); throw; }
    }

    private sealed record Connected(IConnection To, GitClient Client, Offered Offered) : IDisposable
    {
        public void Dispose() => To.Dispose();
    }

    private string? Same(ObjectId? id) => id?.ToString();

    // ---- fetch ----------------------------------------------------------------------------------------

    /// <summary>
    /// Gets the branches of another repository, the tags of what they hold, and annotated tags wherever they are: a release that
    /// was made for an older one is on no branch, and the others have to know of it.
    /// </summary>
    /// <param name="prune">Forgets branches that are gone there.</param>
    /// <param name="everyTag">Also other tags of commits that no branch leads to.</param>
    /// <param name="hidden">What to do with the data that cg keeps there.</param>
    /// <returns>What is new, and what is checked out there.</returns>
    public (List<RefMoved> Moved, string? Default) Fetch(string remote, TransferWays ways, bool prune = false, bool everyTag = false, HiddenLook? hidden = null)
    {
        using var there = Connect(AddressOf(remote), GitService.Upload, ways);
        var specs = Specs(remote);
        var here = Guard(() => _repo.EnumerateReferences().Where(r => r.Id != null).ToDictionary(r => r.Name, r => r, StringComparer.Ordinal));
        var goals = new Dictionary<string, (ObjectId Id, bool Force)>(StringComparer.Ordinal);
        foreach (var (name, id) in there.Offered.Refs)
            if (!specs.Any(s => s.Negative && s.Matches(name)))
                foreach (var s in specs.Where(s => !s.Negative))
                    if (s.Map(name) is { } to && to != Heads + HeadBranch) goals.TryAdd(to, (id, s.Force));

        var tags = Setting("remote", "tagopt", remote) ?? (everyTag ? "--tags" : null);
        var newTags = tags == "--no-tags" ? [] : there.Offered.Refs.Where(r => r.Key.StartsWith(Tags, StringComparison.Ordinal) && !here.ContainsKey(r.Key)).ToList();
        ObjectId Target(KeyValuePair<string, ObjectId> tag) => there.Offered.Peeled.GetValueOrDefault(tag.Key, tag.Value);
        using (var read = new ObjectReader(_repo))
        {
            var wants = goals.Values.Select(g => g.Id).Concat(newTags.Where(t => tags == "--tags" || there.Offered.Peeled.ContainsKey(t.Key) || read.Has(Target(t))).Select(t => t.Value)).Distinct().Where(id => !read.Has(id)).ToList();
            there.Client.Get(wants, Common(read, here.Values.Where(r => r.Name.StartsWith($"{Remotes}{remote}/", StringComparison.Ordinal)).Concat(here.Values.Where(r => r.Name == Heads + HeadBranch)).Concat(here.Values)));
        }
        using (var read = new ObjectReader(_repo))
        {
            newTags = newTags.Where(t => read.Has(Target(t))).ToList();
            // One that did not come along with its commit.
            if (there.To is not Transfer.SshConnection) there.Client.Get(newTags.Select(t => t.Value).Where(id => !read.Has(id)).ToList(), newTags.Select(Target).ToList());
        }
        if (there.To is not Transfer.SshConnection) Try(() => Look(there, hidden!));
        there.To.End();
        if (there.To is Transfer.SshConnection) Try(() => { if (Differs(there.Offered, hidden!)) Look(remote, ways, hidden!); });
        using (var read = new ObjectReader(_repo)) foreach (var t in newTags) if (read.Has(t.Value)) goals.TryAdd(t.Key, (t.Value, false));

        var moved = new List<RefMoved>();
        var gone = here.Values.Where(r => r.Name.StartsWith($"{Remotes}{remote}/", StringComparison.Ordinal) && r.SymbolicTarget == null && !goals.ContainsKey(r.Name)
            && specs.Any(s => !s.Negative && s.Unmap(r.Name) != null)
            // A name that stands in the way of a new one has to go in any case.
            && (prune || IsOn("remote", "prune", remote) || IsOn("fetch", "prune") || goals.Keys.Any(g => g.StartsWith(r.Name + "/", StringComparison.Ordinal) || r.Name.StartsWith(g + "/", StringComparison.Ordinal)))).ToList();
        if (gone.Count > 0) Guard(() => _repo.UpdateReferences(gone.Select(r => new GitReferenceUpdate(r.Name, r.Value, null)).ToList(), Me, "fetch"));
        moved.AddRange(gone.Select(r => new RefMoved(r.Name, Same(r.Id), null)));

        foreach (var (name, goal) in goals.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var old = here.GetValueOrDefault(name)?.Id;
            if (old == goal.Id) continue;
            var forced = old != null && !IsAncestor(old.ToString()!, goal.Id.ToString());
            moved.Add(new(name, Same(old), goal.Id.ToString(), forced, forced && !goal.Force ? "it is not a continuation of what is here" : null));
        }
        var set = moved.Where(m => m is { To: not null, No: null }).Select(m => new GitReferenceUpdate(m.Ref, here.GetValueOrDefault(m.Ref)?.Value, new GitReferenceValue(ObjectId.Parse(m.To!)))).ToList();
        if (set.Count > 0) Guard(() => _repo.UpdateReferences(set, Me, "fetch"));
        return (moved, there.Offered.HeadTarget is { } head && head.StartsWith(Heads, StringComparison.Ordinal) ? head[Heads.Length..] : null);

        // The branches are what was asked for.
        void Try(Action look)
        {
            if (hidden == null) return;
            try { look(); }
            catch (Exception e) when (e is CgException or IOException or InvalidDataException or HttpRequestException) { hidden.Failed(e.Message.Split('\n')[0]); }
        }
    }

    /// <summary>Commits that the other side may know: the tips first, then what led to them.</summary>
    private static List<ObjectId> Common(ObjectReader read, IEnumerable<GitReference> refs)
    {
        var found = refs.Select(r => (r.PeeledId ?? r.Id)!.Value).Distinct().Where(id => read.Read(id)?.Kind == GitObjectKind.Commit).Take(256).ToList();
        var met = found.ToHashSet(ObjectId.DigestComparer.Instance);
        var queue = new PriorityQueue<ObjectId, long>(found.Select(id => (id, -read.Commit(id).Time)));
        for (var n = 0; n < 256 && queue.TryDequeue(out var id, out _);)
            foreach (var p in read.Commit(id).Parents)
                if (read.Has(p) && met.Add(p))
                {
                    queue.Enqueue(p, -read.Commit(p).Time);
                    found.Add(p);
                    n++;
                }
        return found;
    }

    /// <summary>Another repository as a new folder with its files: the branch that is checked out there, or its main one.</summary>
    /// <returns>The branch, or null when there is none.</returns>
    public static (GitRepo Repo, string? Branch) Clone(string address, string folder, Func<GitRepo, TransferWays> ways)
    {
        if (At(Path.GetFullPath(address)) is { } here && !address.Contains("://", StringComparison.Ordinal)) address = Path.GetFullPath(here);
        folder = Path.GetFullPath(folder);
        var made = !Directory.Exists(folder);
        if (!made && Directory.EnumerateFileSystemEntries(folder).Any()) throw new CgException($"{folder} is there and not empty");
        var git = Init(folder);
        try
        {
            git.AddRemote("origin", address);
            var there = git.Fetch("origin", ways(git), everyTag: true).Default;
            var branches = git.RemoteBranches().Where(b => b.Key.StartsWith("origin/", StringComparison.Ordinal)).ToDictionary(b => b.Key[7..], b => b.Value, StringComparer.Ordinal);
            var branch = new[] { there, "main", "master" }.Concat(branches.Keys.Order(StringComparer.Ordinal)).FirstOrDefault(b => b != null && branches.ContainsKey(b));
            if (branch == null) return (git, null);
            git.SetRemoteHead("origin", branch);
            git.Move([(branch, null, branches[branch])], "clone");
            git.Show(branch, null, branches[branch], careful: false);
            git.Follow(branch, "origin");
            return (git, branch);
        }
        catch
        {
            try
            {
                if (made) Directory.Delete(folder, recursive: true);
                else foreach (var x in new DirectoryInfo(folder).EnumerateFileSystemInfos()) if (x is DirectoryInfo d) d.Delete(true); else x.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* half of it stays; the reason is what counts */ }
            throw;
        }
    }

    /// <summary>Notes which branch another repository has checked out, as git does in a clone.</summary>
    private void SetRemoteHead(string remote, string branch)
        => Guard(() => _repo.UpdateReferences([new GitReferenceUpdate($"{Remotes}{remote}/HEAD", _repo.FindReference($"{Remotes}{remote}/HEAD")?.Value, new GitReferenceValue($"{Remotes}{remote}/{branch}"))], Me, "clone"));

    // ---- push -----------------------------------------------------------------------------------------

    /// <summary>Has branches and tags moved in another repository, and sends what they need.</summary>
    /// <param name="orders">Full names, and the commit or tag each is to be there: null removes it.</param>
    /// <param name="force">Also when that loses something there.</param>
    /// <param name="follow">Sends annotated tags along that are on the way to these.</param>
    /// <param name="hidden">Is told which commit holds the data that cg keeps there.</param>
    /// <param name="whole">All of it or, when one of them is refused, nothing.</param>
    /// <param name="only">With force: the commit the first of them may be at there. At any other, it is refused.</param>
    public List<RefMoved> Push(string remote, IEnumerable<(string Ref, string? To)> orders, TransferWays ways, bool force = false, bool follow = false, Action<string?>? hidden = null, bool whole = false, string? only = null)
    {
        using var there = Connect(AddressOf(remote, toPush: true), GitService.Receive, ways);
        hidden?.Invoke(there.Offered.Refs.TryGetValue(HiddenRef, out var data) ? data.ToString() : null);
        var all = orders.DistinctBy(o => o.Ref).ToList();
        if (follow)
        {
            var ids = TagIds();
            var tips = all.Where(o => o.To != null && o.Ref.StartsWith(Heads, StringComparison.Ordinal)).Select(o => o.To!).ToList();
            all.AddRange(TagList().Where(t => t.Message != null && !there.Offered.Refs.ContainsKey(Tags + t.Name) && all.All(o => o.Ref != Tags + t.Name) && tips.Any(tip => IsAncestor(t.Commit, tip))).Select(t => (Tags + t.Name, (string?)ids[t.Name])));
        }
        var moved = new List<RefMoved>();
        foreach (var (name, to) in all)
        {
            var now = there.Offered.Refs.TryGetValue(name, out var id) ? id.ToString() : null;
            if (now == to) continue;
            var forced = now != null && to != null && (name.StartsWith(Tags, StringComparison.Ordinal) || !Has(now) || !IsAncestor(now, to));
            moved.Add(new(name, now, to, forced, !forced || force ? null : name.StartsWith(Tags, StringComparison.Ordinal) ? "there is another one of this name" : NotHere));
        }
        if (only != null && moved.FirstOrDefault(m => m.Ref == all[0].Ref) is { From: { } from } first && from != only && first.Forced) moved[moved.IndexOf(first)] = first with { No = NotHere };
        var go = whole && moved.Any(m => m.No != null) ? [] : moved.Where(m => m.No == null).ToList();
        if (go.Count > 0)
        {
            var no = there.Client.Put(go.Select(m => (m.Ref, m.From is { } f ? ObjectId.Parse(f) : (ObjectId?)null, m.To is { } t ? ObjectId.Parse(t) : (ObjectId?)null)).ToList(), there.Offered.Refs.Values, whole);
            moved = moved.Select(m => no.TryGetValue(m.Ref, out var why) ? m with { No = why } : m).ToList();
        }
        there.To.End();

        // What is known of the other side now.
        foreach (var m in all.Where(o => moved.All(x => x.Ref != o.Ref || x.No == null)))
            if (m.Ref.StartsWith(Heads, StringComparison.Ordinal) && Tracked(remote, m.Ref) is { } name && _repo.FindReference(name) is var old && Same(old?.Id) != m.To)
                Guard(() => _repo.UpdateReferences([new GitReferenceUpdate(name, old?.Value, Value(m.To))], Me, "push"));
        return moved;
    }

    /// <summary>What a branch is refused for when others have pushed to it.</summary>
    public const string NotHere = "it has commits that are not in yours";
}

using System.Text;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

/// <summary>What a git client gets as an answer: some text, and after it perhaps a pack.</summary>
public sealed class GitAnswer(byte[] text, FileStream? pack = null, int band = 0) : IDisposable
{
    /// <summary>Names of branches and tags that were moved, in an answer to a push.</summary>
    public IReadOnlyList<string> Moved { get; init; } = [];

    public void Dispose() => pack?.Dispose();

    /// <summary>Writes it piece by piece; the pack in packets when the client reads those.</summary>
    public async Task CopyTo(Stream to, CancellationToken stop = default)
    {
        await to.WriteAsync(text, stop).ConfigureAwait(false);
        if (pack == null) return;
        if (band == 0) { await pack.CopyToAsync(to, stop).ConfigureAwait(false); return; }
        var buffer = new byte[5 + band];
        for (int n; (n = await pack.ReadAsync(buffer.AsMemory(5), stop).ConfigureAwait(false)) > 0;)
        {
            Encoding.ASCII.GetBytes((n + 5).ToString("x4"), buffer);
            buffer[4] = 1;
            await to.WriteAsync(buffer.AsMemory(0, n + 5), stop).ConfigureAwait(false);
        }
        await to.WriteAsync("0000"u8.ToArray(), stop).ConfigureAwait(false);
    }
}

/// <summary>
/// Git's own server side: answers what any git client asks to clone, fetch and push. Every request stands for itself, as
/// it does over HTTP; whoever calls this has looked at who is asking.
/// </summary>
/// <param name="closed">Branches that nobody can push to, in full: "refs/heads/latest".</param>
public sealed class GitService(string folder, IReadOnlySet<string>? closed = null)
{
    public const string Upload = "git-upload-pack", Receive = "git-receive-pack";
    private const string Agent = "agent=changegraph/1", Zero = "0000000000000000000000000000000000000000";

    private static readonly RepositoryOptions Options = new();
    private Repository Open() => Repository.Open(folder, Options);

    private sealed record Name(string Ref, ObjectId Id, ObjectId? Peeled);

    private static List<Name> Names(Repository repo)
    {
        using var read = new ObjectReader(repo);
        return repo.EnumerateReferences().Where(r => r.Id != null && r.Name.StartsWith("refs/", StringComparison.Ordinal)).OrderBy(r => r.Name, StringComparer.Ordinal)
            .Select(r => new Name(r.Name, r.Id!.Value, Peeled(r) is { } p && p != r.Id ? p : null)).ToList();

        // Only for those that have been put together in one file it is written down what they stand for.
        ObjectId? Peeled(GitReference r) => r.PeeledId ?? (r.Name.StartsWith("refs/tags/", StringComparison.Ordinal) ? read.Peel(r.Id!.Value)?.Id : null);
    }

    /// <summary>What this server can do, and the branches and tags it has.</summary>
    /// <param name="protocol">What the client says of the versions it knows: "version=2".</param>
    public byte[] Greeting(string service, string? protocol, bool http)
    {
        var to = new MemoryStream();
        var lines = new PacketWriter(to);
        if (http)
        {
            lines.Line("# service=" + service);
            lines.Flush();
        }
        if (service == Upload && IsTwo(protocol))
        {
            foreach (var line in new[] { "version 2", Agent, "ls-refs=unborn", "fetch=shallow", "object-format=sha1" }) lines.Line(line);
            lines.Flush();
            return to.ToArray();
        }
        var repo = Open();
        var all = Names(repo).SelectMany(n => n.Peeled is { } p && service == Upload ? new[] { (n.Ref, n.Id), (n.Ref + "^{}", p) } : [(n.Ref, n.Id)]).ToList();
        string can;
        if (service == Upload)
        {
            var head = repo.FindReference("HEAD");
            if (head?.Id is { } id) all.Insert(0, ("HEAD", id));
            can = "multi_ack multi_ack_detailed thin-pack side-band side-band-64k ofs-delta shallow deepen-relative no-progress include-tag no-done allow-tip-sha1-in-want allow-reachable-sha1-in-want" + (head is { Id: not null, SymbolicTarget: { } t } ? " symref=HEAD:" + t : "");
        }
        else
        {
            can = "report-status delete-refs side-band-64k quiet atomic ofs-delta";
            all.RemoveAll(n => closed?.Contains(n.Item1) == true);
        }
        can += " object-format=sha1 " + Agent;
        if (all.Count == 0) lines.Line($"{Zero} capabilities^{{}}\0{can}");
        for (var i = 0; i < all.Count; i++) lines.Line($"{all[i].Item2} {all[i].Item1}" + (i == 0 ? "\0" + can : ""));
        lines.Flush();
        return to.ToArray();
    }

    public static bool IsTwo(string? protocol) => protocol?.Split(':').Contains("version=2") == true;

    // ---- clone and fetch ------------------------------------------------------------------------------

    private sealed class Wish
    {
        public readonly List<ObjectId> Wants = new(), Has = new();
        public readonly HashSet<ObjectId> Ends = new(ObjectId.DigestComparer.Instance);
        public readonly HashSet<string> Can = new(StringComparer.Ordinal);
        public int? Depth;
        public bool Done;
    }

    /// <summary>Answers a request to git-upload-pack.</summary>
    public GitAnswer Send(Stream request, string? protocol)
    {
        try { return IsTwo(protocol) ? SendTwo(request) : SendOne(request); }
        catch (Exception e) when (e is InvalidDataException or KeyNotFoundException or EndOfStreamException or NotSupportedException)
        {
            var to = new MemoryStream();
            new PacketWriter(to).Line("ERR " + e.Message.Split('\n')[0]);
            return new(to.ToArray());
        }
    }

    private GitAnswer SendTwo(Stream request)
    {
        var from = new PacketReader(request);
        var to = new MemoryStream();
        var lines = new PacketWriter(to);
        var command = "";
        var kind = from.Next();
        for (; kind == Packet.Line; kind = from.Next())
            if (from.Text is var l && l.StartsWith("command=", StringComparison.Ordinal)) command = l[8..];
            else if (l.StartsWith("object-format=", StringComparison.Ordinal) && l != "object-format=sha1") throw new InvalidDataException("this repository uses SHA-1");
        if (kind == Packet.End || command == "") return new([]);
        var args = new List<string>();
        if (kind == Packet.Delimiter) while (from.Next() == Packet.Line) args.Add(from.Text);

        var repo = Open();
        if (command == "ls-refs")
        {
            var prefixes = args.Where(a => a.StartsWith("ref-prefix ", StringComparison.Ordinal)).Select(a => a[11..]).ToList();
            bool Asked(string name) => prefixes.Count == 0 || prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));
            if (Asked("HEAD") && repo.FindReference("HEAD") is { } head)
            {
                var target = args.Contains("symrefs") && head.SymbolicTarget is { } t ? " symref-target:" + t : "";
                if (head.Id is { } id) lines.Line($"{id} HEAD{target}");
                else if (args.Contains("unborn")) lines.Line($"unborn HEAD{target}");
            }
            foreach (var n in Names(repo).Where(n => Asked(n.Ref))) lines.Line($"{n.Id} {n.Ref}" + (n.Peeled is { } p && args.Contains("peel") ? $" peeled:{p}" : ""));
            lines.Flush();
            return new(to.ToArray());
        }
        if (command != "fetch") throw new InvalidDataException($"unknown command '{command}'");

        var wish = new Wish();
        foreach (var a in args) Take(wish, a);
        using var read = new ObjectReader(repo);
        Check(read, wish);
        if (!wish.Done)
        {
            var shared = wish.Has.Where(read.Has).ToList();
            lines.Line("acknowledgments");
            if (shared.Count == 0) lines.Line("NAK");
            foreach (var id in shared) lines.Line("ACK " + id);
            if (!Enough(read, wish, shared)) { lines.Flush(); return new(to.ToArray()); }
            lines.Line("ready");
            lines.Delimiter();
        }
        var (ends, extra) = Depth(read, wish);
        if (wish.Depth != null || wish.Ends.Count > 0)
        {
            lines.Line("shallow-info");
            Shallow(lines, wish, ends);
            lines.Delimiter();
        }
        lines.Line("packfile");
        return new(to.ToArray(), Pack(repo, read, wish, ends, extra), 65515);
    }

    /// <summary>The way git clients asked before 2018, and many programs that are not git still do.</summary>
    private GitAnswer SendOne(Stream request)
    {
        var from = new PacketReader(request);
        var to = new MemoryStream();
        var lines = new PacketWriter(to);
        var wish = new Wish();
        while (from.Next() == Packet.Line)
        {
            var line = from.Text;
            if (wish.Wants.Count == 0 && line.StartsWith("want ", StringComparison.Ordinal) && line.Length > 45)
            {
                wish.Can.UnionWith(line[45..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                line = line[..45];
            }
            Take(wish, line);
        }
        if (wish.Wants.Count == 0) return new([]);
        var repo = Open();
        using var read = new ObjectReader(repo);
        Check(read, wish);
        var (ends, extra) = Depth(read, wish);
        if (wish.Depth != null)
        {
            Shallow(lines, wish, ends);
            lines.Flush();
        }

        var how = wish.Can.Contains("multi_ack_detailed") ? 2 : wish.Can.Contains("multi_ack") ? 1 : 0;
        var (shared, ready, missed) = (new List<ObjectId>(), false, false);
        while (!wish.Done)
        {
            var kind = from.Next();
            if (kind == Packet.End) return new(to.ToArray());
            if (kind != Packet.Line)
            {
                if (how == 2 && shared.Count > 0 && !missed && !ready && Enough(read, wish, shared))
                {
                    ready = true;
                    lines.Line($"ACK {shared[^1]} ready");
                }
                if (shared.Count == 0 || how > 0) lines.Line("NAK");
                if (ready && wish.Can.Contains("no-done")) break;
                missed = false;
                continue;
            }
            var line = from.Text;
            if (line == "done") break;
            if (!line.StartsWith("have ", StringComparison.Ordinal)) throw new InvalidDataException($"'have' or 'done' expected, not '{line}'");
            var id = Id(line[5..]);
            if (read.Has(id))
            {
                shared.Add(id);
                if (how == 2) lines.Line($"ACK {id} common");
                else if (how == 1) lines.Line($"ACK {id} continue");
                else if (shared.Count == 1) lines.Line($"ACK {id}");
            }
            else
            {
                missed = true;
                if (how > 0 && shared.Count > 0 && Enough(read, wish, shared))
                {
                    lines.Line($"ACK {id} " + (how == 2 ? "ready" : "continue"));
                    ready = true;
                }
            }
        }
        if (shared.Count == 0) lines.Line("NAK");
        else if (how > 0) lines.Line("ACK " + shared[^1]);
        wish.Has.AddRange(shared);
        return new(to.ToArray(), Pack(repo, read, wish, ends, extra), wish.Can.Contains("side-band-64k") ? 65515 : wish.Can.Contains("side-band") ? 995 : 0);
    }

    private static ObjectId Id(string hex) => ObjectId.TryParse(hex, out var id) && id.Format == GitObjectFormat.Sha1 ? id : throw new InvalidDataException($"'{hex}' is not the name of an object");

    private static void Take(Wish wish, string line)
    {
        if (line.StartsWith("want ", StringComparison.Ordinal)) wish.Wants.Add(Id(line[5..]));
        else if (line.StartsWith("have ", StringComparison.Ordinal)) wish.Has.Add(Id(line[5..]));
        else if (line.StartsWith("shallow ", StringComparison.Ordinal)) wish.Ends.Add(Id(line[8..]));
        else if (line.StartsWith("deepen ", StringComparison.Ordinal)) wish.Depth = int.TryParse(line[7..], out var d) && d > 0 ? d : throw new InvalidDataException("wrong depth");
        else if (line == "done") wish.Done = true;
        else if (line.StartsWith("deepen-since ", StringComparison.Ordinal) || line.StartsWith("deepen-not ", StringComparison.Ordinal) || line.StartsWith("filter ", StringComparison.Ordinal))
            throw new InvalidDataException("this server knows --depth only, no other way to get a part of the history");
        else wish.Can.Add(line);
    }

    private static void Check(ObjectReader read, Wish wish)
    {
        if (wish.Wants.Count == 0) throw new InvalidDataException("nothing is asked for");
        foreach (var id in wish.Wants) if (!read.Has(id)) throw new InvalidDataException($"upload-pack: not our ref {id}");
        wish.Ends.RemoveWhere(id => !read.Has(id));
    }

    /// <summary>Whether all that is wanted leads back to something they have: asking them for more would not help.</summary>
    private static bool Enough(ObjectReader read, Wish wish, List<ObjectId> shared)
    {
        if (shared.Count == 0) return false;
        var has = shared.Select(id => read.Peel(id)?.Id ?? id).ToHashSet(ObjectId.DigestComparer.Instance);
        var oldest = has.Min(id => read.Commit(id).Time);
        foreach (var want in wish.Wants)
        {
            if (read.Peel(want) is not { Kind: GitObjectKind.Commit } p) continue;
            var met = new HashSet<ObjectId>(ObjectId.DigestComparer.Instance) { p.Id };
            var todo = new Stack<ObjectId>(met);
            var found = false;
            while (!found && todo.TryPop(out var id))
            {
                found = has.Contains(id);
                if (read.Commit(id).Time >= oldest) foreach (var parent in read.Commit(id).Parents) if (met.Add(parent)) todo.Push(parent);
            }
            if (!found) return false;
        }
        return true;
    }

    /// <summary>Where the history they get ends, and what they did not have because theirs ended sooner.</summary>
    private static (HashSet<ObjectId> Ends, List<ObjectId> Extra) Depth(ObjectReader read, Wish wish)
    {
        if (wish.Depth is not { } depth) return (new(wish.Ends, ObjectId.DigestComparer.Instance), []);
        var commits = wish.Wants.Select(w => read.Peel(w)).Where(p => p is { Kind: GitObjectKind.Commit }).Select(p => p!.Value.Id).ToList();
        HashSet<ObjectId> ends;
        if (depth == int.MaxValue) ends = new(ObjectId.DigestComparer.Instance);
        else if (wish.Can.Contains("deepen-relative")) ends = Selection.Ends(read, wish.Ends.Intersect(Selection.Back(read, commits, new HashSet<ObjectId>())), depth + 1);
        else ends = Selection.Ends(read, commits, depth);
        return (ends, wish.Ends.Where(e => !ends.Contains(e)).SelectMany(e => read.Commit(e).Parents).ToList());
    }

    private static void Shallow(PacketWriter lines, Wish wish, HashSet<ObjectId> ends)
    {
        if (wish.Depth == null) return;
        foreach (var id in ends) if (!wish.Ends.Contains(id)) lines.Line("shallow " + id);
        foreach (var id in wish.Ends) if (!ends.Contains(id)) lines.Line("unshallow " + id);
    }

    private static FileStream Pack(Repository repo, ObjectReader read, Wish wish, HashSet<ObjectId> ends, List<ObjectId> extra)
    {
        // How far the longer history goes back: past where theirs ended, and up to the new end.
        if (wish.Depth != null && ends.Count > 0 && extra.Count > 0)
        {
            var within = Selection.Back(read, wish.Wants.Select(w => read.Peel(w)!.Value).Where(p => p.Kind == GitObjectKind.Commit).Select(p => p.Id), ends);
            extra = extra.Where(within.Contains).ToList();
        }
        var tags = wish.Can.Contains("include-tag") ? Names(repo).Where(n => n.Peeled != null).Select(n => n.Id) : null;
        var ids = Selection.Lacking(read, wish.Wants.Concat(extra), wish.Has, ends, wish.Ends, tags);
        return Packing.Write(repo, read, ids, wish.Can.Contains("ofs-delta"));
    }

    // ---- push -----------------------------------------------------------------------------------------

    private sealed record Order(ObjectId? From, ObjectId? To, string Ref) { public string? No; }

    /// <summary>Answers a request to git-receive-pack: takes in what was pushed, and moves branches and tags.</summary>
    /// <param name="request">Has to be a file or in memory: it is read more than once.</param>
    public GitAnswer Take(Stream request)
    {
        var from = new PacketReader(request);
        var orders = new List<Order>();
        var can = new HashSet<string>(StringComparer.Ordinal);
        while (from.Next() == Packet.Line)
        {
            var line = from.Text;
            if (line.StartsWith("shallow ", StringComparison.Ordinal)) continue; // what is missing shows when the pack is read
            if (line.IndexOf('\0') is >= 0 and var nul)
            {
                can.UnionWith(line[(nul + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                line = line[..nul];
            }
            var parts = line.Split(' ', 3);
            if (parts.Length != 3) throw new InvalidDataException("This is not a push");
            orders.Add(new(parts[0] == Zero ? null : Id(parts[0]), parts[1] == Zero ? null : Id(parts[1]), parts[2]));
        }
        if (orders.Count == 0) return new([]); // a client trying whether it may

        var repo = Open();
        var unpacked = "ok";
        if (orders.Any(o => o.To != null))
            try
            {
                using var pack = Scratch.CreateFile(128 * 1024);
                request.CopyTo(pack);
                Packing.TakeIn(repo, pack);
                using var read = new ObjectReader(repo);
                foreach (var o in orders.Where(o => o.To != null))
                    if (!read.Has(o.To!.Value)) throw new InvalidDataException($"{o.To} is missing");
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or IOException or KeyNotFoundException)
            {
                unpacked = e.Message.Split('\n')[0];
                foreach (var o in orders) o.No = "unpacker error";
            }

        string? Setting(string name) => repo.Configuration.LastOrDefault(e => e.Section == "receive" && e.Subsection == null && e.Name == name)?.Value;
        var head = repo.FindReference("HEAD")?.SymbolicTarget;
        foreach (var o in orders.Where(o => o.No == null))
        {
            var branch = o.Ref.StartsWith("refs/heads/", StringComparison.Ordinal);
            if (!o.Ref.StartsWith("refs/", StringComparison.Ordinal) || !RefName.IsValid(o.Ref)) o.No = "funny refname";
            else if (closed?.Contains(o.Ref) == true) o.No = "deny updating a hidden ref";
            else if (orders.Count(x => x.Ref == o.Ref) > 1) o.No = "named twice";
            else if (o.To == null && o.Ref == head) o.No = "deletion of the current branch prohibited";
            else if (o.To == null && Setting("denydeletes") == "true") o.No = "deletion prohibited";
            else if (o is { To: { } to } && branch)
            {
                using var read = new ObjectReader(repo);
                if (read.Read(to)?.Kind != GitObjectKind.Commit) o.No = "a branch must be a commit";
                else if (o.From is { } was && Setting("denynonfastforwards") == "true" && read.Has(was) && !Selection.Back(read, [to], new HashSet<ObjectId> { was }).Contains(was)) o.No = "non-fast-forward";
            }
        }

        if (can.Contains("atomic"))
        {
            if (orders.All(o => o.No == null)) Move(orders);
            if (orders.Any(o => o.No != null)) foreach (var o in orders) o.No ??= "atomic push failure";
        }
        else foreach (var o in orders.Where(o => o.No == null)) Move([o]);

        var to_ = new MemoryStream();
        if (can.Contains("report-status"))
        {
            var report = new PacketWriter(to_);
            report.Line("unpack " + unpacked);
            foreach (var o in orders) report.Line(o.No == null ? "ok " + o.Ref : $"ng {o.Ref} {o.No}");
            report.Flush();
            if (can.Contains("side-band-64k"))
            {
                var text = to_.ToArray();
                to_ = new MemoryStream();
                var lines = new PacketWriter(to_);
                for (var at = 0; at < text.Length; at += 65515) lines.Data(text.AsSpan(at, Math.Min(65515, text.Length - at)), band: 1);
                lines.Flush();
            }
        }
        return new(to_.ToArray()) { Moved = orders.Where(o => o.No == null).Select(o => o.Ref).ToList() };

        void Move(List<Order> some)
        {
            try
            {
                GitRepo.Patiently(() => repo.UpdateReferences(some.Select(o => new GitReferenceUpdate(o.Ref, o.From is { } f ? new GitReferenceValue(f) : null, o.To is { } t ? new GitReferenceValue(t) : null)).ToList(),
                    new GitIdentity("ChangeGraph", "server@localhost", DateTimeOffset.Now), "push"));
            }
            catch (GitReferenceConflictException) { foreach (var o in some) o.No = "somebody else has changed it meanwhile"; }
            catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or KeyNotFoundException or ArgumentException) { foreach (var o in some) o.No = "failed to update ref"; }
        }
    }
}

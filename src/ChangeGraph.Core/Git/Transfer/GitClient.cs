using System.Text;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

/// <summary>What another repository has: its branches and tags, and which of them it has checked out.</summary>
internal sealed record Offered(Dictionary<string, ObjectId> Refs, Dictionary<string, ObjectId> Peeled, ObjectId? Head, string? HeadTarget);

/// <summary>Git's client side: asks another repository what it has, gets what is missing here, and sends what is missing there.</summary>
/// <param name="says">Gets the lines that the other side has for the user.</param>
internal sealed class GitClient(Repository repo, IConnection to, Action<string>? says = null, Action<long>? progress = null)
{
    private readonly HashSet<string> _can = new(StringComparer.Ordinal);
    private bool _two;

    private static CgException Wrong(string what) => new("The other side answered something that is not git: " + what);

    private Packet Next(PacketReader from)
    {
        Packet kind;
        try { kind = from.Next(); }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or HttpRequestException or IOException) { throw new CgException("The connection broke off: " + e.Message); }
        if (kind == Packet.Line && from.Data.StartsWith("ERR "u8)) throw new CgException("The other side says: " + from.Text[4..]);
        return kind;
    }

    private static ObjectId Id(string hex) => ObjectId.TryParse(hex, out var id) && id.Format == GitObjectFormat.Sha1 ? id : throw Wrong(hex);

    public Offered Greet(string service)
    {
        var from = new PacketReader(to.Greeting());
        var kind = Next(from);
        if (kind == Packet.Line && from.Text == "# service=" + service) { Next(from); kind = Next(from); }
        var (refs, peeled) = (new Dictionary<string, ObjectId>(StringComparer.Ordinal), new Dictionary<string, ObjectId>(StringComparer.Ordinal));
        ObjectId? head = null;
        string? target = null;
        if (kind == Packet.Line && from.Text == "version 2")
        {
            _two = true;
            while (Next(from) == Packet.Line)
            {
                _can.Add(from.Text);
                if (from.Text.StartsWith("fetch=", StringComparison.Ordinal)) _can.UnionWith(from.Text[6..].Split(' ').Select(x => "fetch " + x));
            }
            Sha1();
            using var ask = Request(l => { l.Line("symrefs"); l.Line("peel"); if (_can.Contains("ls-refs=unborn")) l.Line("unborn"); l.Line("ref-prefix HEAD"); l.Line("ref-prefix refs/heads/"); l.Line("ref-prefix refs/tags/"); l.Line("ref-prefix " + GitRepo.HiddenRef); }, "ls-refs");
            from = new PacketReader(to.Ask(ask));
            while ((kind = Next(from)) == Packet.Line)
            {
                var words = from.Text.Split(' ');
                if (words.Length < 2) throw Wrong(from.Text);
                foreach (var w in words.Skip(2))
                    if (w.StartsWith("symref-target:", StringComparison.Ordinal) && words[1] == "HEAD") target = w[14..];
                    else if (w.StartsWith("peeled:", StringComparison.Ordinal)) peeled[words[1]] = Id(w[7..]);
                if (words[0] == "unborn") continue;
                Met(words[1], Id(words[0]));
            }
        }
        else
        {
            if (kind == Packet.Line && from.Text == "version 1") kind = Next(from);
            for (var first = true; kind == Packet.Line; kind = Next(from), first = false)
            {
                var line = from.Text;
                if (line.StartsWith("shallow ", StringComparison.Ordinal)) continue;
                if (first && line.IndexOf('\0') is >= 0 and var nul)
                {
                    _can.UnionWith(line[(nul + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    line = line[..nul];
                    target = _can.FirstOrDefault(c => c.StartsWith("symref=HEAD:", StringComparison.Ordinal))?[12..];
                    Sha1();
                }
                if (line.Length < 42 || line[40] != ' ') throw Wrong(line);
                var name = line[41..];
                if (name is "capabilities^{}" or ".have") continue;
                if (name.EndsWith("^{}", StringComparison.Ordinal)) peeled[name[..^3]] = Id(line[..40]);
                else Met(name, Id(line[..40]));
            }
        }
        return new(refs, peeled, head, target);

        void Met(string name, ObjectId id)
        {
            if (name == "HEAD") head = id;
            else if (RefName.IsValid(name)) refs[name] = id;
        }

        void Sha1()
        {
            if (_can.Any(c => c.StartsWith("object-format=", StringComparison.Ordinal) && c != "object-format=sha1")) throw new CgException("The other repository uses SHA-256 object names, which cg does not know yet");
        }
    }

    private MemoryStream Request(Action<PacketWriter> args, string command)
    {
        var text = new MemoryStream();
        var lines = new PacketWriter(text);
        lines.Line("command=" + command);
        if (_can.Contains("object-format=sha1")) lines.Line("object-format=sha1");
        lines.Delimiter();
        args(lines);
        lines.Flush();
        text.Position = 0;
        return text;
    }

    // ---- fetch ----------------------------------------------------------------------------------------

    /// <summary>Gets objects with all that leads there, except what these commits have.</summary>
    /// <returns>How many came.</returns>
    public int Get(IReadOnlyCollection<ObjectId> wants, IReadOnlyCollection<ObjectId> has)
    {
        if (wants.Count == 0) return 0;
        var ends = Shallow(repo);
        using var pack = Receive(wants, has, ends, last: false);
        try { return Packing.TakeIn(repo, pack, ends); }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException) { throw new CgException("What was sent is not taken in: " + e.Message); }
    }

    /// <summary>Looks into a commit there without keeping anything of it.</summary>
    /// <param name="seen">One that was looked into before: what it had is not sent again.</param>
    /// <param name="look">Gets the objects that came, until it returns.</param>
    public void Look(ObjectId want, ObjectId? seen, Action<Func<ObjectId, GitObject?>> look)
    {
        using var pack = Receive([want], seen is { } s ? [s] : [], new(), last: true);
        try
        {
            using var apart = new IncomingPack(repo);
            using var wire = new WirePack(repo, apart, default);
            wire.Ingest(pack);
            look(wire.Find);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException) { throw new CgException("What was sent is not taken in: " + e.Message); }
    }

    /// <param name="last">Only the last commit is of interest, and what was sent has to stand for itself.</param>
    private FileStream Receive(IReadOnlyCollection<ObjectId> wants, IReadOnlyCollection<ObjectId> has, HashSet<ObjectId> ends, bool last)
    {
        MemoryStream ask;
        if (_two)
            ask = Request(l =>
            {
                foreach (var w in last ? new[] { "ofs-delta", "no-progress" } : ["thin-pack", "ofs-delta", "no-progress", "include-tag"]) l.Line(w);
                if (last && has.Count == 0 && _can.Contains("fetch shallow")) l.Line("deepen 1");
                foreach (var id in ends) l.Line("shallow " + id);
                foreach (var id in wants) l.Line("want " + id);
                foreach (var id in has) l.Line("have " + id);
                l.Line("done");
            }, "fetch");
        else
        {
            var lines = new PacketWriter(ask = new MemoryStream());
            var can = string.Join(' ', new[] { "multi_ack_detailed", "multi_ack", "side-band-64k", "side-band", "thin-pack", "ofs-delta", "no-progress", "include-tag", "object-format=sha1" }
                .Where(_can.Contains).Where(c => !last || c is not ("thin-pack" or "include-tag")).Where(c => !(c == "multi_ack" && _can.Contains("multi_ack_detailed")) && !(c == "side-band" && _can.Contains("side-band-64k"))));
            foreach (var (id, i) in wants.Select((id, i) => (id, i))) lines.Line($"want {id}" + (i == 0 ? " " + can : ""));
            foreach (var id in ends) lines.Line("shallow " + id);
            lines.Flush();
            foreach (var id in has) lines.Line("have " + id);
            lines.Line("done");
            ask.Position = 0;
        }
        using (ask)
        {
            var stream = to.Ask(ask);
            var from = new PacketReader(stream);
            var pack = Scratch.CreateFile(128 * 1024);
            if (_two)
            {
                while (Next(from) is var kind && !(kind == Packet.Line && from.Text == "packfile"))
                    if (kind is Packet.Flush or Packet.End) throw new CgException("The other side sent nothing");
                Unband(from, pack);
            }
            else
            {
                // One answer for every "have" that is known there, and one to "done".
                while (true)
                {
                    if (Next(from) != Packet.Line) throw Wrong("no ACK");
                    var words = from.Text.Split(' ');
                    if (words[0] == "NAK" || words[0] == "ACK" && words.Length == 2) break;
                    if (words[0] != "ACK") throw Wrong(from.Text);
                }
                if (_can.Contains("side-band-64k") || _can.Contains("side-band")) Unband(from, pack);
                else Copy(stream, pack);
            }
            pack.Position = 0;
            return pack;
        }
    }

    /// <summary>The commits that the history here ends at, when it is only a part of all.</summary>
    public static HashSet<ObjectId> Shallow(Repository repo)
    {
        var file = Path.Combine(repo.CommonDirectory, "shallow");
        return File.Exists(file) ? File.ReadAllLines(file).Where(l => l.Length == 40).Select(Id).ToHashSet() : new();
    }

    private void Copy(Stream from, Stream file)
    {
        var buffer = new byte[65536];
        for (int n; (n = from.Read(buffer)) > 0; progress?.Invoke(file.Length)) file.Write(buffer, 0, n);
    }

    /// <summary>Takes apart what comes in three bands: the thing itself, words for the user, and a last word.</summary>
    private void Unband(PacketReader from, Stream into)
    {
        var words = new StringBuilder();
        Packet kind;
        while ((kind = Next(from)) == Packet.Line)
        {
            if (from.Data.Length == 0) continue;
            var data = from.Data[1..];
            if (from.Data[0] == 1)
            {
                into.Write(data);
                progress?.Invoke(into.Length);
            }
            else if (from.Data[0] == 2) Words(Encoding.UTF8.GetString(data));
            else throw new CgException("The other side says: " + Encoding.UTF8.GetString(data).Trim());
        }
        if (kind == Packet.End) throw new CgException("The connection broke off");
        Words("\n");

        void Words(string text)
        {
            foreach (var c in text)
                if (c is '\n' or '\r') { if (c == '\n' && words.ToString().TrimEnd() is { Length: > 0 } line) says?.Invoke(line); words.Clear(); }
                else if (!char.IsControl(c)) words.Append(c); // nothing that would steer the terminal
        }
    }

    // ---- push -----------------------------------------------------------------------------------------

    /// <summary>Has branches and tags moved there, and sends what they need.</summary>
    /// <param name="orders">Full names, what each is there now and what it is to be; null removes it.</param>
    /// <param name="there">All that is there: with it goes all that leads to it.</param>
    /// <returns>What was refused, and why.</returns>
    public Dictionary<string, string> Put(IReadOnlyList<(string Ref, ObjectId? From, ObjectId? To)> orders, IEnumerable<ObjectId> there) => Put(orders, file =>
    {
        using var read = new ObjectReader(repo);
        var ends = Shallow(repo);
        Packing.Write(repo, read, Selection.Lacking(read, orders.Where(o => o.To != null).Select(o => o.To!.Value), there, ends, ends), _can.Contains("ofs-delta"), file);
    });

    /// <param name="write">Writes the pack with what is needed.</param>
    public Dictionary<string, string> Put(IReadOnlyList<(string Ref, ObjectId? From, ObjectId? To)> orders, Action<FileStream> write)
    {
        if (orders.Any(o => o.To == null) && !_can.Contains("delete-refs")) throw new CgException("The other side does not let anyone remove branches");
        if (!_can.Contains("report-status")) throw new CgException("The other side does not say what became of a push");
        using var request = Scratch.CreateFile(65536);
        var lines = new PacketWriter(request);
        var can = "report-status" + string.Concat(new[] { "side-band-64k", "object-format=sha1" }.Where(_can.Contains).Select(c => " " + c)) + (_can.Any(c => c.StartsWith("agent=", StringComparison.Ordinal)) ? " agent=git/2.0-changegraph" : "");
        var zero = new string('0', 40);
        for (var i = 0; i < orders.Count; i++) lines.Line($"{orders[i].From?.ToString() ?? zero} {orders[i].To?.ToString() ?? zero} {orders[i].Ref}" + (i == 0 ? "\0 " + can : ""));
        lines.Flush();
        if (orders.Any(o => o.To != null)) write(request);
        request.Position = 0;
        var from = new PacketReader(to.Ask(request));
        if (_can.Contains("side-band-64k"))
        {
            var report = new MemoryStream();
            Unband(from, report);
            report.Position = 0;
            from = new PacketReader(report);
        }
        if (Next(from) != Packet.Line || !from.Text.StartsWith("unpack ", StringComparison.Ordinal)) throw Wrong("no report");
        var unpacked = from.Text[7..];
        var no = orders.ToDictionary(o => o.Ref, _ => "no word about it", StringComparer.Ordinal);
        while (Next(from) == Packet.Line)
        {
            var words = from.Text.Split(' ', 3);
            if (words.Length < 2 || !no.ContainsKey(words[1])) continue;
            if (words[0] == "ok") no.Remove(words[1]);
            else no[words[1]] = words.Length > 2 ? words[2] : "refused";
        }
        if (unpacked != "ok" && no.Count > 0) foreach (var name in no.Keys.ToList()) no[name] = unpacked;
        return no;
    }
}

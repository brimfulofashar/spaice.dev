namespace VersionControl.Git;

internal sealed record RemoteRefs(GitObjectFormat Format, Dictionary<string, ObjectId> Refs,
    ObjectId? Head, string? HeadTarget, Dictionary<string, ObjectId> Peeled);

internal sealed class UploadPack(IGitConnection connection)
{
    private readonly Dictionary<string, string> _capabilities = new(StringComparer.Ordinal);
    private string _format = "sha1";

    internal async Task<RemoteRefs> DiscoverAsync(CancellationToken token)
    {
        var stream = await connection.ExchangeAsync(default, token).ConfigureAwait(false);
        var packets = new GitPackets(stream);
        var kind = await packets.ReadAsync(token).ConfigureAwait(false);
        if (kind == PacketKind.Data && packets.Text == "# service=git-upload-pack")
        {
            if (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Flush) throw Malformed();
            kind = await packets.ReadAsync(token).ConfigureAwait(false);
        }
        if (kind != PacketKind.Data || packets.Text != "version 2")
            throw new NotSupportedException("The remote did not advertise Git protocol version 2.");
        while (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Flush)
        {
            if (packets.Data.IsEmpty || _capabilities.Count >= 128) throw Malformed();
            string[] pair = packets.Text.Split('=', 2);
            if (!_capabilities.TryAdd(pair[0], pair.Length == 1 ? "" : pair[1])) throw Malformed();
        }
        if (!_capabilities.ContainsKey("ls-refs") || !_capabilities.ContainsKey("fetch"))
            throw new NotSupportedException("Remote lacks required Git protocol commands.");
        _format = _capabilities.GetValueOrDefault("object-format", "sha1");
        var format = _format switch
        {
            "sha1" => GitObjectFormat.Sha1, "sha256" => GitObjectFormat.Sha256,
            _ => throw new NotSupportedException("Unsupported remote object format.")
        };

        var request = Command("ls-refs");
        request.Line("symrefs");
        request.Line("peel");
        if (Supports("ls-refs", "unborn")) request.Line("unborn");
        stream = await connection.ExchangeAsync(request.Finish(), token).ConfigureAwait(false);
        packets = new GitPackets(stream);
        var refs = new Dictionary<string, ObjectId>(StringComparer.Ordinal);
        var peeled = new Dictionary<string, ObjectId>(StringComparer.Ordinal);
        ObjectId? head = null;
        string? headTarget = null;
        int budget = 32 << 20;
        while (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Flush)
        {
            if (packets.Data.IsEmpty || (budget -= packets.WireLength) < 0) throw Malformed();
            string[] fields = packets.Text.Split(' ');
            if (fields.Length < 2) throw Malformed();
            string name = fields[1];
            if (name != "HEAD") RefName.FromStorage(name);
            if (fields[0] != "unborn")
            {
                var id = ParseId(fields[0], format);
                if (name == "HEAD")
                {
                    if (head != null) throw Malformed();
                    head = id;
                }
                else if (!refs.TryAdd(name, id)) throw Malformed();
            }
            foreach (string field in fields.AsSpan(2))
            {
                if (field.StartsWith("symref-target:", StringComparison.Ordinal) && name == "HEAD")
                    headTarget = RefName.FromStorage(field[14..]).Value;
                if (field.StartsWith("peeled:", StringComparison.Ordinal) &&
                    !peeled.TryAdd(name, ParseId(field[7..], format))) throw Malformed();
            }
        }
        return new(format, refs, head, headTarget, peeled);
    }

    internal async Task<HashSet<ObjectId>> ReceiveAsync(Stream pack, GitObjectFormat format, GitFetchOptions options,
        IEnumerable<ObjectId> wants, IEnumerable<ObjectId> haves, IReadOnlySet<ObjectId> shallow,
        IProgress<long>? progress, CancellationToken token, long maxPackBytes = 8L << 30)
    {
        var request = Command("fetch");
        request.Line("thin-pack");
        request.Line("ofs-delta");
        request.Line("no-progress");
        if (options.Tags == GitFetchTags.Auto && options.ExactCommit == null) request.Line("include-tag");
        if (options.Depth != null || options.Deepen != null || options.Unshallow || shallow.Count > 0)
        {
            if (!Supports("fetch", "shallow")) throw new NotSupportedException("Remote lacks shallow fetch support.");
            foreach (var id in shallow) request.Line($"shallow {id}");
            if (options.Deepen != null) request.Line("deepen-relative");
            if ((options.Unshallow ? int.MaxValue : options.Depth ?? options.Deepen) is { } depth)
                request.Line(FormattableString.Invariant($"deepen {depth}"));
        }
        foreach (var id in wants.Distinct())
        {
            token.ThrowIfCancellationRequested();
            request.Line($"want {id}");
        }
        foreach (var id in haves.Distinct())
        {
            token.ThrowIfCancellationRequested();
            request.Line($"have {id}");
        }
        request.Line("done");
        var response = await connection.ExchangeAsync(request.Finish(), token).ConfigureAwait(false);
        var packets = new GitPackets(response);
        var next = new HashSet<ObjectId>(shallow);
        int budget = 32 << 20;
        while (true)
        {
            await packets.ReadAsync(token).ConfigureAwait(false);
            if (packets.Data.IsEmpty || (budget -= packets.WireLength) < 0) throw Malformed();
            string header = packets.Text;
            if (header == "packfile") break;
            if (header is not ("shallow-info" or "acknowledgments")) throw Malformed();
            while (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Delimiter)
            {
                if (packets.Data.IsEmpty || (budget -= packets.WireLength) < 0) throw Malformed();
                string line = packets.Text;
                if (header == "acknowledgments")
                {
                    if (line is "NAK" or "ready") continue;
                    if (!line.StartsWith("ACK ", StringComparison.Ordinal)) throw Malformed();
                    _ = ParseId(line[4..], format);
                }
                else if (line.StartsWith("unshallow ", StringComparison.Ordinal))
                {
                    if (!next.Remove(ParseId(line[10..], format))) throw Malformed();
                }
                else if (line.StartsWith("shallow ", StringComparison.Ordinal)) next.Add(ParseId(line[8..], format));
                else throw Malformed();
            }
        }

        long bytes = 0;
        while (true)
        {
            if (await packets.ReadAsync(token).ConfigureAwait(false) == PacketKind.Flush) break;
            if (packets.Data.IsEmpty) throw Malformed();
            var data = packets.Data;
            switch (data.Span[0])
            {
                case 1:
                    bytes += data.Length - 1;
                    if (bytes > maxPackBytes) throw new NotSupportedException($"Incoming pack exceeds {maxPackBytes} bytes.");
                    await pack.WriteAsync(data[1..], token).ConfigureAwait(false);
                    progress?.Report(bytes);
                    break;
                case 2: break; // Drain diagnostics without exposing remote text.
                case 3: throw new GitFetchRejectedException("Remote failed while producing a pack.");
                default: throw Malformed();
            }
        }
        if (bytes == 0) throw Malformed();
        return next;
    }

    private PacketRequest Command(string name)
    {
        var request = new PacketRequest();
        request.Line("command=" + name);
        if (_capabilities.ContainsKey("object-format")) request.Line("object-format=" + _format);
        request.Delimiter();
        return request;
    }

    private bool Supports(string command, string feature) =>
        _capabilities[command].Split(' ').Contains(feature, StringComparer.Ordinal);

    private static ObjectId ParseId(string text, GitObjectFormat format) =>
        ObjectId.TryParse(text, out var id) && id.Format == format && text.AsSpan().ContainsAnyExcept('0')
            ? id : throw Malformed();

    private static InvalidDataException Malformed() => new("Malformed Git upload-pack response.");
}

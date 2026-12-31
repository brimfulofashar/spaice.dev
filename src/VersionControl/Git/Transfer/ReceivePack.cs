namespace VersionControl.Git;

// Receive-pack uses the original advertisement and command format, even
// when the same repository serves fetches using protocol v2.
internal sealed class ReceivePack(IGitConnection connection, GitObjectFormat format)
{
    private readonly HashSet<string> _capabilities = new(StringComparer.Ordinal);
    private readonly string _name = format == GitObjectFormat.Sha1 ? "sha1" : "sha256";
    private readonly string _zero = new('0', format.ByteLength() * 2);

    internal async Task<Dictionary<string, ObjectId>> DiscoverAsync(CancellationToken token)
    {
        var stream = await connection.ExchangeAsync(default, token).ConfigureAwait(false);
        var packets = new GitPackets(stream, receivePack: true);
        var kind = await packets.ReadAsync(token).ConfigureAwait(false);
        if (kind == PacketKind.Data && packets.Data.Span.StartsWith("# service="u8))
        {
            if (packets.Text != "# service=git-receive-pack" ||
                await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Flush) throw Malformed();
            kind = await packets.ReadAsync(token).ConfigureAwait(false);
        }
        var result = new Dictionary<string, ObjectId>(StringComparer.Ordinal);
        int budget = 32 << 20;
        bool first = true;
        while (kind != PacketKind.Flush)
        {
            if (packets.Data.IsEmpty || (budget -= packets.WireLength) < 0) throw Malformed();
            var data = packets.Data.Span;
            if (data.StartsWith("shallow "u8)) throw new NotSupportedException("Pushing to shallow remotes is unsupported.");
            if (first)
            {
                first = false;
                int nul = data.IndexOf((byte)0);
                if (nul < 0) throw Malformed();
                var caps = MetadataFile.Decode(data[(nul + 1)..]).TrimEnd('\n');
                foreach (var cap in caps.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (!_capabilities.Add(cap) || _capabilities.Count > 128) throw Malformed();
                var formats = _capabilities.Where(c => c.StartsWith("object-format=", StringComparison.Ordinal)).ToArray();
                if (formats.Length > 1 || (formats.Length == 0 ? "object-format=sha1" : formats[0]) != "object-format=" + _name)
                    throw new NotSupportedException("The remote has a different object format.");
                data = data[..nul];
            }
            string line = MetadataFile.Decode(data).TrimEnd('\n');
            int split = line.IndexOf(' ');
            if (split != _zero.Length || !ObjectId.TryParse(line.AsSpan(0, split), out var id)) throw Malformed();
            string name = line[(split + 1)..];
            if (line[..split] == _zero)
            {
                if (name != "capabilities^{}") throw Malformed();
            }
            else if (name != ".have" && (!name.StartsWith("refs/", StringComparison.Ordinal) ||
                !RefName.IsValid(name) || !result.TryAdd(name, id))) throw Malformed();
            kind = await packets.ReadAsync(token).ConfigureAwait(false);
        }
        if (first) throw Malformed();
        return result;
    }

    internal async Task EndWithoutCommandsAsync(CancellationToken token)
    {
        if (connection is SshConnection)
            await connection.ExchangeAsync("0000"u8.ToArray(), token).ConfigureAwait(false);
        await connection.CompleteAsync(token).ConfigureAwait(false);
    }

    internal GitPushRefResult[] Select(PushBatch batch, bool atomic)
    {
        if (!_capabilities.Contains("report-status"))
            throw new NotSupportedException("Remote cannot report push results.");
        if (atomic && !_capabilities.Contains("atomic"))
            throw new NotSupportedException("Remote does not support atomic push.");
        if (!_capabilities.Contains("delete-refs"))
            foreach (var command in batch.Pending.Where(r => r.Target == null).ToArray())
                batch.Reject(command.Name, "Remote does not support deletion.");
        return batch.Commands(atomic);
    }

    internal void WriteCommands(Stream output, GitPushRefResult[] commands, bool atomic)
    {
        var request = new PacketRequest();
        string? capabilities = "report-status";
        if (atomic) capabilities += " atomic";
        if (_capabilities.Contains("object-format=" + _name)) capabilities += " object-format=" + _name;
        foreach (var command in commands)
        {
            string from = command.Previous?.ToString() ?? _zero;
            string to = command.Target?.ToString() ?? _zero;
            request.Line($"{from} {to} {command.Name}", capabilities);
            capabilities = null;
        }
        output.Write(request.Finish().Span);
    }

    internal async Task ReportAsync(Stream request, GitPushRefResult[] commands, PushBatch batch,
        bool atomic, CancellationToken token)
    {
        var input = await connection.SendAsync(request, token).ConfigureAwait(false);
        var packets = new GitPackets(input, receivePack: true);
        if (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Data ||
            !packets.Data.Span.StartsWith("unpack "u8)) throw Malformed();
        bool unpacked = packets.Text == "unpack ok";
        var missing = commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        var reports = new List<(string Name, string? Reason)>();
        while (await packets.ReadAsync(token).ConfigureAwait(false) != PacketKind.Flush)
        {
            string line = packets.Text;
            if (line.Length < 4 || !(line.StartsWith("ok ", StringComparison.Ordinal) ||
                line.StartsWith("ng ", StringComparison.Ordinal))) throw Malformed();
            int split = line.IndexOf(' ', 3);
            string name = split == -1 ? line[3..] : line[3..split];
            if (!missing.Remove(name)) throw Malformed();
            string? reason = null;
            if (!unpacked) reason = "Remote unpack failed.";
            else if (line[0] == 'n') reason = split < 0 ? "Remote rejected ref." : Reason(line[(split + 1)..]);
            else if (split >= 0) throw Malformed();
            if (atomic) reports.Add((name, reason));
            else Record(name, reason);
        }
        if (missing.Count != 0) throw Malformed();
        if (atomic)
        {
            if (reports.Any(r => r.Reason != null) && reports.Any(r => r.Reason == null)) throw Malformed();
            foreach (var report in reports) Record(report.Name, report.Reason);
        }

        void Record(string name, string? reason)
        {
            if (reason == null) batch.Accept(name);
            else batch.Reject(name, reason);
        }
    }

    // Server text may contain paths, credentials or hook output.
    private static string Reason(string message) => message switch
    {
        "non-fast-forward" => "Remote denied non-fast-forward.",
        "deletion prohibited" => "Remote denied deletion.",
        "pre-receive hook declined" or "hook declined" => "Remote hook rejected ref.",
        "atomic push failure" or "atomic transaction failed" => "Atomic batch rejected.",
        "failed to update ref" or "cannot lock ref" => "Remote ref changed or locked.",
        _ => "Remote rejected ref."
    };

    private static InvalidDataException Malformed() => new("Malformed receive-pack response.");
}

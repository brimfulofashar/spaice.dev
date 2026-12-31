using System.Buffers;
using System.Buffers.Text;
using System.Text;

namespace VersionControl.Git;

internal enum PacketKind { Flush, Delimiter, ResponseEnd, Data }

// Packet lengths include the four ASCII hex digits. Control packets have
// their own lengths. An empty data packet (0004) is distinct from a flush.
internal sealed class GitPackets(Stream input, bool receivePack = false)
{
    internal const int Limit = 65520;
    private readonly byte[] _buffer = new byte[Limit];
    internal int WireLength { get; private set; }
    internal ReadOnlyMemory<byte> Data { get; private set; }

    internal async ValueTask<PacketKind> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        await input.ReadExactlyAsync(_buffer.AsMemory(0, 4), token).ConfigureAwait(false);
        if (!Utf8Parser.TryParse(_buffer.AsSpan(0, 4), out int length, out int used, 'X') ||
            used != 4 || length == 3 || length > Limit) throw new InvalidDataException("Invalid Git packet length.");
        var payload = _buffer.AsMemory(0, Math.Max(0, length - 4));
        if (!payload.IsEmpty) await input.ReadExactlyAsync(payload, token).ConfigureAwait(false);
        WireLength = length;
        Data = payload;
        if (payload.Span.StartsWith("ERR "u8) && !receivePack)
            throw new GitFetchRejectedException("The remote refused the Git request.");
        return length switch
        {
            0 => PacketKind.Flush,
            1 => PacketKind.Delimiter,
            2 => PacketKind.ResponseEnd,
            _ => PacketKind.Data
        };
    }

    internal string Text => MetadataFile.Decode(Data.Span).TrimEnd('\n');
}

internal sealed class PacketRequest
{
    private readonly ArrayBufferWriter<byte> _buffer = new();
    internal void Line(string line, string? capabilities = null)
    {
        if (line.AsSpan().ContainsAny('\n', '\r', '\0')) throw new InvalidDataException("Invalid Git protocol line.");
        if (capabilities != null)
        {
            if (capabilities.AsSpan().ContainsAny('\n', '\r', '\0')) throw new InvalidDataException("Invalid Git capabilities.");
            line += "\0 " + capabilities;
        }
        int length = Encoding.UTF8.GetByteCount(line) + 5;
        if (length > GitPackets.Limit || _buffer.WrittenCount > (32 << 20) - length)
            throw new NotSupportedException("Git request exceeds its size limit.");
        var bytes = _buffer.GetSpan(length);
        Utf8Formatter.TryFormat(length, bytes, out _, new StandardFormat('x', 4));
        Encoding.UTF8.GetBytes(line, bytes[4..]);
        bytes[length - 1] = (byte)'\n';
        _buffer.Advance(length);
    }
    internal void Delimiter() => _buffer.Write("0001"u8);
    internal ReadOnlyMemory<byte> Finish()
    {
        _buffer.Write("0000"u8);
        return _buffer.WrittenMemory;
    }
}

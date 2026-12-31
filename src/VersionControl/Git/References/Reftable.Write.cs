using System.IO.Compression;
using System.Text;
using static System.Buffers.Binary.BinaryPrimitives;

namespace VersionControl.Git;

internal sealed partial class Reftable
{
    internal sealed class Batch
    {
        internal readonly Dictionary<string, GitReference?> Refs = new(StringComparer.Ordinal);
        internal readonly Dictionary<LogKey, Log?> Logs = [];
        internal bool Empty => Refs.Count == 0 && Logs.Count == 0;
    }

    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static Log Entry(ObjectId? old, ObjectId? next, GitIdentity actor, string message)
    {
        using var detail = new MemoryStream();
        WriteString(detail, actor.Name);
        WriteString(detail, actor.Email);
        WriteNumber(detail, (ulong)actor.When.ToUnixTimeSeconds());
        Span<byte> offset = stackalloc byte[2];
        WriteInt16BigEndian(offset, (short)actor.When.Offset.TotalMinutes);
        detail.Write(offset);
        WriteString(detail, message + "\n");
        return new(old, next, detail.ToArray());
    }

    // The block size field stays zero for unaligned tables. Index positions
    // refer to the start of each block on disk, including the file header
    // for the first block and accounting for compression in the log section.
    internal void Write(Stream output, Batch batch, bool compact, CancellationToken token)
    {
        ulong next = checked(Max + 1);
        ulong min = compact && Max != 0 ? Min : next;
        int header = format == GitObjectFormat.Sha1 ? 24 : 28;
        Span<byte> footer = stackalloc byte[header + 44];
        footer.Clear();
        "REFT"u8.CopyTo(footer);
        footer[4] = header == 24 ? (byte)1 : (byte)2;
        WriteUInt64BigEndian(footer[8..], min);
        WriteUInt64BigEndian(footer[16..], next);
        if (header == 28) "s256"u8.CopyTo(footer[24..]);
        output.Write(footer[..header]);

        var refs = new Section(output, 'r', header);
        var comparer = Comparer<string>.Create(RefStore.CompareNames);
        if (compact)
        {
            foreach (var (name, value) in batch.Refs)
            {
                if (value == null) Refs.Remove(name);
                else Refs[name] = value;
                Indexes[name] = next;
            }
            foreach (var (key, value) in batch.Logs)
            {
                if (value == null) Logs.Remove(key);
                else Logs[key] = value.Value;
            }
            foreach (var (name, value) in Refs.OrderBy(pair => pair.Key, comparer))
                WriteRef(name, value, Indexes[name]);
        }
        else
            foreach (var (name, value) in batch.Refs.OrderBy(pair => pair.Key, comparer))
                WriteRef(name, value, next);
        WriteUInt64BigEndian(footer[header..], refs.Finish());
        var logs = new Section(output, 'g', header);
        if (compact)
        {
            foreach (var (key, value) in Logs.OrderBy(pair => pair.Key.Name, comparer).ThenByDescending(pair => pair.Key.Index))
                WriteLog(key, value);
        }
        else
            foreach (var (key, value) in batch.Logs.OrderBy(pair => pair.Key.Name, comparer).ThenByDescending(pair => pair.Key.Index))
                WriteLog(key, value);

        if (!logs.Empty) WriteUInt64BigEndian(footer[(header + 24)..], logs.Start);
        WriteUInt64BigEndian(footer[(header + 32)..], logs.Finish());
        WriteUInt32BigEndian(footer[^4..], Crc32.Append(0, footer[..^4]));
        output.Write(footer);

        void WriteRef(string name, GitReference? value, ulong index)
        {
            token.ThrowIfCancellationRequested();
            int type = value == null ? 0 : value.SymbolicTarget != null ? 3 : value.PeeledId.HasValue ? 2 : 1;
            int payload = value?.SymbolicTarget is { } target ? 10 + Utf8.GetByteCount(target) : 2 * format.ByteLength();
            var data = refs.Begin(Utf8.GetBytes(name), type, 10 + payload);
            WriteNumber(data, index - min);
            if (value == null) return;
            if (value.SymbolicTarget != null) WriteString(data, value.SymbolicTarget);
            else
            {
                WriteId(data, value.Id);
                if (value.PeeledId.HasValue) WriteId(data, value.PeeledId);
            }
        }

        void WriteLog(LogKey key, Log? value)
        {
            token.ThrowIfCancellationRequested();
            var bytes = new byte[Utf8.GetByteCount(key.Name) + 9];
            Utf8.GetBytes(key.Name, bytes);
            WriteUInt64BigEndian(bytes.AsSpan(^8), ~key.Index);
            int payload = value.HasValue ? 2 * format.ByteLength() + value.Value.Detail.Length : 0;
            var data = logs.Begin(bytes, value.HasValue ? 1 : 0, payload);
            if (value is not { } entry) return;
            WriteId(data, entry.Old);
            WriteId(data, entry.New);
            data.Write(entry.Detail);
        }
    }

    private void WriteId(Stream stream, ObjectId? id)
    {
        Span<byte> bytes = stackalloc byte[format.ByteLength()];
        if (id.HasValue) id.Value.CopyTo(bytes);
        else bytes.Clear();
        stream.Write(bytes);
    }

    private sealed class Section(Stream output, char kind, int header)
    {
        internal readonly ulong Start = output.Position == header ? 0 : (ulong)output.Position;
        private Block _block = new(output.Position == header ? header : 0);
        private Block? _index;
        internal bool Empty => _block.Empty;

        // Aim for 32 KiB before compression. A single long record can use a
        // larger block, subject to the format's 24-bit length limit.
        internal Stream Begin(byte[] key, int type, int payload)
        {
            if (!_block.Empty && _block.Data.Length + key.Length + payload + 20 > 32 * 1024)
            {
                _index ??= new Block(0);
                Flush();
                _block = new Block(0);
            }
            _block.Key(key, type);
            return _block.Data;
        }

        private void Flush()
        {
            if (_index != null)
            {
                _index.Key(_block.LastKey, 0);
                WriteNumber(_index.Data, output.Position == header ? 0 : (ulong)output.Position);
            }
            _block.Emit(output, kind);
            if (output.Position + header + 44 > ReftableStack.MaxTable)
                throw new NotSupportedException("Reftable exceeds the 32 MiB table limit.");
        }

        internal ulong Finish()
        {
            if (Empty) return 0;
            Flush();
            if (_index == null) return 0;
            ulong offset = (ulong)output.Position;
            _index.Emit(output, 'i');
            return offset;
        }
    }

    private sealed class Block(int header)
    {
        internal readonly MemoryStream Data = new();
        private readonly List<int> _restarts = [];
        private int _records;
        internal byte[] LastKey { get; private set; } = [];
        internal bool Empty => _records == 0;

        internal void Key(byte[] key, int type)
        {
            int prefix = 0;
            if (_records++ % 16 == 0)
                _restarts.Add(header + 4 + (int)Data.Length);
            else prefix = key.AsSpan().CommonPrefixLength(LastKey);
            if (Data.Length > 0xffffff || _restarts.Count > ushort.MaxValue) throw TooLarge();
            WriteNumber(Data, (ulong)prefix);
            WriteNumber(Data, (ulong)(((key.Length - prefix) << 3) | type));
            Data.Write(key.AsSpan(prefix));
            LastKey = key;
        }

        private int Finish()
        {
            Span<byte> tmp = stackalloc byte[3];
            foreach (int offset in _restarts)
            {
                Put24(tmp, offset);
                Data.Write(tmp);
            }
            WriteUInt16BigEndian(tmp, (ushort)_restarts.Count);
            Data.Write(tmp[..2]);
            int length = header + 4 + (int)Data.Length;
            return length <= 0xffffff ? length : throw TooLarge();
        }

        internal void Emit(Stream output, char kind)
        {
            Span<byte> prefix = stackalloc byte[4];
            prefix[0] = (byte)kind;
            Put24(prefix[1..], Finish());
            output.Write(prefix);
            if (kind != 'g') Data.WriteTo(output);
            else
            {
                using var z = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true);
                Data.WriteTo(z);
            }
        }

        private static NotSupportedException TooLarge() =>
            new("Reftable writes require each encoded block to fit in 16 MiB.");
    }

    private static void Put24(Span<byte> destination, int value)
    {
        destination[0] = (byte)(value >> 16);
        destination[1] = (byte)(value >> 8);
        destination[2] = (byte)value;
    }

    private static void WriteString(Stream output, string text)
    {
        byte[] bytes = Utf8.GetBytes(text);
        WriteNumber(output, (ulong)bytes.Length);
        output.Write(bytes);
    }

    private static void WriteNumber(Stream output, ulong value)
    {
        Span<byte> bytes = stackalloc byte[10];
        int start = bytes.Length;
        bytes[--start] = (byte)(value & 127);
        while ((value >>= 7) != 0) bytes[--start] = (byte)(128 | (--value & 127));
        output.Write(bytes[start..]);
    }
}

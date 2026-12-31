using System.IO.Compression;
using static System.Buffers.Binary.BinaryPrimitives;

namespace VersionControl.Git;

// Tables are immutable. Fold them in publication order, including tombstones.
// Point reads need only the ref section. Writers and pruning also read the logs.
internal sealed partial class Reftable(GitObjectFormat format, bool includeLogs)
{
    internal readonly record struct LogKey(string Name, ulong Index);
    internal readonly record struct Log(ObjectId? Old, ObjectId? New, byte[] Detail);

    internal readonly Dictionary<string, GitReference> Refs = new(StringComparer.Ordinal);
    internal readonly Dictionary<string, ulong> Indexes = new(StringComparer.Ordinal);
    internal readonly Dictionary<LogKey, Log> Logs = [];
    internal ulong Min { get; private set; }
    internal ulong Max { get; private set; }
    private int _records;
    private long _expanded;

    // Keep earlier enumerations isolated from later additions and deletions.
    // Preserve cumulative limits when only the tail of a stack needs decoding.
    internal Reftable(Reftable prefix) : this(prefix.Format, false)
    {
        Refs = new(prefix.Refs, StringComparer.Ordinal);
        Min = prefix.Min;
        Max = prefix.Max;
        _records = prefix._records;
        _expanded = prefix._expanded;
    }

    private GitObjectFormat Format => format;

    private const int MaxKey = 4 * 4096 + 9;
    private const int MaxRecords = 1_000_000;
    private const long MaxExpanded = 128L << 20;
    private static InvalidDataException Corrupt() => new("Malformed reftable.");

    internal void Add(byte[] file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (file.Length < 92 || !file.AsSpan(0, 4).SequenceEqual("REFT"u8)) throw Corrupt();
        int header = file[4] switch { 1 => 24, 2 => 28, _ => throw Corrupt() };
        int end = file.Length - header - 44;
        if (end < header || !file.AsSpan(0, header).SequenceEqual(file.AsSpan(end, header)) ||
            Crc32.Append(0, file.AsSpan(end, file.Length - end - 4)) != ReadUInt32BigEndian(file.AsSpan(^4)))
            throw Corrupt();
        if (header == 24 ? format != GitObjectFormat.Sha1 :
            !file.AsSpan(24, 4).SequenceEqual(format == GitObjectFormat.Sha1 ? "sha1"u8 : "s256"u8))
            throw new InvalidDataException("Reftable hash algorithm does not match the repository.");
        int alignment = UInt24(file.AsSpan(5));
        ulong min = ReadUInt64BigEndian(file.AsSpan(8)), max = ReadUInt64BigEndian(file.AsSpan(16));
        if (min > max || Max != 0 && min <= Max) throw Corrupt();
        if (Max == 0) Min = min;
        Max = max;
        int refEnd = end, log = 0, logEnd = end;
        for (int i = 0; i < 5; i++)
        {
            ulong offset = ReadUInt64BigEndian(file.AsSpan(end + header + 8 * i));
            if (i == 1) offset >>= 5;
            if (offset == 0) continue;
            if (offset < (ulong)header || offset >= (ulong)end) throw Corrupt();
            if (i == 3) log = (int)offset;
            if (i == 4) logEnd = (int)offset;
            if (i <= 3) refEnd = Math.Min(refEnd, (int)offset);
        }
        if (header == end) return;
        int at = header;
        if (file[header] == 'g')
        {
            if (log != 0 && log != header) throw Corrupt();
            log = refEnd = header;
        }
        byte[] previous = [];
        while (at < refEnd && file[at] == 'r')
        {
            int origin = at == header ? 0 : at;
            int length = BlockLength(file, at, refEnd);
            if (length > refEnd - origin || origin + length <= at + 4) throw Corrupt();
            ReadBlock(file.AsSpan(at + 4, origin + length - at - 4), at + 4 - origin,
                false, min, ref previous, token);
            at = origin + length;
            // Git can omit padding on the last block of a section.
            if (at < refEnd && file[at] == 0 && alignment > length)
            {
                int next = Math.Min(refEnd, origin + alignment);
                if (file.AsSpan(at, next - at).ContainsAnyExcept((byte)0)) throw Corrupt();
                at = next;
            }
        }
        // Index blocks may have several levels. Footer pointers target the
        // root, so a sequential scan can encounter lower levels first.
        if (at < refEnd && (at == header || file[at] is not ((byte)'i' or (byte)'o'))) throw Corrupt();
        if (log == 0) return;
        if (log >= logEnd || file[log] != 'g' || logEnd < end && file[logEnd] != 'i') throw Corrupt();
        if (!includeLogs) return;
        at = log;
        previous = [];
        while (at < logEnd && file[at] == 'g')
        {
            int prefix = at == header ? header + 4 : 4;
            int length = BlockLength(file, at, logEnd) - prefix;
            if (length < 5 || (_expanded += length) > MaxExpanded) throw Corrupt();
            at += 4;
            byte[] data = Inflate(file, ref at, logEnd, length, token);
            ReadBlock(data, prefix, true, min, ref previous, token);
        }
        if (at != logEnd && (logEnd == end || file[at] != 'i')) throw Corrupt();
    }

    private static int UInt24(ReadOnlySpan<byte> bytes) => bytes[0] << 16 | bytes[1] << 8 | bytes[2];

    private static int BlockLength(byte[] file, int at, int end) =>
        at <= end - 4 ? UInt24(file.AsSpan(at + 1)) : throw Corrupt();

    private static byte[] Inflate(byte[] file, ref int at, int end, int length, CancellationToken token)
    {
        byte[] result = GC.AllocateUninitializedArray<byte>(length);
        using var input = new MemoryStream(file, at, end - at, writable: false);
        using var z = new ZLibStream(input, CompressionMode.Decompress, leaveOpen: true);
        int n, written = 0;
        while (written < length && (n = z.Read(result.AsSpan(written))) != 0)
        {
            token.ThrowIfCancellationRequested();
            written += n;
        }
        if (written != length || z.ReadByte() != -1) throw Corrupt();
        int used = (int)input.Position;
        uint adler = SmallInflater.Adler32(result);
#if NET10_0
        // .NET 10 leaves the input positioned after the entire last read,
        // which may include the start of the next compressed log block.
        Span<byte> checksum = stackalloc byte[4];
        WriteUInt32BigEndian(checksum, adler);
        var consumed = file.AsSpan(at, used);
        int match = consumed.IndexOf(checksum);
        if (match < 0) throw Corrupt();
        if (consumed[(match + 1)..].IndexOf(checksum) < 0) used = match + 4;
        else
        {
            using var exact = new ExactInput(file, at, end - at);
            using var retry = new ZLibStream(exact, CompressionMode.Decompress);
            retry.ReadExactly(result);
            if (retry.ReadByte() != -1) throw Corrupt();
            used = (int)exact.Position;
        }
#endif
        if (used < 6 || ReadUInt32BigEndian(file.AsSpan(at + used - 4)) != adler) throw Corrupt();
        at += used;
        return result;
    }

#if NET10_0
    private sealed class ExactInput(byte[] file, int offset, int count) : MemoryStream(file, offset, count, false)
    {
        public override int Read(byte[] buffer, int index, int size) => base.Read(buffer, index, Math.Min(size, 1));
        public override int Read(Span<byte> buffer) => base.Read(buffer[..Math.Min(buffer.Length, 1)]);
    }
#endif

    private void ReadBlock(ReadOnlySpan<byte> block, int prefix, bool log, ulong min,
        ref byte[] previous, CancellationToken token)
    {
        if (block.Length < 5) throw Corrupt();
        int restarts = ReadUInt16BigEndian(block[^2..]);
        int end = block.Length - 2 - 3 * restarts;
        if (end <= 0 || restarts == 0 || UInt24(block[end..]) != prefix) throw Corrupt();
        var cursor = new Cursor(block[..end]);
        int restart = end;
        while (cursor.Remaining.Length > 0)
        {
            token.ThrowIfCancellationRequested();
            if (++_records > MaxRecords) throw new InvalidDataException("Reftable record limit exceeded.");
            int offset = prefix + end - cursor.Remaining.Length;
            int shared = cursor.Count();
            if (restart < block.Length - 2 && UInt24(block[restart..]) == offset)
            {
                if (shared != 0) throw Corrupt();
                restart += 3;
            }
            int encoded = cursor.Count();
            int suffix = encoded >> 3, type = encoded & 7;
            if (shared > previous.Length || suffix > MaxKey - shared || (_expanded += shared + suffix) > MaxExpanded)
                throw Corrupt();
            byte[] key = new byte[shared + suffix];
            previous.AsSpan(0, shared).CopyTo(key);
            cursor.Take(suffix).CopyTo(key.AsSpan(shared));
            if (key.AsSpan().SequenceCompareTo(previous) <= 0) throw Corrupt();
            previous = key;
            if (log)
            {
                if (key.Length <= 9 || key[^9] != 0 || type > 1) throw Corrupt();
                var id = new LogKey(Name(key.AsSpan(..^9)), ~ReadUInt64BigEndian(key.AsSpan(^8)));
                if (id.Index > Max) throw Corrupt();
                if (type == 0) Logs.Remove(id);
                else
                {
                    var old = cursor.Id(format);
                    var next = cursor.Id(format);
                    var detail = cursor.Remaining;
                    cursor.Sized();
                    cursor.Sized();
                    cursor.Number();
                    cursor.Take(2);
                    cursor.Sized();
                    Logs[id] = new(old, next, detail[..(detail.Length - cursor.Remaining.Length)].ToArray());
                }
            }
            else
            {
                string name = Name(key);
                ulong delta = cursor.Number();
                if (delta > Max - min) throw Corrupt();
                if (type == 0)
                {
                    Refs.Remove(name);
                    Indexes.Remove(name);
                    continue;
                }
                Refs[name] = type switch
                {
                    1 or 2 => new(name, cursor.Id(format) ?? throw Corrupt(), null,
                        type == 2 ? cursor.Id(format) ?? throw Corrupt() : null),
                    3 => new(name, null, RefName.FromStorage(MetadataFile.Decode(cursor.Sized())).Value),
                    _ => throw Corrupt()
                };
                if (includeLogs) Indexes[name] = min + delta;
            }
        }
        if (restart != block.Length - 2) throw Corrupt();
    }

    private static string Name(ReadOnlySpan<byte> key)
    {
        var name = MetadataFile.Decode(key);
        if (!RefName.IsValid(name) || name.Contains('/') && !name.StartsWith("refs/", StringComparison.Ordinal))
            throw Corrupt();
        return name;
    }

    private ref struct Cursor(ReadOnlySpan<byte> data)
    {
        internal ReadOnlySpan<byte> Remaining = data;

        internal ReadOnlySpan<byte> Take(int size)
        {
            if ((uint)size > (uint)Remaining.Length) throw Corrupt();
            var value = Remaining[..size];
            Remaining = Remaining[size..];
            return value;
        }

        internal ulong Number()
        {
            byte b = Take(1)[0];
            ulong result = (uint)b & 127;
            while (b >= 128)
            {
                if (result >= ulong.MaxValue >> 7) throw Corrupt();
                b = Take(1)[0];
                result = ((result + 1) << 7) | ((uint)b & 127);
            }
            return result;
        }

        internal int Count()
        {
            ulong n = Number();
            return n <= int.MaxValue ? (int)n : throw Corrupt();
        }
        internal ReadOnlySpan<byte> Sized() => Take(Count());

        internal ObjectId? Id(GitObjectFormat algorithm)
        {
            var bytes = Take(algorithm.ByteLength());
            return bytes.ContainsAnyExcept((byte)0) ? new ObjectId(bytes) : null;
        }
    }
}

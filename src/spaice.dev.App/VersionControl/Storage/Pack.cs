using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VersionControl.Storage;

internal enum PackKind : byte
{
    /// <summary>A text, named by its SHA-256.</summary>
    Object = 1,
    Change = 2,

    /// <summary>A change that resolves a conflict. Every snapshot has to know these, so they can be found without reading all changes.</summary>
    Resolution = 3,

    /// <summary>What a git commit stands for (KnownCommit), named by the commit.</summary>
    Commit = 4,

    /// <summary>What a person decided about a dependency or a break, named by what it says.</summary>
    Decision = 5,

    /// <summary>What code was written for and what it does for that (Note), named by what it says.</summary>
    Task = 6,
    Conversation = 7,
    Description = 8,
    Purpose = 9,
}

/// <summary>
/// A file holding many texts and changes: a repository of 20,000 changes has some 60,000 of them, and a file for each
/// is slow to read and takes ten times the space. A pack is written once, flushed to the disk and then never changed.
///
///   "CGPACK1\n"   the entries, each compressed (zlib)   the index   the end
///   index: per entry, in order of name: name (32), kind (1), 3 unused, length (4), length unpacked (4), offset (8), SHA-256 (32)
///   end:   offset of the index (8), number of entries (4), 4 unused, SHA-256 of the index (32), "CGPACK1\n"
/// </summary>
internal sealed class Pack : IDisposable
{
    private const int Record = 84, Tail = 56;
    private static ReadOnlySpan<byte> Magic => "CGPACK1\n"u8;

    public string Path { get; }
    public long Size { get; }
    public int Count { get; }
    private readonly SafeFileHandle _file;
    private readonly byte[] _index;
    private readonly byte[] _sum;
    private readonly long _end;

    /// <exception cref="InvalidDataException">It is not a whole pack.</exception>
    public Pack(string path)
    {
        Path = path;
        _file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
        try
        {
            Size = RandomAccess.GetLength(_file);
            if (Size < Magic.Length + Tail) throw new InvalidDataException("it is cut off");
            var tail = Bytes(Size - Tail, Tail);
            if (!tail.AsSpan(48).SequenceEqual(Magic)) throw new InvalidDataException("its end is missing");
            _end = BinaryPrimitives.ReadInt64LittleEndian(tail);
            Count = BinaryPrimitives.ReadInt32LittleEndian(tail.AsSpan(8));
            _sum = tail[16..48];
            if (Count < 0 || _end < Magic.Length || _end + (long)Count * Record + Tail != Size) throw new InvalidDataException("its index does not fit");
            _index = Bytes(_end, Count * Record);
        }
        catch
        {
            _file.Dispose();
            throw;
        }
    }

    public void Dispose() => _file.Dispose();

    private byte[] Bytes(long offset, int length)
    {
        var bytes = new byte[length];
        for (var got = 0; got < length;)
        {
            var n = RandomAccess.Read(_file, bytes.AsSpan(got), offset + got);
            if (n == 0) throw new InvalidDataException("it is cut off");
            got += n;
        }
        return bytes;
    }

    public ReadOnlySpan<byte> Name(int i) => _index.AsSpan(i * Record, 32);
    public PackKind Kind(int i) => (PackKind)_index[i * Record + 32];
    private int Length(int i) => BinaryPrimitives.ReadInt32LittleEndian(_index.AsSpan(i * Record + 36));
    public int Stored(int i) => Length(i);
    public int Plain(int i) => BinaryPrimitives.ReadInt32LittleEndian(_index.AsSpan(i * Record + 40));
    private long Offset(int i) => BinaryPrimitives.ReadInt64LittleEndian(_index.AsSpan(i * Record + 44));
    public ReadOnlySpan<byte> Sum(int i) => _index.AsSpan(i * Record + 52, 32);

    public int Find(ReadOnlySpan<byte> name)
    {
        int lo = 0, hi = Count - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var c = Name(mid).SequenceCompareTo(name);
            if (c == 0) return mid;
            if (c < 0) lo = mid + 1; else hi = mid - 1;
        }
        return -1;
    }

    /// <summary>An entry as it is stored (zlib).</summary>
    public byte[] Raw(int i)
    {
        if (Offset(i) < Magic.Length || Length(i) < 0 || Offset(i) + Length(i) > _end) throw new InvalidDataException("its index does not fit");
        return Bytes(Offset(i), Length(i));
    }

    public byte[] Read(int i) => Unpack(Raw(i), Plain(i));

    /// <summary>Whether the index is what was written.</summary>
    public bool IndexIsWhole => SHA256.HashData(_index).AsSpan().SequenceEqual(_sum);

    /// <summary>Whether an entry is what was written.</summary>
    public bool IsWhole(int i)
    {
        try { return Plain(i) >= 0 && SHA256.HashData(Read(i)).AsSpan().SequenceEqual(Sum(i)); }
        catch (Exception e) when (e is InvalidDataException or IOException) { return false; }
    }

    // ---- making them ---------------------------------------------------------------------------

    public static byte[] Compress(byte[] plain)
    {
        using var ms = new MemoryStream(plain.Length / 2 + 32);
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, leaveOpen: true)) z.Write(plain);
        return ms.ToArray();
    }

    /// <param name="length">Its length unpacked, or -1.</param>
    public static byte[] Unpack(byte[] raw, int length = -1)
    {
        using var z = new ZLibStream(new MemoryStream(raw), CompressionMode.Decompress);
        if (length >= 0)
        {
            var plain = new byte[length];
            if (z.ReadAtLeast(plain, length, throwOnEndOfStream: false) != length || z.ReadByte() != -1) throw new InvalidDataException("an entry has another length");
            return plain;
        }
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>A name in the index: a SHA-256 as it is, the id of a change in ASCII, a git commit after eight zeros.</summary>
    public static byte[] NameOf(string id)
    {
        var name = new byte[32];
        if (id.Length == 64) Convert.FromHexString(id, name, out _, out _);
        else if (id.Length == 40 && id.All(char.IsAsciiHexDigitLower)) Convert.FromHexString(id, name.AsSpan(8, 20), out _, out _);
        else if (id.Length is > 0 and < 32 && id.All(char.IsAsciiLetterOrDigit)) Encoding.ASCII.GetBytes(id, name);
        else throw new CgException($"'{id}' is not the name of a change or object");
        return name;
    }

    public static string IdOf(ReadOnlySpan<byte> name) => name[0] == 0 ? Convert.ToHexStringLower(name.Slice(8, 20)) : Encoding.ASCII.GetString(name).TrimEnd('\0');

    /// <summary>The id of any entry, whatever its kind: a SHA-256 has no eight zeros in a row at its start or end.</summary>
    public static string Spelled(ReadOnlySpan<byte> name)
        => name[..8].IndexOfAnyExcept((byte)0) < 0 || name[24..].IndexOfAnyExcept((byte)0) < 0 ? IdOf(name) : Convert.ToHexStringLower(name);

    public sealed record Entry(byte[] Name, PackKind Kind, byte[] Raw, int Plain, byte[] Sum);

    public static Entry Make(string id, PackKind kind, byte[] plain) => new(NameOf(id), kind, Compress(plain), plain.Length, SHA256.HashData(plain));

    /// <summary>Writes a pack into <paramref name="folder"/>; it is on the disk when this returns.</summary>
    public static string Write(string folder, IEnumerable<Entry> entries)
    {
        Directory.CreateDirectory(folder);
        var path = System.IO.Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Ids.New('p')}.pack");
        var part = path + ".cg-tmp";
        try
        {
            using (var s = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                s.Write(Magic);
                long at = Magic.Length;
                var records = new List<byte[]>();
                foreach (var e in entries)
                {
                    s.Write(e.Raw);
                    var r = new byte[Record];
                    e.Name.CopyTo(r, 0);
                    r[32] = (byte)e.Kind;
                    BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(36), e.Raw.Length);
                    BinaryPrimitives.WriteInt32LittleEndian(r.AsSpan(40), e.Plain);
                    BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(44), at);
                    e.Sum.CopyTo(r, 52);
                    records.Add(r);
                    at += e.Raw.Length;
                }
                records.Sort((a, b) => a.AsSpan(0, 32).SequenceCompareTo(b.AsSpan(0, 32)));
                var index = new byte[records.Count * Record];
                for (var i = 0; i < records.Count; i++) records[i].CopyTo(index, i * Record);
                s.Write(index);
                var tail = new byte[Tail];
                BinaryPrimitives.WriteInt64LittleEndian(tail, at);
                BinaryPrimitives.WriteInt32LittleEndian(tail.AsSpan(8), records.Count);
                SHA256.HashData(index).CopyTo(tail, 16);
                Magic.CopyTo(tail.AsSpan(48));
                s.Write(tail);
                s.Flush(true);
            }
            Files.Move(part, path);
            return path;
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* verify --repair removes it */ }
            throw;
        }
    }
}

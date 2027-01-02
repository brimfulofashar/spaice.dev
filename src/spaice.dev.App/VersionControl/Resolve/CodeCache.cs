using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VersionControl.Storage;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// Keeps how files split into units and tokens (.cg/cache/…/code), by what is in them: a recording resolves the whole
/// project, and all but a few of its files are the same as the last time.
/// </summary>
/// <param name="path">The file it is kept in, which belongs to one version of cg and its grammars.</param>
/// <param name="seen">Where it is kept what the project's tests showed.</param>
public sealed class CodeCache(string path, string? seen = null)
{
    private (DateTime Time, SeenTypes Types)? _seen;

    /// <summary>What the project's tests showed, as it is now.</summary>
    internal SeenTypes? Seen
    {
        get
        {
            if (seen == null) return null;
            lock (_saving)
            {
                var time = File.GetLastWriteTimeUtc(seen);
                if (_seen is not { } known || known.Time != time) _seen = known = (time, SeenTypes.Load(seen));
                return known.Types;
            }
        }
    }

    private static readonly byte[] Magic = "CGCODE01"u8.ToArray();

    /// <summary>What the file had when it was read: where in it each entry is.</summary>
    private sealed record Kept(byte[] Data, Dictionary<string, (int At, int Length)> Known);

    private Kept? _kept;
    private readonly object _saving = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _new = new(StringComparer.Ordinal);

    private static string KeyOf(string text, Language language) => language.Name + " " + Hashing.Sha256(text);

    private Kept Load()
    {
        var known = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        try
        {
            if (!File.Exists(path)) return new Kept([], known);
            var bytes = Files.Read(path);
            if (bytes.Length < 48 || !bytes.AsSpan(0, 8).SequenceEqual(Magic) || !SHA256.HashData(bytes.AsSpan(0, bytes.Length - 32)).AsSpan().SequenceEqual(bytes.AsSpan(bytes.Length - 32))) return new Kept([], known);
            using var r = new BinaryReader(new MemoryStream(bytes, 8, bytes.Length - 40));
            var count = r.ReadInt32();
            var entries = new List<(string Key, int Length)>(count);
            for (var i = 0; i < count; i++) entries.Add((r.ReadString(), r.ReadInt32()));
            var at = 8 + (int)r.BaseStream.Position;
            foreach (var (key, length) in entries) { known[key] = (at, length); at += length; }
            return new Kept(bytes, known);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new Kept([], new(StringComparer.Ordinal)); }
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(string File, string Text), ParsedFile> _read = new();

    /// <summary>A file that was read with this cache before, or reads it.</summary>
    internal ParsedFile Read(string file, string text, Language? language, Func<ParsedFile> parse)
    {
        if (_read.TryGetValue((file, text), out var had)) return had;
        var now = language != null ? Get(file, text, language) ?? parse() : parse();
        // Without its tokens it would be taken apart again each time: then it is better got from what was noted of it since.
        if (now.Tokens != null || language == null || now.Markup != null) _read[(file, text)] = now;
        return now;
    }

    /// <summary>A file as it was read before, with its tokens, or null.</summary>
    internal ParsedFile? Get(string file, string text, Language language)
    {
        Kept kept;
        lock (_new) kept = _kept ??= Load();
        var key = KeyOf(text, language);
        var packed = _new.TryGetValue(key, out var fresh) ? new MemoryStream(fresh) : kept.Known.TryGetValue(key, out var where) ? new MemoryStream(kept.Data, where.At, where.Length) : null;
        if (packed == null) return null;
        try
        {
            using var z = new ZLibStream(packed, CompressionMode.Decompress);
            using var plain = new MemoryStream();
            z.CopyTo(plain);
            plain.Position = 0;
            using var r = new BinaryReader(plain);
            var names = new string[r.Read7BitEncodedInt()];
            for (var i = 0; i < names.Length; i++) names[i] = string.Intern(r.ReadString());
            ParsedUnit Unit(ParsedUnit? parent)
            {
                var kind = names[r.Read7BitEncodedInt()];
                var name = names[r.Read7BitEncodedInt()];
                var u = new ParsedUnit { Kind = kind, Name = parent == null ? file : name, StartLine = r.Read7BitEncodedInt(), EndLine = r.Read7BitEncodedInt() - 1, Ordinal = r.Read7BitEncodedInt(), Parent = parent };
                for (var n = r.Read7BitEncodedInt(); n > 0; n--) u.Children.Add(Unit(u));
                return u;
            }
            var errors = r.ReadBoolean();
            var root = Unit(null);
            var toks = new Tok[r.Read7BitEncodedInt()];
            var line = 0;
            for (var i = 0; i < toks.Length; i++)
            {
                var flags = r.Read7BitEncodedInt();
                line += (flags & 256) != 0 ? r.ReadInt32() : flags >> 9;
                toks[i] = new Tok
                {
                    Kind = (TokKind)(flags & 7), NewLine = (flags & 8) != 0, Adjacent = (flags & 16) != 0, Var = (flags & 32) != 0, Reserved = (flags & 64) != 0, Hole = (flags & 128) != 0,
                    Line = line, Text = names[r.Read7BitEncodedInt()], Match = r.Read7BitEncodedInt() - 1,
                };
            }
            return new ParsedFile { Path = file, Language = language, Lines = Text.Lines.Split(text), Root = root, HasSyntaxErrors = errors, Tokens = toks };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or IndexOutOfRangeException) { return null; }
    }

    /// <summary>Notes a file that was not there, right after its tokens were read.</summary>
    internal void Add(ParsedFile f, Tok[] toks)
    {
        var names = new List<string>();
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        int Name(string s)
        {
            if (!index.TryGetValue(s, out var i)) { index[s] = i = names.Count; names.Add(s); }
            return i;
        }
        using var body = new MemoryStream();
        using (var w = new BinaryWriter(body, Encoding.UTF8, leaveOpen: true))
        {
            void Unit(ParsedUnit u)
            {
                w.Write7BitEncodedInt(Name(u.Kind));
                w.Write7BitEncodedInt(Name(u.Parent == null ? "" : u.Name));
                w.Write7BitEncodedInt(u.StartLine);
                w.Write7BitEncodedInt(u.EndLine + 1);
                w.Write7BitEncodedInt(u.Ordinal);
                w.Write7BitEncodedInt(u.Children.Count);
                foreach (var c in u.Children) Unit(c);
            }
            w.Write(f.HasSyntaxErrors);
            Unit(f.Root);
            w.Write7BitEncodedInt(toks.Length);
            var line = 0;
            foreach (var t in toks)
            {
                var down = t.Line - line;
                var far = down is < 0 or > 1 << 20;
                w.Write7BitEncodedInt((int)t.Kind | (t.NewLine ? 8 : 0) | (t.Adjacent ? 16 : 0) | (t.Var ? 32 : 0) | (t.Reserved ? 64 : 0) | (t.Hole ? 128 : 0) | (far ? 256 : down << 9));
                if (far) w.Write(down);
                w.Write7BitEncodedInt(Name(t.Text));
                w.Write7BitEncodedInt(t.Match + 1);
                line = t.Line;
            }
        }
        using var file = new MemoryStream();
        using (var z = new ZLibStream(file, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(z, Encoding.UTF8))
        {
            w.Write7BitEncodedInt(names.Count);
            foreach (var n in names) w.Write(n);
            w.Flush();
            body.Position = 0;
            body.CopyTo(z);
        }
        _new[KeyOf(string.Concat(f.Lines), f.Language!)] = file.ToArray();
    }

    /// <summary>Writes it when enough is new to be worth it, leaving out what the files at hand do not have any more. Of other languages than theirs it says nothing.</summary>
    internal void Save(IReadOnlyCollection<ParsedFile> files)
    {
        // Several views of the code may be read side by side.
        lock (_saving) Write(files);
    }

    private void Write(IReadOnlyCollection<ParsedFile> files)
    {
        var added = new Dictionary<string, byte[]>(_new, StringComparer.Ordinal);
        if (added.Count < 8 || added.Count * 20 < files.Count) return;
        Kept kept;
        lock (_new) kept = _kept ??= Load();
        var known = kept.Known;
        var keep = files.Where(f => f.Language != null).Select(f => KeyOf(string.Concat(f.Lines), f.Language!)).Distinct().Where(k => added.ContainsKey(k) || known.ContainsKey(k)).ToList();
        static string LanguageOf(string key) => key[..key.IndexOf(' ')];
        var here = files.Where(f => f.Language != null).Select(f => f.Language!.Name).ToHashSet(StringComparer.Ordinal);
        keep.AddRange(known.Keys.Where(k => !here.Contains(LanguageOf(k))));
        ReadOnlySpan<byte> Bytes(string k) => added.TryGetValue(k, out var fresh) ? fresh : kept.Data.AsSpan(known[k].At, known[k].Length);
        using var ms = new MemoryStream();
        using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(keep.Count);
            foreach (var k in keep) { w.Write(k); w.Write(Bytes(k).Length); }
            foreach (var k in keep) w.Write(Bytes(k));
        }
        ms.Write(SHA256.HashData(ms.GetBuffer().AsSpan(0, (int)ms.Length)));
        // It only saves time.
        try { Files.Write(path, ms.ToArray(), durable: false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        lock (_new)
        {
            _kept = null;
            foreach (var k in added.Keys) _new.TryRemove(k, out _);
        }
    }
}

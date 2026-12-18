using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChangeGraph.Storage;

public static class Ids
{
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>A random id: prefix + 16 base32 chars (80 bits).</summary>
    public static string New(char prefix)
    {
        Span<byte> bytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(bytes);
        var sb = new StringBuilder(17).Append(prefix);
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        return sb.ToString();
    }

    public static string Short(string id) => id.Length > 9 ? id[..9] : id;
}

public static class Hashing
{
    public static string Sha256(string text) => Sha256(Encoding.UTF8.GetBytes(text));

    public static string Sha256(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)!;

    public static T Read<T>(string path) => Deserialize<T>(File.ReadAllText(path));

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(value));
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Content-addressed, compressed blob storage: .cg/objects/ab/cdef…</summary>
public sealed class ObjectStore
{
    private readonly string _root;
    public const string Empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    public ObjectStore(string root)
    {
        _root = root;
        Directory.CreateDirectory(root);
    }

    private string PathFor(string hash) => Path.Combine(_root, hash[..2], hash[2..]);

    public string Put(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = Hashing.Sha256(bytes);
        var path = PathFor(hash);
        if (File.Exists(path)) return hash;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var fs = File.Create(tmp))
        using (var z = new ZLibStream(fs, CompressionLevel.Fastest))
            z.Write(bytes);
        File.Move(tmp, path, overwrite: true);
        return hash;
    }

    public string Get(string hash)
    {
        if (hash == Empty) return "";
        using var fs = File.OpenRead(PathFor(hash));
        using var z = new ZLibStream(fs, CompressionMode.Decompress);
        using var ms = new MemoryStream();
        z.CopyTo(ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public bool Has(string hash) => hash == Empty || File.Exists(PathFor(hash));

    /// <summary>The stored (compressed) bytes of an object, for sending to a remote.</summary>
    public byte[] RawBytes(string hash) => File.ReadAllBytes(PathFor(hash));

    /// <summary>Stores an object received from a remote, after checking that it is what its name says.</summary>
    public void PutRaw(string hash, byte[] compressed)
    {
        var path = PathFor(hash);
        if (File.Exists(path)) return;
        using (var ms = new MemoryStream(compressed))
        using (var z = new ZLibStream(ms, CompressionMode.Decompress))
        using (var plain = new MemoryStream())
        {
            z.CopyTo(plain);
            if (Hashing.Sha256(plain.ToArray()) != hash) throw new CgException($"object {hash[..12]} from the remote is corrupt");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, compressed);
        File.Move(tmp, path, overwrite: true);
    }
}

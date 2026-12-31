using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VersionControl.Storage;

public static class Ids
{
    private const string Alphabet = "abcdefghijkmnpqrstuvwxyz23456789";

    /// <summary>A random id: prefix + 16 base32 chars (80 bits).</summary>
    public static string New(char prefix)
    {
        Span<byte> bytes = stackalloc byte[10];
        RandomNumberGenerator.Fill(bytes);
        return Spell(prefix, bytes);
    }

    /// <summary>The id that everyone gives to the same thing: worked out from what it is.</summary>
    public static string Of(char prefix, string what) => Spell(prefix, SHA256.HashData(Encoding.UTF8.GetBytes(what)).AsSpan(0, 10));

    private static string Spell(char prefix, ReadOnlySpan<byte> bytes)
    {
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

    /// <summary>On one line: for what people never open.</summary>
    private static readonly JsonSerializerOptions Tight = new(Options) { WriteIndented = false };

    public static byte[] Pack<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Tight);

    public static T Unpack<T>(byte[] json) => JsonSerializer.Deserialize<T>(json.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? json.AsSpan(3) : json, Options)!;

    public static T Read<T>(string path)
    {
        try { return Unpack<T>(Files.Read(path)) ?? throw new JsonException("it is empty"); }
        catch (JsonException e) { throw new CgException($"{path} is damaged ({e.Message}). 'cg verify --repair' tries to restore it."); }
    }

    /// <summary>Replaces a file as a whole; it is on the disk when this returns.</summary>
    public static void Write<T>(string path, T value) => Files.Write(path, Serialize(value));
}

/// <summary>The texts of a repository, each named by its SHA-256.</summary>
public sealed class ObjectStore
{
    private readonly DataPacks _packs;
    public const string Empty = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    internal ObjectStore(DataPacks packs)
    {
        _packs = packs;
    }

    public string Put(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = Hashing.Sha256(bytes);
        if (hash != Empty) _packs.Add(hash, PackKind.Object, bytes);
        return hash;
    }

    public string Get(string hash)
        => hash == Empty ? "" : Encoding.UTF8.GetString(_packs.Get(hash)
            ?? throw new CgException($"The text {hash[..Math.Min(12, hash.Length)]} is missing from cg's data. 'cg verify' says what it affects, 'cg verify --repair' tries to get it back."));

    public bool Has(string hash) => hash == Empty || _packs.Has(hash);

    /// <summary>The stored (compressed) bytes of an object, for sending to a remote.</summary>
    public byte[] RawBytes(string hash) => _packs.GetRaw(hash) ?? throw new CgException($"The text {hash[..12]} is missing from cg's data; see 'cg verify'");

    /// <summary>Stores an object received from a remote, after checking that it is what its name says.</summary>
    public void PutRaw(string hash, byte[] compressed)
    {
        if (Has(hash)) return;
        if (!IsWhole(hash, compressed)) throw new CgException($"object {hash[..Math.Min(12, hash.Length)]} from the remote is corrupt");
        _packs.Add(hash, PackKind.Object, null, compressed);
    }

    internal static bool IsWhole(string hash, byte[] compressed)
    {
        try { return Hashing.Sha256(VersionControl.Storage.Pack.Unpack(compressed)) == hash; }
        catch (InvalidDataException) { return false; }
    }
}

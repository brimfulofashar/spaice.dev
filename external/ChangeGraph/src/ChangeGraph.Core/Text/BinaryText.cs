using System.Text;

namespace ChangeGraph.Text;

/// <summary>
/// Binary files (images, fonts, archives) travel inside ChangeGraph as one line of text: a zero byte, "binary:base64,"
/// and the file's bytes in base64. No text file can start that way, because a file with a zero byte in it is binary.
/// Having no grammar, such a file is one unit, so a new version of it replaces the whole file. It becomes bytes again
/// only where files meet the disk or git.
/// </summary>
public static class BinaryText
{
    private const string Prefix = "\0binary:base64,";

    /// <summary>Whether a file's bytes are binary: a zero byte in its first 8000, as git decides.</summary>
    public static bool IsBinary(ReadOnlySpan<byte> bytes) => bytes[..Math.Min(bytes.Length, 8000)].IndexOf((byte)0) >= 0;

    /// <summary>Whether a text stands for a binary file.</summary>
    public static bool IsEncoded(string text) => text.StartsWith(Prefix, StringComparison.Ordinal);

    /// <summary>A file's contents as ChangeGraph keeps them: its text, or a binary file encoded.</summary>
    public static string FromBytes(byte[] bytes) => IsBinary(bytes) ? Prefix + Convert.ToBase64String(bytes) : Encoding.UTF8.GetString(bytes);

    /// <summary>The bytes a text stands for.</summary>
    public static byte[] ToBytes(string text) => IsEncoded(text) ? Convert.FromBase64String(text[Prefix.Length..]) : Encoding.UTF8.GetBytes(text);

    /// <summary>The size in bytes of the file a text stands for.</summary>
    public static long Size(string text)
    {
        if (!IsEncoded(text)) return Encoding.UTF8.GetByteCount(text);
        var b64 = text.Length - Prefix.Length;
        var pad = text.EndsWith("==", StringComparison.Ordinal) ? 2 : text.EndsWith('=') ? 1 : 0;
        return b64 / 4 * 3 - pad;
    }

    /// <summary>Writes the file a text stands for, unless it already holds exactly that.</summary>
    public static void WriteIfChanged(string path, string text)
    {
        if (IsEncoded(text))
        {
            var bytes = ToBytes(text);
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
        }
        else if (!File.Exists(path) || File.ReadAllText(path) != text) File.WriteAllText(path, text);
    }
}

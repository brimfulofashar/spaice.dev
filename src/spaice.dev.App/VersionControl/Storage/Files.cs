using System.Text;

namespace VersionControl.Storage;

/// <summary>
/// Reading and writing files so that others can look at them meanwhile and a crash or power cut leaves the old
/// file or the new one, never half of one.
/// </summary>
public static class Files
{
    private const string Partial = ".cg-tmp";
    public static bool IsPartial(string path) => path.EndsWith(Partial, StringComparison.Ordinal);

    /// <summary>Reads a file that another cg may be replacing.</summary>
    public static byte[] Read(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var bytes = new byte[s.Length];
        var got = s.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
        return got == bytes.Length ? bytes : bytes[..got];
    }

    public static string ReadText(string path)
    {
        var bytes = Read(path);
        var skip = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        return Encoding.UTF8.GetString(bytes, skip, bytes.Length - skip);
    }

    /// <param name="durable">On the disk itself when this returns, not only in the system's memory.</param>
    public static void Write(string path, byte[] bytes, bool durable = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + "." + Ids.New('t') + Partial;
        try
        {
            using (var s = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
            {
                s.Write(bytes);
                s.Flush(durable);
            }
            Move(part, path);
        }
        catch
        {
            try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* verify --repair removes it */ }
            throw;
        }
    }

    public static void Write(string path, string text, bool durable = true) => Write(path, Encoding.UTF8.GetBytes(text), durable);

    /// <summary>Puts a file in place of another. Windows refuses while a virus scanner or another cg has it open: tries again.</summary>
    public static void Move(string from, string to) => Again(() => File.Move(from, to, overwrite: true));

    public static void Delete(string path) => Again(() => { if (File.Exists(path)) File.Delete(path); });

    public static void MoveFolder(string from, string to) => Again(() => Directory.Move(from, to));

    internal static FileStream OpenAgain(Func<FileStream> open)
    {
        FileStream? opened = null;
        Again(() => opened = open());
        return opened!;
    }

    /// <summary>Tries what Windows refuses while another program has a file or folder open, until it is let or has taken some seconds.</summary>
    /// <param name="longest">The last wait, in milliseconds: all of them together take about twice as long.</param>
    internal static void Again(Action action, int longest = 2560)
    {
        for (var wait = 10; ; wait *= 2)
        {
            try { action(); return; }
            catch (Exception e) when (wait <= longest && OperatingSystem.IsWindows() && (e is UnauthorizedAccessException || e.GetType() == typeof(IOException))) { Thread.Sleep(wait); }
        }
    }
}

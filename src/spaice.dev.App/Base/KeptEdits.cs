using System.Security.Cryptography;
using System.Text;
using VersionControl.Git;
using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>
/// What a rejected task had changed, kept to look at, and to go on with when the task is taken up again. Only the files it
/// changed are kept, as they were before ("was") and with its edits ("now"): its own copy of the solution goes. A new file
/// is only in the second, a deleted one only in the first.
/// </summary>
public sealed class KeptEdits : IWorkFolder
{
    private readonly GitFiles _was, _now;

    private KeptEdits(string folder) => (Folder, _was, _now) = (folder, Read(Path.Combine(folder, "was")), Read(Path.Combine(folder, "now")));

    public string Folder { get; }

    /// <summary>What was kept there, or null when nothing is (any more).</summary>
    public static KeptEdits? Open(string folder) => Directory.Exists(folder) ? new(folder) : null;

    private static GitFiles Read(string root)
    {
        var files = new GitFiles();
        if (!Directory.Exists(root)) return files;
        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            files.Set(Path.GetRelativePath(root, file).Replace('\\', '/'), new GitFile(IdOf(bytes), GitFiles.Plain, () => bytes));
        }
        return files;
    }

    /// <summary>What git calls a file with these bytes.</summary>
    private static string IdOf(byte[] bytes) => Convert.ToHexStringLower(SHA1.HashData([.. Encoding.ASCII.GetBytes($"blob {bytes.Length}\0"), .. bytes]));

    /// <summary>Keeps the edits of a task's folder. It is there as a whole or not at all: something half kept isn't taken for all of it.</summary>
    public static void Keep(TaskFolder from, string folder)
    {
        var making = folder + ".new";
        Remove(making);
        from.CopyEdits(Path.Combine(making, "was"), Path.Combine(making, "now"));
        Remove(folder);
        Files.MoveFolder(making, folder);
    }

    /// <summary>Puts the edits in a task's folder, which has the files they were made on.</summary>
    public void PutIn(TaskFolder folder) => folder.PutEdits(Path.Combine(Folder, "now"), DirtyFiles());

    public static void Remove(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    public List<string> DirtyFiles() => _was.Keys.Union(_now.Keys).Order(StringComparer.Ordinal).ToList();

    public Dictionary<string, string> PendingActs()
        => DirtyFiles().ToDictionary(p => p, p => !_was.ContainsKey(p) ? "A" : !_now.ContainsKey(p) ? "D" : "M");

    public string? DiskText(string path) => _now.ContainsKey(path) ? _now[path] : null;

    public string? BaseText(string path) => _was.ContainsKey(path) ? _was[path] : null;

    /// <summary>Nobody changes it.</summary>
    public void LookAgain() { }
}

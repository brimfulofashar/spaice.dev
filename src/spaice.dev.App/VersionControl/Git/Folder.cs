using VersionControl.Storage;

namespace VersionControl.Git;

/// <summary>The files of a folder that is no git repository.</summary>
public static class Folder
{
    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal) { ".git", "bin", "obj", "node_modules", ".venv", "venv", "__pycache__", ".vs", ".idea" };

    public static GitFiles Read(string root)
    {
        var files = new GitFiles();
        void Walk(DirectoryInfo dir, string at)
        {
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (e is DirectoryInfo d) { if (!Skipped.Contains(d.Name)) Walk(d, at + d.Name + "/"); }
                else if (e is FileInfo f && !Files.IsPartial(f.Name)) files.Set(at + f.Name, new GitFile(new string('0', 40), GitFiles.Plain, () => Files.Read(f.FullName)));
            }
        }
        Walk(new DirectoryInfo(root), "");
        return files;
    }
}

namespace VersionControl.Git;

// Keep unverified objects and checkout files outside the visible destination.
// An existing empty directory can have open handles and permissions of its own.
internal sealed class CloneDirectory : IDisposable
{
    private readonly string _destination;
    private readonly bool _exists;
    private bool _published;
    internal string StagingPath { get; }

    internal CloneDirectory(GitStore? source, string destination)
    {
        ArgumentException.ThrowIfNullOrEmpty(destination);
        _destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        string parent = Path.GetDirectoryName(_destination) ??
            throw new ArgumentException("Cannot clone into the filesystem root.", nameof(destination));
        if (source != null && (Within(source.CommonDirectory) || Within(source.GitDirectory)))
            throw new ArgumentException("The clone would overlap source metadata.", nameof(destination));
        _exists = Directory.Exists(_destination);
        if (_exists) CheckEmpty();
        else if (File.Exists(_destination) || new DirectoryInfo(_destination).LinkTarget != null)
            throw new IOException("The clone destination is occupied.");
        for (var dir = new DirectoryInfo(parent); dir != null; dir = dir.Parent)
            if ((dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) || dir.LinkTarget != null)
                throw new NotSupportedException("Clone destination parents cannot be links.");
        Directory.CreateDirectory(parent);
        StagingPath = Path.Combine(parent, ".lokad-clone-" + Guid.NewGuid().ToString("N"));
        GitStore.EnsureDirectory(StagingPath);

        bool Within(string root)
        {
            string relative = Path.GetRelativePath(root, _destination);
            return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !Path.IsPathRooted(relative);
        }
    }

    private void CheckEmpty()
    {
        if (new DirectoryInfo(_destination).LinkTarget != null || Directory.EnumerateFileSystemEntries(_destination).Any())
            throw new IOException("Expected an empty clone destination.");
    }

    internal GitStore Publish(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_exists) Directory.Move(StagingPath, _destination);
        else
        {
            CheckEmpty();
            var moved = new Stack<(string From, string To, bool Directory)>();
            try
            {
                foreach (string entry in Directory.GetFileSystemEntries(StagingPath)
                    .OrderBy(p => Path.GetFileName(p) is "HEAD" or ".git"))
                {
                    string target = Path.Combine(_destination, Path.GetFileName(entry));
                    bool directory = new FileInfo(entry).LinkTarget == null && Directory.Exists(entry);
                    if (directory) Directory.Move(entry, target);
                    else File.Move(entry, target);
                    moved.Push((entry, target, directory));
                }
                Directory.Delete(StagingPath);
            }
            catch
            {
                while (moved.TryPop(out var entry))
                {
                    if (entry.Directory) Directory.Move(entry.To, entry.From);
                    else File.Move(entry.To, entry.From);
                }
                throw;
            }
        }
        _published = true;
        return GitStore.Open(_destination);
    }

    public void Dispose()
    {
        if (!_published && Directory.Exists(StagingPath)) Directory.Delete(StagingPath, recursive: true);
    }
}

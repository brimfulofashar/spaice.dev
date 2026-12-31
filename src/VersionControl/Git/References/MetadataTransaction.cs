namespace VersionControl.Git;

internal enum MetadataWriteStep { Lock, Write, Publish }

// The .lock file reserves a destination and holds its previous contents.
// Stage replacements in private siblings. When a ref and its children
// exchange places, hold the parent lock throughout the transition.
internal sealed class MetadataTransaction(Action<MetadataWriteStep, string>? before = null) : IDisposable
{
    private readonly Dictionary<string, GitLockFile> _locks = new(StringComparer.Ordinal);
    private readonly List<Change> _changes = [];
    private List<string>? _retired;
    private Dictionary<string, string>? _blocked;
    private HashSet<string>? _directories;
    private bool _finished;

    // Immutable files must remain available until all manifests commit.
    internal void Retire(string path) => (_retired ??= []).Add(path);

    private sealed record Change(string Path, bool Existed, GitLockFile? Backup, GitLockFile? Replacement);

    internal string StagedPath(string path) => _changes.Single(c => c.Path == path).Replacement?.Path ??
        throw new InvalidOperationException("No staged file.");

    internal void Reserve(string path) => Reserve(path, false, null);

    internal void ReserveRef(string path, string? blocker) => Reserve(path, true, blocker);

    private void Reserve(string path, bool reference, string? blocker)
    {
        if (_locks.ContainsKey(path) || _blocked?.ContainsKey(path) == true) return;
        before?.Invoke(MetadataWriteStep.Lock, path);
        if (blocker != null)
        {
            // The blocking ref is locked for deletion. Its children can
            // only take their own locks once that deletion is published.
            if (!_locks.ContainsKey(blocker)) throw new IOException("Unreserved reference parent.");
            (_blocked ??= new(StringComparer.Ordinal)).Add(path, blocker);
            return;
        }
        var attributes = new FileInfo(path).Attributes;
        if (attributes != (FileAttributes)(-1))
        {
            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                !reference && (attributes & FileAttributes.Directory) != 0)
                throw new IOException("A Git metadata destination is a directory or link.");
            if ((attributes & FileAttributes.Directory) != 0)
                (_directories ??= new(StringComparer.Ordinal)).Add(path);
        }
        _locks.Add(path, new GitLockFile(path, preservePermissions: true));
    }

    internal void Stage(string path, Action<Stream>? write, CancellationToken token, bool durable = true)
    {
        token.ThrowIfCancellationRequested();
        string? blocker = _blocked?.GetValueOrDefault(path);
        var backup = blocker == null ? _locks[path] : null;
        bool exists = blocker == null && File.Exists(path);
        if (!exists && write == null) return;
        before?.Invoke(MetadataWriteStep.Write, path);
        if (exists) Copy(path, backup!.Content, token);
        backup?.Prepare(durable: false);
        GitLockFile? replacement = null;
        if (write != null)
        {
            string temporary = TemporarySibling(blocker ?? path);
            replacement = new GitLockFile(path, preservePermissions: true, temporary: temporary);
        }
        _changes.Add(new Change(path, exists, backup, replacement));
        if (replacement != null)
        {
            write!(replacement.Content);
            token.ThrowIfCancellationRequested();
            replacement.Prepare(durable);
        }
    }

    internal static void Copy(string path, Stream output, CancellationToken token)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        Span<byte> buffer = stackalloc byte[8192];
        while (true)
        {
            token.ThrowIfCancellationRequested();
            int count = source.Read(buffer);
            if (count == 0) return;
            output.Write(buffer[..count]);
        }
    }

    private static string TemporarySibling(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetRandomFileName());

    private void Expand(string path, string parent, Stack<Action> undo)
    {
        if (File.Exists(parent)) throw new IOException("Reference parent is still occupied.");
        var directory = parent;
        while (true)
        {
            var current = directory;
            bool existed = Directory.Exists(current);
            GitStore.EnsureDirectory(current);
            if (!existed) undo.Push(() => Directory.Delete(current));
            int slash = path.IndexOf(Path.DirectorySeparatorChar, current.Length + 1);
            if (slash < 0) break;
            directory = path[..slash];
        }
        var guard = new GitLockFile(path);
        _locks.Add(path, guard);
        undo.Push(guard.Dispose);
    }

    private void Collapse(string root, Stack<Action> undo)
    {
        // Only empty directories and our own deletion locks can remain.
        // Never follow a link, remove a foreign file or delete recursively.
        var directories = new List<string> { root };
        var backups = new List<GitLockFile>();
        for (int i = 0; i < directories.Count; i++)
        {
            var dir = directories[i];
            if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                throw new NotSupportedException("Linked reference directory.");
            foreach (var child in Directory.EnumerateFileSystemEntries(dir))
            {
                var attributes = File.GetAttributes(child);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new NotSupportedException("Linked reference entry.");
                if (child.EndsWith(".lock", StringComparison.Ordinal))
                {
                    if (!_locks.TryGetValue(child[..^5], out var owned)) throw new GitLockException();
                    backups.Add(owned);
                }
                else if ((attributes & FileAttributes.Directory) != 0) directories.Add(child);
                else throw new IOException("Reference directory is not empty.");
            }
        }
        foreach (var backup in backups)
        {
            var original = backup.Path;
            backup.MoveBackup(TemporarySibling(root) + ".lock");
            undo.Push(() => backup.MoveBackup(original));
        }
        for (int i = directories.Count - 1; i >= 0; i--)
        {
            var dir = directories[i];
            Directory.Delete(dir);
            undo.Push(() => GitStore.EnsureDirectory(dir));
        }
    }

    internal void Publish(CancellationToken token)
    {
        if (_finished) throw new InvalidOperationException("Reference transaction already ended.");
        _finished = true;
        token.ThrowIfCancellationRequested();
        var undo = new Stack<Action>();
        try
        {
            // Cancellation can no longer abort the transaction. A failure at
            // any later rename restores previous files in reverse order.
            foreach (var item in _changes)
            {
                before?.Invoke(MetadataWriteStep.Publish, item.Path);
                if (item.Replacement == null) File.Delete(item.Path);
                else
                {
                    if (_blocked?.GetValueOrDefault(item.Path) is { } parent) Expand(item.Path, parent, undo);
                    if (_directories?.Contains(item.Path) == true) Collapse(item.Path, undo);
                    item.Replacement.Commit(overwrite: item.Existed);
                }
                undo.Push(() =>
                {
                    if (item.Existed) item.Backup!.Commit(overwrite: item.Replacement != null);
                    else File.Delete(item.Path);
                });
            }
        }
        catch (Exception failure)
        {
            List<Exception>? errors = null;
            while (undo.TryPop(out var restore))
            {
                try { restore(); }
                catch (Exception rollback)
                {
                    (errors ??= [failure]).Add(rollback);
                }
            }
            if (errors != null)
                throw new AggregateException("Unable to restore all reference files. Inspect the repository.", errors);
            throw;
        }

        if (_retired == null) return;
        foreach (var path in _retired)
        {
            // An old reader can keep a retired table open on Windows.
            // A leftover unlisted table does not affect the new snapshot.
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    public void Dispose()
    {
        List<Exception>? failures = null;
        foreach (var change in _changes)
            if (change.Replacement != null) Release(change.Replacement);
        foreach (var file in _locks.Values) Release(file);
        if (failures != null) throw new AggregateException("Could not release all reference locks.", failures);

        void Release(GitLockFile file)
        {
            try { file.Dispose(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                (failures ??= []).Add(error);
            }
        }
    }
}

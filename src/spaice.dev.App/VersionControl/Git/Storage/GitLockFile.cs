namespace VersionControl.Git;

/// <summary>A Git writer already owns a required lock. Stale locks are never removed automatically.</summary>
internal sealed class GitLockException : IOException
{
    internal GitLockException() : base("A required Git lock already exists.") { }
}

// A lock becomes ours only after exclusive creation. Closing the handle does
// not release the reservation. Publishing moves it to the final name.
internal sealed class GitLockFile : IDisposable
{
    private readonly string _destination;
    private string _path;
    private readonly FileStream _stream;
    private bool _owned;
    private bool _prepared;

    internal GitLockFile(string destination, bool preservePermissions = false, string? temporary = null)
    {
        // The winner can release the lock before the exception filter runs.
        // CreateNew reports EEXIST on Unix and ERROR_FILE_EXISTS on Windows.
        int fileExists = OperatingSystem.IsWindows() ? unchecked((int)0x80070050) : 17;
        _destination = destination;
        _path = (temporary ?? destination) + ".lock";
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                if (preservePermissions && !OperatingSystem.IsWindows())
                {
                    var mode = File.Exists(destination) ? File.GetUnixFileMode(destination) :
                        UnixFileMode.UserRead | UnixFileMode.UserWrite;
                    _stream = new FileStream(_path, new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                        UnixCreateMode = mode & (UnixFileMode)0x1ff
                    });
                }
                else _stream = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                _owned = true;
                return;
            }
            catch (IOException e) when (e.HResult == fileExists || File.Exists(_path) || Directory.Exists(_path))
            {
                throw new GitLockException();
            }
            // Windows denies access to a name whose file is being deleted:
            // its owner is releasing the lock. Once the name is gone, only
            // another try tells that from a directory we may not write to.
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && File.Exists(_path))
            {
                throw new GitLockException();
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && attempt < 8)
            {
                Thread.Sleep(4);
            }
        }
    }

    internal Stream Content => _stream;
    internal string Path => _path;

    internal void Prepare(bool durable = true)
    {
        if (_prepared) return;
        if (durable) _stream.Flush(flushToDisk: true);
        _stream.Dispose();
        _prepared = true;
    }

    // A deleted ref's backup must leave the directory before its parent
    // can become a file. Its rollback destination does not change.
    internal void MoveBackup(string path)
    {
        Prepare(durable: false);
        File.Move(_path, path);
        _path = path;
    }

    internal void Commit(bool overwrite)
    {
        ObjectDisposedException.ThrowIf(!_owned, this);
        Prepare();
        // Windows can deny replacement while a reader still holds the old
        // file, even with delete sharing. Readers can reopen tables.list
        // continuously. Sample more of the gaps between reads within the
        // same nominal 128 ms retry budget. Never unlink the destination.
        const int sharingViolation = unchecked((int)0x80070020);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(_path, _destination, overwrite);
                _owned = false;
                return;
            }
            catch (Exception e) when (OperatingSystem.IsWindows() && overwrite && attempt < 32 &&
                e is UnauthorizedAccessException or IOException { HResult: sharingViolation })
            {
                Thread.Sleep(4);
            }
        }
    }

    public void Dispose()
    {
        if (!_owned) return;
        _owned = false;
        try { _stream.Dispose(); }
        finally { File.Delete(_path); }
    }
}

namespace VersionControl.Git;

internal static class Scratch
{
    // Do not allocate a buffer in proportion to an untrusted, possibly delta-expanded length.
    internal const int MemoryLimit = 1024 * 1024;

    internal static FileStream CreateFile(int bufferSize = 4096)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            BufferSize = bufferSize,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
            Options = FileOptions.DeleteOnClose
        };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
    }
}

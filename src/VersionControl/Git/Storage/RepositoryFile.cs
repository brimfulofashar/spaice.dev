using Microsoft.Win32.SafeHandles;

namespace VersionControl.Git;

internal static class RepositoryFile
{
    // A Git writer can retire a loose ref, object or pack while a reader
    // still has it open. On Windows the pending delete can deny new opens
    // until the last handle closes. Only a genuine missing file is a miss.
    internal static SafeFileHandle OpenRead(string path, FileShare share = FileShare.Read)
    {
        for (int delay = 1; ; delay *= 2)
        {
            try
            {
                return File.OpenHandle(path, FileMode.Open, FileAccess.Read, share | FileShare.Delete);
            }
            catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows() && delay <= 64)
            {
                Thread.Sleep(delay);
            }
        }
    }

    internal static void ReadExactly(this SafeFileHandle file, Span<byte> bytes, long offset)
    {
        while (!bytes.IsEmpty)
        {
            int read = RandomAccess.Read(file, bytes, offset);
            if (read == 0) throw new EndOfStreamException();
            bytes = bytes[read..];
            offset += read;
        }
    }
}

namespace VersionControl.Git;

internal sealed partial class GitStore
{
    private byte[] ContentBytes(GitTreeEntry? file, CancellationToken token)
    {
        if (file is not { } entry) return [];
        if (entry.Mode == GitFileMode.GitLink) return HeaderEncoding.GetBytes($"Subproject commit {entry.Id}\n");
        using var stream = OpenBlob(entry.Id, token);
        if (stream.Length > TextLines.Limit) throw new NotSupportedException("Text input exceeds 64 MiB.");
        var bytes = new byte[stream.Length];
        for (int i = 0; i < bytes.Length; i += 65536)
        {
            token.ThrowIfCancellationRequested();
            stream.ReadExactly(bytes.AsSpan(i, Math.Min(bytes.Length - i, 65536)));
        }
        return bytes;
    }
}

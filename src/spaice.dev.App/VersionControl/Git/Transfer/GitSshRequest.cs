namespace VersionControl.Git;

/// <summary>Validated endpoint and what git is asked to do there. Contains no key material.</summary>
internal sealed class GitSshRequest
{
    /// <summary>DNS name or IP address without brackets.</summary>
    public string Host { get; }
    /// <summary>Explicit SSH port, or null for the provider's default.</summary>
    public int? Port { get; }
    /// <summary>Requested account, or null for the provider's default.</summary>
    public string? User { get; }
    /// <summary>Repository path, retaining the relative or absolute form of scp-style paths.</summary>
    public string Path { get; }
    /// <summary>Fixed service command with the path quoted as one argument.</summary>
    public string Command { get; }

    private GitSshRequest(string host, int? port, string? user, string path, string service)
    {
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.StartsWith('-') ||
            port is <= 0 or > 65535 || user != null &&
            (user.Length == 0 || user.StartsWith('-') || user.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || ":@/\\".Contains(c))) ||
            path.Length == 0 || path.StartsWith('-') || path.Any(char.IsControl))
            throw Invalid();
        Host = host;
        Port = port;
        User = user;
        Path = path;
        Command = service + " '" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    internal static bool IsSsh(string url)
    {
        if (url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) return true;
        if (url.Contains("://", StringComparison.Ordinal)) return false;
        int colon = url.IndexOf(':');
        return colon > 0 && !url.AsSpan(0, colon).ContainsAny('/', '\\') &&
            !(colon == 1 && char.IsAsciiLetter(url[0]) && url.Length > 2 && url[2] is '/' or '\\');
    }

    internal static GitSshRequest Parse(string url, string service)
    {
        if (url.Any(char.IsControl)) throw Invalid();
        if (url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            int slash = url.IndexOf('/', 6);
            if (slash < 0 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "ssh" ||
                uri.Fragment != "" || uri.Query != "" || url.AsSpan(6, slash - 6).Contains('\\'))
                throw Invalid();
            string path = Uri.UnescapeDataString(url[slash..]);
            if (path.StartsWith("/~", StringComparison.Ordinal)) path = path[1..];
            return new(uri.IdnHost, uri.IsDefaultPort ? null : uri.Port,
                uri.UserInfo.Length == 0 ? null : Uri.UnescapeDataString(uri.UserInfo), path, service);
        }
        int start = url.IndexOfAny(['@', ':', '/']);
        string? user = start >= 0 && url[start] == '@' ? url[..start] : null;
        string hostPath = user == null ? url : url[(start + 1)..];
        int end = hostPath.StartsWith('[') ? hostPath.IndexOf("]:", StringComparison.Ordinal) : hostPath.IndexOf(':');
        if (end <= 0) throw Invalid();
        string host = hostPath.StartsWith('[') ? hostPath[1..end++] : hostPath[..end];
        return new(host, null, user, hostPath[(end + 1)..], service);
    }

    private static ArgumentException Invalid() => new("Invalid Git SSH endpoint.");
}

namespace VersionControl.Git;

/// <summary>Git services that may be requested through an authenticated SSH channel.</summary>
internal enum GitSshService
{
    /// <summary>Read advertised refs and fetch objects.</summary>
    UploadPack,
    /// <summary>Publish objects and update remote refs.</summary>
    ReceivePack
}

/// <summary>Validated endpoint and fixed Git service. Contains no key material.</summary>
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
    /// <summary>Service to open.</summary>
    public GitSshService Service { get; }
    /// <summary>Requested Git wire protocol version.</summary>
    public int ProtocolVersion => Service == GitSshService.UploadPack ? 2 : 0;
    /// <summary>Fixed service command with the path quoted as one argument.</summary>
    public string Command { get; }

    private GitSshRequest(string host, int? port, string? user, string path, GitSshService service)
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
        Service = service;
        string program = service switch
        {
            GitSshService.UploadPack => "git-upload-pack",
            GitSshService.ReceivePack => "git-receive-pack",
            _ => throw Invalid()
        };
        Command = program + " '" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    internal static bool IsSsh(string url)
    {
        if (url.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase)) return true;
        if (url.Contains("://", StringComparison.Ordinal)) return false;
        int colon = url.IndexOf(':');
        return colon > 0 && !url.AsSpan(0, colon).ContainsAny('/', '\\') &&
            !(colon == 1 && char.IsAsciiLetter(url[0]) && url.Length > 2 && url[2] is '/' or '\\');
    }

    internal static GitSshRequest Parse(string url, GitSshService service)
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

namespace VersionControl.Git;

/// <summary>Network transfer settings. The caller retains ownership of all providers.</summary>
internal sealed record GitTransferOptions
{
    /// <summary>Required only for SSH URLs. No provider is discovered implicitly.</summary>
    public IGitSshTransport? SshTransport { get; init; }
    /// <summary>Optional source of noninteractive HTTPS credentials.</summary>
    public IGitCredentialProvider? Credentials { get; init; }
    /// <summary>Optional progress in cumulative received pack bytes.</summary>
    public IProgress<long>? Progress { get; init; }
    /// <summary>Walk the selected object graph before publishing a network clone.
    /// By default, a full clone checks the pack, ref targets and annotated tag chains.
    /// Missing objects deeper in history can go unnoticed. A shallow clone always
    /// checks connectivity to its boundaries. This setting does not affect fetch or push.</summary>
    public bool VerifyCloneConnectivity { get; init; }
    internal HttpMessageHandler? HttpHandler { get; init; }
}

/// <summary>HTTPS Basic credentials. The password may be a personal access token.</summary>
internal sealed class GitCredential
{
    /// <summary>User name for the requested host.</summary>
    public string User { get; }
    /// <summary>Password or access token.</summary>
    public string Password { get; }
    /// <summary>Construct credentials for HTTPS Basic authentication.</summary>
    public GitCredential(string user, string password)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (user.Contains(':') || user.Any(char.IsControl) || password.Any(char.IsControl))
            throw new ArgumentException("Invalid Basic credentials.");
        User = user;
        Password = password;
    }
}

/// <summary>Application-owned credential storage. No credential helpers are executed.</summary>
internal interface IGitCredentialProvider
{
    /// <summary>Look up credentials for the repository URI following an authentication challenge.</summary>
    ValueTask<GitCredential?> GetAsync(Uri repository, CancellationToken cancellationToken);
    /// <summary>Record credentials accepted by the service.</summary>
    ValueTask StoreAsync(Uri repository, GitCredential credential, CancellationToken cancellationToken);
    /// <summary>Forget supplied credentials rejected with HTTP 401. A 403 does not erase them.</summary>
    ValueTask EraseAsync(Uri repository, GitCredential credential, CancellationToken cancellationToken);
}

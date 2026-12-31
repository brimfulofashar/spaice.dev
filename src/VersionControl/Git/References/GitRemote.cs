namespace VersionControl.Git;

/// <summary>A remote from the configuration scopes selected at open. URLs can contain credentials.</summary>
internal sealed class GitRemote
{
    internal GitRemote(string name, List<string> stored, List<string> effective, List<string> fetch,
        List<string> push)
    {
        Name = name;
        StoredUrls = stored.AsReadOnly();
        FetchUrls = effective.AsReadOnly();
        FetchRefSpecs = fetch.AsReadOnly();
        PushUrls = push.AsReadOnly();
    }

    /// <summary>The case-sensitive remote name.</summary>
    public string Name { get; }

    /// <summary>All url values in file order, including empty values that reset earlier entries.</summary>
    public IReadOnlyList<string> StoredUrls { get; }

    /// <summary>Ordered fetch URLs after resets and one insteadOf rewrite. The first is the default.
    /// Without an explicit URL Git uses the remote's name as the input to rewriting.</summary>
    public IReadOnlyList<string> FetchUrls { get; }

    /// <summary>Effective push destinations in order, accounting for pushurl, pushInsteadOf and insteadOf.</summary>
    public IReadOnlyList<string> PushUrls { get; }

    /// <summary>All fetch refspecs in configuration order.</summary>
    public IReadOnlyList<string> FetchRefSpecs { get; }
}

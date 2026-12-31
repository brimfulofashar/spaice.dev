namespace VersionControl.Git;

internal sealed partial class GitStore
{
    /// <summary>Adds a local remote and maps its branches to refs/remotes/&lt;name&gt;/*.</summary>
    public void AddRemote(string name, string url)
    {
        ArgumentException.ThrowIfNullOrEmpty(url);
        EditRemote(name, create: true, edit =>
        {
            edit.Add(new("remote", name, "url", url));
            edit.Add(new("remote", name, "fetch", $"+refs/heads/*:refs/remotes/{name}/*"));
        });
    }

    /// <summary>Replaces all stored fetch URLs on a local remote and leaves push URLs and refspecs intact.</summary>
    public void SetRemoteUrls(string name, IReadOnlyList<string> urls)
    {
        ArgumentNullException.ThrowIfNull(urls);
        if (urls.Count == 0 || urls.Any(string.IsNullOrEmpty))
            throw new ArgumentException("Expected one or more nonempty URLs.", nameof(urls));
        EditRemote(name, create: false, edit =>
        {
            edit.Remove(e => e.Section == "remote" && e.Subsection == name && e.Name == "url");
            foreach (var url in urls) edit.Add(new("remote", name, "url", url));
        });
    }

    /// <summary>Removes the local remote section and associated local tracking settings.
    /// Leaves previously fetched objects and references intact.</summary>
    public void RemoveRemoteConfiguration(string name)
    {
        EditRemote(name, create: false, edit =>
        {
            var branches = edit.Entries.Where(e => e.Section == "branch" && e.Name == "remote")
                .GroupBy(e => e.Subsection).Where(g => g.Last().Value == name).Select(g => g.Key).ToHashSet();
            edit.Remove(e => e.Section == "remote" && e.Subsection == name ||
                e.Section == "branch" && branches.Contains(e.Subsection) && e.Name is "remote" or "merge");
        });
    }

    private void EditRemote(string name, bool create, Action<GitConfigEdit> change)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (name.StartsWith('-') || !RefName.IsValid($"refs/remotes/{name}/branch"))
            throw new ArgumentException("Invalid remote name.", nameof(name));
        EditConfig(edit =>
        {
            bool Matches(GitConfigEntry entry) => entry.Section == "remote" && entry.Subsection == name;
            var config = _layout.PreviewConfig(Path.Combine(CommonDirectory, "config")).Configuration;
            if (!config.Where(Matches).SequenceEqual(edit.Entries.Where(Matches)))
                throw new NotSupportedException("The remote has settings outside the local config.");
            bool exists = edit.Entries.Any(Matches);
            if (!create && !exists) throw new KeyNotFoundException("Missing remote.");
            if (create && exists) throw new InvalidOperationException("The remote already exists.");
            change(edit);
        });
    }

    /// <summary>Looks up a configured remote locally. Returns null for an unknown name.</summary>
    public GitRemote? FindRemote(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        var config = Configuration;
        var entries = config.Where(e => e.Section == "remote" && e.Subsection == name).ToArray();
        return entries.Length == 0 ? null : ReadRemote(name, entries, UrlRules(config, "insteadof"),
            UrlRules(config, "pushinsteadof"));
    }

    /// <summary>Enumerates configured remotes in ordinal name order without contacting them.</summary>
    public IEnumerable<GitRemote> EnumerateRemotes()
    {
        var config = Configuration;
        var rules = UrlRules(config, "insteadof");
        var push = UrlRules(config, "pushinsteadof");
        foreach (var group in config.Where(e => e.Section == "remote" && e.Subsection is not null)
                     .GroupBy(e => e.Subsection!).OrderBy(g => g.Key, StringComparer.Ordinal))
            yield return ReadRemote(group.Key, group, rules, push);
    }

    private static string RequiredValue(GitConfigEntry entry) =>
        entry.Value ?? throw new InvalidDataException("A configuration setting requires a value.");

    private static (string Prefix, string Base)[] UrlRules(IReadOnlyList<GitConfigEntry> config, string key)
    {
        // Git breaks equal-length ties by the order of the rewrite bases.
        return config.Where(e => e is { Section: "url", Subsection: not null } && e.Name == key)
            .GroupBy(e => e.Subsection!)
            .SelectMany(group => group.Select(entry => (Prefix: RequiredValue(entry), Base: group.Key)))
            .OrderByDescending(rule => rule.Prefix.Length).ToArray();
    }

    private static GitRemote ReadRemote(string name, IEnumerable<GitConfigEntry> entries,
        (string Prefix, string Base)[] rules, (string Prefix, string Base)[] pushRules)
    {
        List<string> stored = [], fetch = [], effective = [], explicitPush = [], push = [];
        int start = 0;
        foreach (var entry in entries)
        {
            if (entry.Name == "url")
            {
                stored.Add(RequiredValue(entry));
                if (stored[^1].Length == 0) start = stored.Count;
            }
            if (entry.Name == "fetch") fetch.Add(RequiredValue(entry));
            if (entry.Name == "pushurl")
            {
                string value = RequiredValue(entry);
                if (value.Length == 0) explicitPush.Clear();
                else explicitPush.Add(value);
            }
        }

        // Repeating a short prefix can expand a small configuration many times over.
        int remaining = 4 * 1024 * 1024;
        if (start == stored.Count) effective.Add(Rewrite(name, rules, true)!);
        for (int i = start; i < stored.Count; i++) effective.Add(Rewrite(stored[i], rules, true)!);
        remaining = 4 * 1024 * 1024;
        if (explicitPush.Count > 0)
            foreach (string url in explicitPush) push.Add(Rewrite(url, rules, true)!);
        else if (pushRules.Length != 0)
        {
            if (start == stored.Count && Rewrite(name, pushRules, false) is { } fallback) push.Add(fallback);
            for (int i = start; i < stored.Count; i++)
                if (Rewrite(stored[i], pushRules, false) is { } rewritten) push.Add(rewritten);
        }
        return new GitRemote(name, stored, effective, fetch, push.Count == 0 ? effective : push);

        string? Rewrite(string url, (string Prefix, string Base)[] candidates, bool keepUnmatched)
        {
            foreach (var rule in candidates)
            {
                if (!url.StartsWith(rule.Prefix, StringComparison.Ordinal)) continue;
                if (rule.Base.Length + url.Length - rule.Prefix.Length > remaining)
                    throw new InvalidDataException("Expanded remote URLs exceed the supported size.");
                remaining -= rule.Base.Length + url.Length - rule.Prefix.Length;
                return string.Concat(rule.Base, url.AsSpan(rule.Prefix.Length));
            }
            if (!keepUnmatched) return null;
            if (url.Length > remaining) throw new InvalidDataException("Expanded remote URLs exceed the supported size.");
            remaining -= url.Length;
            return url;
        }
    }
}

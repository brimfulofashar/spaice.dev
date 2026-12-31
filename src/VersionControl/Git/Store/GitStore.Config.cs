namespace VersionControl.Git;

internal sealed partial class GitStore
{
    // A configured signature requirement must not silently produce an
    // unsigned operation. Never invoke a configured signing program.
    private void CheckSigning(string section, string name = "gpgsign")
    {
        var entry = Configuration.LastOrDefault(e => e.Section == section && e.Subsection == null && e.Name == name);
        if (entry == null) return;
        if (section == "push" && string.Equals(entry.Value, "if-asked", StringComparison.OrdinalIgnoreCase) ||
            RepositoryLayout.Boolean(entry.Value))
            throw new NotSupportedException($"Signature policy {section}.{name} is unsupported.");
    }

    /// <summary>Replaces all local values of one key in the common config.
    /// An empty list removes the key. A null element writes a valueless setting.
    /// User config, included files and per-worktree config are never edited.</summary>
    public void SetConfigValues(string section, string? subsection, string name, IReadOnlyList<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        GitConfigEdit.ValidateKey(section, subsection, name);
        section = section.ToLowerInvariant();
        name = name.ToLowerInvariant();
        if (section is "extensions" or "include" or "includeif" ||
            section == "core" && name is "repositoryformatversion" or "worktree" or "bare" ||
            section == "remote" && name == "promisor")
            throw new NotSupportedException("Editing repository layout, include or storage settings is unsupported.");
        EditConfig(edit =>
        {
            edit.Remove(e => e.Section == section && e.Subsection == subsection && e.Name == name);
            foreach (var value in values)
                edit.Add(new GitConfigEntry(section, subsection, name, value));
        });
    }

    /// <summary>Removes the local remote section and associated local tracking settings.
    /// Leaves previously fetched objects and references intact.</summary>
    public void RemoveRemoteConfiguration(string name) => EditConfig(edit =>
    {
        bool Matches(GitConfigEntry entry) => entry.Section == "remote" && entry.Subsection == name;
        if (!edit.Entries.Any(Matches)) throw new InvalidOperationException("The remote has settings outside the local config.");
        var branches = edit.Entries.Where(e => e.Section == "branch" && e.Name == "remote")
            .GroupBy(e => e.Subsection).Where(g => g.Last().Value == name).Select(g => g.Key).ToHashSet();
        edit.Remove(e => Matches(e) || e.Section == "branch" && branches.Contains(e.Subsection) && e.Name is "remote" or "merge");
    });

    private void EditConfig(Action<GitConfigEdit> change)
    {
        var path = Path.Combine(CommonDirectory, "config");
        if (new FileInfo(path).LinkTarget != null)
            throw new NotSupportedException("Editing a linked config file is unsupported.");
        using var file = new GitLockFile(path, preservePermissions: true);
        var edit = new GitConfigEdit(path);
        change(edit);
        file.Content.Write(edit.Encode());
        file.Prepare();
        var next = _layout.PreviewConfig(file.Path);
        _layout.PublishConfig(() => file.Commit(overwrite: true), next);
    }
}

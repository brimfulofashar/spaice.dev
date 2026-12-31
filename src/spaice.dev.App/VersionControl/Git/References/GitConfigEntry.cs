namespace VersionControl.Git;

/// <summary>A setting in configuration file order. Repeated settings retain all their values.</summary>
/// <param name="Section">Section name, folded to lower case.</param>
/// <param name="Subsection">Case-sensitive subsection name, if present: the address in [url "https://example.org/"].</param>
/// <param name="Name">Variable name, folded to lower case.</param>
/// <param name="Value">Unescaped value, or null for a variable declared without an equals sign, which means yes.</param>
internal sealed record GitConfigEntry(string Section, string? Subsection, string Name, string? Value)
{
    // Configuration values and subsection names may contain credentials.
    /// <inheritdoc/>
    public override string ToString() => $"{Section}.{Name}";
}

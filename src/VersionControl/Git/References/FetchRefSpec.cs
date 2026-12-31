namespace VersionControl.Git;

internal readonly record struct FetchRefSpec(string Source, string? Destination, bool Force, bool Negative)
{
    internal static FetchRefSpec Parse(string text)
    {
        bool force = text.StartsWith('+'), negative = text.StartsWith('^');
        if (force || negative) text = text[1..];
        int colon = text.IndexOf(':');
        var source = colon < 0 ? text : text[..colon];
        var destination = colon < 0 || colon == text.Length - 1 ? null : text[(colon + 1)..];
        if (negative && (colon >= 0 || source.Length == 0) ||
            !negative && source.Contains('*') != (destination?.Contains('*') == true) ||
            source.Length > 0 && !Valid(source) || destination != null && !Valid(destination))
            throw new InvalidDataException("Invalid fetch refspec.");
        return new(source.Length == 0 ? "HEAD" : source, destination, force, negative);

        static bool Valid(string pattern)
        {
            int star = pattern.IndexOf('*');
            return star < 0 ? RefName.IsValid(pattern) :
                star == pattern.LastIndexOf('*') && RefName.IsValid(pattern.Replace('*', 'x'));
        }
    }

    // Negative selections affect which refs are fetched. Git still describes the
    // configured upstream using the first positive source-to-destination mapping.
    internal string? Map(string source)
    {
        if (Destination is null) return null;
        int star = Source.IndexOf('*');
        if (star < 0) return Source == source ? Destination : null;
        var prefix = Source.AsSpan(0, star);
        var suffix = Source.AsSpan(star + 1);
        if (source.Length < prefix.Length + suffix.Length ||
            !source.AsSpan().StartsWith(prefix, StringComparison.Ordinal) ||
            !source.AsSpan().EndsWith(suffix, StringComparison.Ordinal))
            return null;
        int insert = Destination.IndexOf('*');
        return string.Concat(Destination.AsSpan(0, insert), source.AsSpan(prefix.Length, source.Length - prefix.Length - suffix.Length),
            Destination.AsSpan(insert + 1));
    }

    internal bool Matches(string name) => Source.Contains('*')
        ? (this with { Destination = "*" }).Map(name) != null : Source == name;

    internal string? Unmap(string destination) => Destination == null ? null :
        new FetchRefSpec(Destination, Source, false, false).Map(destination);
}

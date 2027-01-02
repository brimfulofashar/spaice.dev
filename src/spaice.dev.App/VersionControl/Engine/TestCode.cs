namespace VersionControl.Engine;

/// <summary>Which files are tests, by where they lie and what they are called, as the usual tools have it.</summary>
internal static class TestCode
{
    public static bool Is(string path)
    {
        var parts = path.Split('/', '\\');
        return parts[..^1].Any(IsFolder) || parts is ["spec", _, ..] || IsFile(parts[^1]);
    }

    /// <summary>A folder "Test" is as likely the part of a program that tests something: only "test" is one of tests.</summary>
    private static bool IsFolder(string name)
        => name is "test" || name.ToLowerInvariant() is "tests" or "__tests__"
           || name.EndsWith("Tests", StringComparison.Ordinal) || name.EndsWith(".Test", StringComparison.Ordinal) || name.EndsWith("-tests", StringComparison.Ordinal) || name.EndsWith("_tests", StringComparison.Ordinal);

    private static bool IsFile(string name)
    {
        var dot = name.LastIndexOf('.');
        var (stem, end) = dot < 0 ? (name, "") : (name[..dot], name[dot..].ToLowerInvariant());
        return new[] { ".test", ".tests", ".spec", "_test", "_spec", "-test", "-spec" }.Any(e => stem.EndsWith(e, StringComparison.Ordinal))
               || end == ".py" && stem.StartsWith("test_", StringComparison.Ordinal)
               // OrderTest.cs is one, and a page OrderTest.razor is not.
               || end is ".cs" or ".vb" or ".fs" or ".java" or ".kt" or ".scala" or ".php" or ".swift" && (stem.EndsWith("Tests", StringComparison.Ordinal) || stem.EndsWith("Test", StringComparison.Ordinal)) && stem.Length > 5;
    }
}

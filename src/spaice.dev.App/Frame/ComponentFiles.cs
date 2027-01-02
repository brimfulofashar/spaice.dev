using System.Reflection;
using System.Runtime.Loader;

namespace spaice.dev.App.Frame;

/// <summary>
/// The files with the features, one for each. They lie within the program, and one of the same name in the folder
/// "components" beside it is taken instead: so a feature can be replaced or added alone, and the others stay as they are.
/// Nothing lists them: what is there is found.
/// </summary>
public static class ComponentFiles
{
    private const string Prefix = "spaice.dev.", Inside = "components/";

    private static readonly string Beside = Path.Combine(AppContext.BaseDirectory, "components");
    private static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.Ordinal);

    static ComponentFiles() => AssemblyLoadContext.Default.Resolving += (_, name) => name.Name is { } file && file.StartsWith(Prefix, StringComparison.Ordinal) ? Open(file) : null;

    /// <summary>The features there are, by name: "Tasks.Plan" is in spaice.dev.Tasks.Plan.dll.</summary>
    public static IReadOnlyList<string> Names { get; } = Files(Beside)
        .Concat((Assembly.GetEntryAssembly()?.GetManifestResourceNames() ?? []).Where(r => r.StartsWith(Inside, StringComparison.Ordinal)).Select(r => Path.GetFileNameWithoutExtension(r[Inside.Length..])))
        // The tests have them as files of their own, beside the core.
        .Concat(Files(AppContext.BaseDirectory))
        .Select(NameOf).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();

    /// <summary>The feature that an assembly is, "Tasks.Plan" for spaice.dev.Tasks.Plan; null when it is none.</summary>
    public static string? NameOf(string assembly)
        => assembly.StartsWith(Prefix, StringComparison.Ordinal) && !assembly.StartsWith(Prefix + "App", StringComparison.Ordinal) && assembly[Prefix.Length..] is var name && name.Split('.').Length == 2 ? name : null;

    private static IEnumerable<string> Files(string folder) => Directory.Exists(folder) ? Directory.GetFiles(folder, Prefix + "*.dll").Select(f => Path.GetFileNameWithoutExtension(f)) : [];

    /// <summary>A feature's file, opened; null when it isn't there or can't be read.</summary>
    public static Assembly? Load(string component)
    {
        try { return Open(Prefix + component) ?? Assembly.Load(Prefix + component); }
        catch (Exception e) when (e is IOException or BadImageFormatException) { return null; }
    }

    /// <summary>From its bytes, so that the file can be replaced while spaice runs. It counts from the next start on.</summary>
    private static Assembly? Open(string file)
    {
        lock (Loaded)
        {
            if (Loaded.TryGetValue(file, out var loaded)) return loaded;
            var beside = Path.Combine(Beside, file + ".dll");
            using var bytes = File.Exists(beside) ? File.OpenRead(beside) : Assembly.GetEntryAssembly()?.GetManifestResourceStream($"{Inside}{file}.dll");
            return bytes is null ? null : Loaded[file] = AssemblyLoadContext.Default.LoadFromStream(bytes);
        }
    }
}

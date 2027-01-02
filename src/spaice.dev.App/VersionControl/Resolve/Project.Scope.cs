using System.Text.RegularExpressions;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>What is in scope in a file without the file saying so, and names that only look like the project's.</summary>
internal sealed partial class Project
{
    /// <summary>A .NET project says which files belong together, and can import namespaces for all of them.</summary>
    internal static bool IsBuildFile(string path)
        => path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || path[(path.LastIndexOfAny(new[] { '/', '\\' }) + 1)..] is "Directory.Build.props" or "Directory.Build.targets";

    [GeneratedRegex(@"<!--.*?-->", RegexOptions.Singleline)] private static partial Regex XmlRemark();
    [GeneratedRegex(@"<Using\s([^>]*)>")] private static partial Regex UsingItem();
    [GeneratedRegex("(\\w+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')")] private static partial Regex XmlValue();

    [GeneratedRegex(@"<ImplicitUsings>\s*(enable|true)\s*<", RegexOptions.IgnoreCase)] private static partial Regex Implicit();
    [GeneratedRegex("Sdk\\s*=\\s*[\"']Microsoft\\.NET\\.Sdk(\\.\\w+)?")] private static partial Regex Sdk();

    private static readonly string[] Implied = { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" };
    private static readonly string[] ImpliedWorker = { "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging" };
    private static readonly string[] ImpliedWeb = ImpliedWorker.Concat(new[] { "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Routing", "System.Net.Http.Json" }).ToArray();

    [GeneratedRegex(@"<RootNamespace>\s*([^<]*?)\s*</RootNamespace>")] private static partial Regex RootNamespace();
    [GeneratedRegex(@"\$\(\[System\.IO\.Path\]::GetFileNameWithoutExtension\(['""]?([\w.-]+)['""]?\)\)")] private static partial Regex WithoutLastPart();

    /// <summary>The namespace each .NET project gives to what says none: what it or a file above it sets, or its own name.</summary>
    private IEnumerable<(string Folder, string Namespace)> RootNamespaces()
    {
        static (string Folder, string Name) Parted(string path) => path.LastIndexOf('/') is var slash and >= 0 ? (path[..slash], path[(slash + 1)..]) : ("", path);
        var files = Parsed.Where(p => p.Language == null && IsBuildFile(p.Path)).Select(p => (At: Parted(p.Path.Replace('\\', '/')), Text: string.Concat(p.Lines))).ToList();
        var set = files.Select(f => (f.At, Says: RootNamespace().Match(XmlRemark().Replace(f.Text, "")))).Where(f => f.Says.Success).ToLookup(f => f.At.Folder, f => (f.At.Name, Says: f.Says.Groups[1].Value), StringComparer.OrdinalIgnoreCase);
        foreach (var (at, _) in files.Where(f => f.At.Name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.At.Name, StringComparer.Ordinal))
        {
            var name = at.Name[..^".csproj".Length];
            var says = set[at.Folder].Where(s => s.Name == at.Name).Select(s => s.Says).FirstOrDefault();
            for (var folder = at.Folder; says == null; folder = Parted(folder).Folder)
            {
                says = set[folder].Where(s => s.Name.StartsWith("Directory.", StringComparison.Ordinal)).Select(s => s.Says).FirstOrDefault();
                if (folder.Length == 0) break;
            }
            // Shop.Orders.List may have its pages in Shop.Orders.
            says = WithoutLastPart().Replace((says ?? name).Replace("$(MSBuildProjectName)", name), m => m.Groups[1].Value.LastIndexOf('.') is > 0 and var dot ? m.Groups[1].Value[..dot] : m.Groups[1].Value);
            yield return (at.Folder, (says.Contains('$') ? name : says).Replace('-', '_').Replace(' ', '_'));
        }
    }

    /// <summary>global using Shop.Orders; in one file, and &lt;Using Include="Shop.Orders" /&gt; in the project, count for every file of it.</summary>
    private void ShareImports()
    {
        static string FolderOf(string path) => path.LastIndexOf('/') is > 0 and var slash ? path[..slash] : "";
        static bool Under(string folder, string above) => above.Length == 0 || folder == above || folder.StartsWith(above + "/", StringComparison.OrdinalIgnoreCase);

        var given = new List<(string Folder, bool All, string? Family, string? Name, Import Import)>(); // All: of every project below it, too
        var sdks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var implied = new List<(string Folder, bool All)>();
        var projects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Parsed)
        {
            if (p.Language != null || !IsBuildFile(p.Path)) continue;
            var folder = FolderOf(p.Path.Replace('\\', '/'));
            var one = p.Path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase);
            if (one) projects.Add(folder);
            var text = string.Concat(p.Lines);
            if (one && Sdk().Match(text) is { Success: true } sdk) sdks[folder] = sdk.Groups[1].Value;
            if (Implicit().IsMatch(text)) implied.Add((folder, !one));
            if (!text.Contains("<Using ", StringComparison.Ordinal)) continue;
            foreach (Match m in UsingItem().Matches(XmlRemark().Replace(text, "")))
            {
                var says = XmlValue().Matches(m.Groups[1].Value).GroupBy(x => x.Groups[1].Value).ToDictionary(g => g.Key, g => g.Last().Groups[2].Value + g.Last().Groups[3].Value);
                if (!says.TryGetValue("Include", out var names)) continue;
                foreach (var name in names.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    given.Add((folder, !one, "csharp", says.GetValueOrDefault("Alias") is { Length: > 0 } alias ? alias : null, new Import { Names = name.Split('.') }));
            }
        }
        string ProjectOf(string folder)
        {
            for (; ; folder = FolderOf(folder))
                if (projects.Contains(folder)) return folder;
                else if (folder.Length == 0) return "";
        }
        foreach (var f in _files) foreach (var (name, import) in f.ForAll) given.Add((ProjectOf(f.Folder), false, f.Rules.Family, name, import));
        // <ImplicitUsings>enable</ImplicitUsings>: which namespaces those are depends on the kind of project. Code of the project can add to them.
        foreach (var folder in projects)
            if (implied.Any(i => i.All ? Under(folder, i.Folder) : folder.Equals(i.Folder, StringComparison.OrdinalIgnoreCase)))
                foreach (var name in Implied.Concat(sdks.GetValueOrDefault(folder) is ".Web" ? ImpliedWeb : sdks.GetValueOrDefault(folder) is ".Worker" ? ImpliedWorker : Array.Empty<string>()))
                    if (_families.TryGetValue("csharp", out var net) && net.Namespaces.Contains(name)) given.Add((folder, false, "csharp", null, new Import { Names = name.Split('.') }));
        if (given.Count == 0) return;
        foreach (var f in _files)
        {
            var project = ProjectOf(f.Folder);
            foreach (var (folder, all, family, name, import) in given)
            {
                if (family != f.Rules.Family || !(all ? Under(project, folder) || Under(f.Folder, folder) : project.Equals(folder, StringComparison.OrdinalIgnoreCase)) || f.Opened.Contains(import)) continue;
                if (name == null) f.Opened.Add(import); else f.Imports.TryAdd(name, import);
            }
        }
    }

    /// <summary>[Audit], [Key, Audit("x")], [return: Audit]: the word names an attribute, as no type can stand there.</summary>
    internal static bool IsAttributeName(Tok[] t, int i, int end)
    {
        if (i == 0 || i + 1 >= t.Length || t[i + 1].Text is not ("]" or "," or "(")) return false;
        var j = i - 1;
        while (j > 0 && t[j].Is(","))
        {
            j--;
            if (t[j].Kind == TokKind.Close) j = t[j].Match - 1;
            while (j > 0 && (t[j].Kind == TokKind.Word || t[j].Is("."))) j--;
        }
        if (j > 1 && t[j].Is(":") && t[j - 1].Kind == TokKind.Word) j -= 2;
        return j >= 0 && t[j].Is("[") && t[j].Kind == TokKind.Open;
    }

    /// <summary>What a name in that place stands for: a type that is an attribute, or something from outside the project.</summary>
    internal Found? AttributeNamed(CodeFile f, ParsedUnit unit, Symbol? self, string name, Found? found)
    {
        if (found is { Symbols.Count: > 0 } && (found.Symbols.Any(s => s.Role != Role.Type) || found.Symbols.Any(s => IsAttribute(s, 0)))) return found;
        if (Lookup(f, unit, self, name + f.Rules.AttributeSuffix, true) is { } full) return full;
        return found is { Symbols.Count: > 0 } ? new Found { Outside = true, Certain = true, Value = Ty.Outside } : found;
    }

    /// <summary>Called so, or built on something that is. Read from the heading, as this is asked before all base types are known.</summary>
    private bool IsAttribute(Symbol s, int depth)
    {
        var suffix = s.Code.Rules.AttributeSuffix!;
        if (s.Name.EndsWith(suffix, StringComparison.Ordinal)) return true;
        if (depth > 12 || s.Role != Role.Type) return false;
        if (s.Units.Count > 1 && s.OutsideBase) return true; // another part of it may say so
        if (s.NameAt < 0) return false;
        var t = s.Code.T;
        var bases = false;
        for (var i = s.NameAt + 1; i < t.Length && t[i].Kind != TokKind.End && !t[i].Is("{") && !t[i].Is("where"); i++)
        {
            if (t[i].Kind == TokKind.Open && t[i].Match > i) i = t[i].Match;
            else if (t[i].Is(":")) bases = true;
            else if (bases && t[i].Name && (t[i].Text.EndsWith(suffix, StringComparison.Ordinal) || FamilyOf(s.Code).Types.TryGetValue(t[i].Text, out var on) && on.Any(o => o != s && IsAttribute(o, depth + 1)))) return true;
        }
        return false;
    }
}

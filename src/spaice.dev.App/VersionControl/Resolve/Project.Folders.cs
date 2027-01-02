using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace VersionControl.Resolve;

/// <summary>
/// require(`./commands/${name}`): one file of a folder, and which is only known when it runs. What it is given says what
/// all files of the folder are given. The code that loads them depends on none of them: that is what loading by name is for.
/// </summary>
internal sealed partial class Project
{
    private readonly ConcurrentDictionary<(CodeFile, string), Ty?> _plugged = new();

    /// <summary>What a path with a * for each part that isn't known gives: what the files that fit give out.</summary>
    internal Ty? RequiredFrom(CodeFile f, string pattern) => _settled ? _plugged.GetOrAdd((f, pattern), _ => ReadLoaded(f, pattern)) : ReadLoaded(f, pattern);

    /// <summary>The parameter whose name stands at a token, of a function that is no unit of its own.</summary>
    internal (Parameter What, Symbol Of)? TakenAt(CodeFile f, int at)
    {
        foreach (var s in f.Small.Values)
            if (s.Role == Role.Callable && s.Parameters is { Count: > 0 } takes && takes[0].NameAt <= at && takes[^1].NameAt >= at && takes.Find(p => p.NameAt == at) is { } p) return (p, s);
        return null;
    }

    /// <summary>What require('./pay') itself is, when that is one thing.</summary>
    internal Symbol? Given(CodeFile f, string path) => Resolve(f, new Import { Path = Unquote(path) }) is { Outside: false, Symbols: [var one] } ? one : null;

    private Ty? ReadLoaded(CodeFile f, string pattern)
    {
        // Without a folder said it could be any file.
        if (!pattern.StartsWith('.') || pattern.IndexOf('*') is var star && (star < 0 || !pattern[..star].Any(c => char.IsLetterOrDigit(c)))) return null;
        var full = Normalise((f.Folder.Length > 0 ? f.Folder + "/" : "") + pattern);
        var fits = new Regex("^" + Regex.Escape(full).Replace("\\*", "[^/]+") + "(/index)?$", RegexOptions.CultureInvariant);
        var all = new List<Symbol>();
        foreach (var other in FamilyOf(f).ByPath.Values.OrderBy(x => x.Path, StringComparer.Ordinal))
        {
            if (other == f || !fits.IsMatch(other.Path) && !fits.IsMatch(other.Stem)) continue;
            var path = Path.GetRelativePath("/" + f.Folder, "/" + other.Path).Replace('\\', '/');
            var found = Resolve(f, new Import { Path = path.StartsWith('.') ? path : "./" + path });
            if (!found.Outside) all.AddRange(found.Symbols.Where(s => s.Role is Role.Type or Role.Callable || s.Members != null));
        }
        return all.Count == 0 ? null : new Ty { Of = all.Distinct().ToArray(), Static = true, Plug = true };
    }
}

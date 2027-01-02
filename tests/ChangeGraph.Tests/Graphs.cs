using System.Text;
using VersionControl.Git;
using VersionControl.Resolve;
using VersionControl.Storage;
using VersionControl.Syntax;
using VersionControl.Text;

namespace ChangeGraph.Tests;

/// <summary>
/// The saved code graph, brought up to date, against one that is worked out from the start: the same files are edited at
/// random, a little at a time, and both have to say the same after each edit.
/// </summary>
internal static class GraphCheck
{
    private static readonly LanguageRegistry Languages = LanguageRegistry.Default;

    /// <summary>Everything that is told of a map, in one text.</summary>
    public static string Tell(CodeMap m)
    {
        static string At(ParsedUnit u) { var s = u.Name; for (var p = u.Parent; p != null; p = p.Parent) s = p.Name + "/" + s; return $"{u.Kind} {s}#{u.Ordinal}:{u.StartLine}"; }
        var sb = new StringBuilder();
        foreach (var f in m.Files) sb.Append($"file {f.Path} {f.Language?.Name} {f.Length} {m.Skipped.Contains(f.Path)}\n");
        foreach (var s in m.Symbols) sb.Append($"{s.Kind} {s.Label} {s.Namespace} {s.Role} {s.File}:{s.Line}-{s.EndLine} {s.IsUnit} {At(s.Unit)} {string.Join(",", s.Declarations.Select(At))}\n");
        foreach (var l in m.Links.Select(l => $"{l.FromFile}:{l.Line} {At(l.From)} -> {l.To.Kind} {l.To.Label} {l.To.File}:{l.To.Line} {l.Sure} {l.Why} {l.Says}\n").Order(StringComparer.Ordinal)) sb.Append(l);
        return sb.ToString();
    }

    /// <summary>What a recording asks of a map: about the edited files only.</summary>
    public static string TellOf(CodeMap m, IReadOnlySet<string> only)
    {
        static string At(ParsedUnit u) => $"{u.Kind} {u.Parent?.Name}/{u.Name}#{u.Ordinal}:{u.StartLine}";
        var sb = new StringBuilder();
        foreach (var l in m.Links.Where(l => only.Contains(l.FromFile)).Select(l => $"{l.FromFile}:{l.Line} {At(l.From)} -> {l.To.Label} {l.To.File}:{l.To.Line}-{l.To.EndLine} {l.Sure} {l.Why} {l.Says}\n").Order(StringComparer.Ordinal)) sb.Append(l);
        foreach (var l in m.Loose.Where(l => only.Contains(l.FromFile)).Select(l => $"loose {l.FromFile}:{l.Line} {At(l.From)} {l.Name}: {string.Join(" ", l.Candidates.Select(c => c.Label + "@" + c.File + ":" + c.Line).Order(StringComparer.Ordinal))}\n").Order(StringComparer.Ordinal)) sb.Append(l);
        var own = m.Files.Where(f => only.Contains(f.Path)).SelectMany(f => f.Root.SelfAndDescendants().Select(u => (f, u))).ToList();
        var units = own.Select(x => x.u).ToHashSet();
        foreach (var r in m.Required.Where(r => units.Contains(r.To.Unit) || units.Contains(r.From)).Select(r => $"required {At(r.From)} {r.To.Label}\n").Order(StringComparer.Ordinal)) sb.Append(r);
        foreach (var (f, u) in own)
        {
            sb.Append($"imports {At(u)} {string.Join(" ", m.ImportLines(f.Path, u))} {string.Join(" ", m.OpenedNamespaces(f.Path, u).Select(n => n.Namespace + "@" + n.File))}\n");
        }
        return sb.ToString();
    }

    public sealed class Tally { public int Edits, Updated, Followed, Full, Recorded, Again, Reached, OfFiles; public Dictionary<string, int> Why = new(), WhyAgain = new(); public string? Wrong; }

    /// <param name="files">Path → text.</param>
    public static Tally Run(Dictionary<string, string> files, int edits, Random rng, string folder, bool simple, CodeCache? cache = null)
    {
        var tally = new Tally();
        GitFiles Now() { var g = new GitFiles(); foreach (var (p, t) in files) { var b = Encoding.UTF8.GetBytes(t); g.Set(p, new GitFile(GitHash.Of(t), GitFiles.Plain, () => b)); } return g; }
        var graph = new CodeGraph(folder);
        var other = new CodeGraph(folder);
        var now = Now();
        graph.Map("map", now, now.IdOf, Languages, cache);
        var code = files.Keys.Where(p => Languages.ForPath(p) is { HasGrammar: true }).Order(StringComparer.Ordinal).ToList();
        if (code.Count == 0) return tally;
        for (var e = 0; e < edits; e++)
        {
            var path = code[rng.Next(code.Count)];
            var before = files[path];
            var all = new Dictionary<string, string>(files);
            string what;
            if (!simple && rng.Next(8) == 0)
            {
                // A whole file: gone, there twice, called something else; or a name that is another one everywhere.
                if (code.Count < 2) continue;
                var to = path.Insert(path.LastIndexOf('.'), rng.Next(1000).ToString());
                what = "a file";
                switch (rng.Next(4))
                {
                    case 0: files.Remove(path); break;
                    case 1: files[to] = before; break;
                    case 2: files.Remove(path); files[to] = before; break;
                    default:
                        var some = System.Text.RegularExpressions.Regex.Matches(before, @"\b[A-Za-z_]\w{2,}\b");
                        if (some.Count == 0) continue;
                        var name = some[rng.Next(some.Count)].Value;
                        foreach (var p in code) files[p] = System.Text.RegularExpressions.Regex.Replace(files[p], @"\b" + name + @"\b", name + "X");
                        what = "the name " + name;
                        break;
                }
            }
            else
            {
                if (Edit(before, files, code, path, rng, simple) is not { } after || after == before) { e--; if (rng.Next(200) == 0) e++; continue; }
                files[path] = after;
                what = Difference(before, after);
            }
            code = files.Keys.Where(p => Languages.ForPath(p) is { HasGrammar: true }).Order(StringComparer.Ordinal).ToList();
            now = Now();
            var only = new HashSet<string> { files.ContainsKey(path) ? path : code[0] };
            if (rng.Next(4) == 0) only.Add(code[rng.Next(code.Count)]);
            tally.Edits++;
            var fresh = CodeMap.Of(now, Languages, cache: cache);
            var kept = graph.Map("map", now, now.IdOf, Languages, cache);
            if (graph.How == "updated") tally.Updated++; else if (graph.How == "followed") { tally.Followed++; tally.Reached += graph.Reached; tally.OfFiles += files.Count; } else { tally.Full++; if (graph.Why.Contains("Exception")) tally.Wrong ??= graph.Why; tally.Why[graph.Why.Split((char)10)[0]] = tally.Why.GetValueOrDefault(graph.Why.Split('\n')[0]) + 1; }
            string? Differ(string which, string a, string b) => a == b ? null : $"{which} after an edit of {path} ({graph.How}, {other.How}):\n{Difference(a, b)}\n--- the edit\n{what}";
            tally.Wrong ??= Differ("map", Tell(fresh), Tell(kept));
            // As the next command finds it.
            var again = new CodeGraph(folder);
            tally.Wrong ??= Differ("saved map", Tell(fresh), Tell(again.Map("map", now, now.IdOf, Languages, cache)));
            if (again.How != "saved") tally.Wrong ??= "it was not saved";
            tally.Wrong ??= Differ("recording", TellOf(CodeMap.Of(now, Languages, only, cache), only), TellOf(other.Map("record", now, now.IdOf, Languages, cache, only), only));
            if (other.How != "full") tally.Recorded++;
            tally.Again += Math.Max(0, graph.Tries - 1) + Math.Max(0, other.Tries - 1);
            if (other.Tries > 1) tally.WhyAgain[other.WhyAgain] = tally.WhyAgain.GetValueOrDefault(other.WhyAgain) + 1;
            if (other.Why.Contains("Exception")) tally.Wrong ??= other.Why;
            if (tally.Wrong != null) break;
            // Mistakes would add up to code that nothing can be found in.
            if (what.StartsWith("a file") || what.StartsWith("the name") ? rng.Next(4) > 0 : rng.Next(3) == 0) (files, code) = (all, all.Keys.Where(p => Languages.ForPath(p) is { HasGrammar: true }).Order(StringComparer.Ordinal).ToList());
        }
        return tally;
    }

    private static string Difference(string a, string b)
    {
        var (x, y) = (a.Split('\n'), b.Split('\n'));
        var lines = string.Join("\n", x.Except(y).Take(6).Select(l => "- " + l).Concat(y.Except(x).Take(6).Select(l => "+ " + l)));
        if (lines.Length > 0 || a == b) return lines;
        // The same lines, but in another order or another number of times.
        var i = Enumerable.Range(0, Math.Min(x.Length, y.Length)).FirstOrDefault(k => x[k] != y[k], Math.Min(x.Length, y.Length));
        return $"{x.Length} lines, now {y.Length}; line {i}:\n- {x.ElementAtOrDefault(i)}\n+ {y.ElementAtOrDefault(i)}";
    }

    /// <summary>One small change of the kind people make, or of the kind nobody does.</summary>
    private static string? Edit(string text, Dictionary<string, string> files, List<string> code, string path, Random rng, bool simple)
    {
        var lines = Lines.Split(text);
        if (lines.Count < 3) return null;
        var at = rng.Next(lines.Count);
        var words = System.Text.RegularExpressions.Regex.Matches(lines[at], @"[A-Za-z_]\w*");
        string Word()
        {
            var from = files[rng.Next(3) == 0 ? code[rng.Next(code.Count)] : path];
            var all = System.Text.RegularExpressions.Regex.Matches(from, @"[A-Za-z_]\w*");
            return all.Count == 0 ? "x" : all[rng.Next(all.Count)].Value;
        }
        switch (rng.Next(simple ? 5 : 10))
        {
            // A word for another one.
            case 0 or 1 when words.Count > 0:
                var w = words[rng.Next(words.Count)];
                lines[at] = lines[at][..w.Index] + Word() + lines[at][(w.Index + w.Length)..];
                break;
            // A line twice: a statement more, often.
            case 2: lines.Insert(at, lines[at]); break;
            case 3: lines.Insert(at, "\n"); break;
            // A number.
            case 4:
                var n = System.Text.RegularExpressions.Regex.Match(lines[at], @"\d+");
                if (!n.Success) return null;
                lines[at] = lines[at][..n.Index] + rng.Next(100) + lines[at][(n.Index + n.Length)..];
                break;
            case 5: lines.RemoveAt(at); break;
            // A line from elsewhere in the file, or from another one.
            case 6:
                var other = Lines.Split(files[rng.Next(2) == 0 ? path : code.Where(c => Path.GetExtension(c) == Path.GetExtension(path)).ElementAt(0)]);
                lines.Insert(at, other[rng.Next(other.Count)]);
                break;
            case 7: (lines[at], lines[lines.Count / 2]) = (lines[lines.Count / 2], lines[at]); break;
            // A few lines at once.
            case 8:
                for (var k = 0; k < 3 && at < lines.Count - 1; k++) lines.RemoveAt(at);
                break;
            // A comment that says a type.
            case 9:
                var sign = Path.GetExtension(path) is ".py" or ".rb" or ".sh" or ".ps1" or ".r" or ".R" ? "#" : Path.GetExtension(path) is ".lua" or ".sql" ? "---" : "/// ";
                lines.Insert(at, $"{sign} @{new[] { "param", "return", "type", "field" }[rng.Next(4)]} {{{Word()}}} {Word()}\n");
                break;
            default: return null;
        }
        return string.Concat(lines);
    }

    /// <summary>graph [folder] [edits] [seed]: over the files of a folder.</summary>
    public static int Command(string[] args)
    {
        var files = new Dictionary<string, string>();
        var all = Folder.Read(args[0]);
        foreach (var p in all.Keys) if (Languages.ForPath(p) != null || p.EndsWith(".csproj") || p.EndsWith(".json")) files[p] = all[p];
        var seed = args.Length > 2 ? int.Parse(args[2]) : Environment.TickCount;
        using var folder = new Tests.TempFolder("cggraph-");
        var t = Run(files, args.Length > 1 ? int.Parse(args[1]) : 100, new Random(seed), folder.Path, simple: args.Contains("simple"));
        Console.WriteLine($"seed {seed}: {files.Count} files, {t.Edits} edits, {t.Updated} updated, {t.Followed} followed (to {t.Reached} of {t.OfFiles} files), {t.Full} in full, {t.Recorded} recordings not in full, {t.Again} tries in vain ({string.Join("; ", t.WhyAgain.Select(w => w.Value + " " + w.Key))}): {string.Join("; ", t.Why.OrderByDescending(w => w.Value).Select(w => $"{w.Value} {w.Key}"))}");
        if (t.Wrong != null) Console.WriteLine("WRONG " + t.Wrong);
        return t.Wrong == null ? 0 : 1;
    }
}

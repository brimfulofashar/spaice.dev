using System.Text.RegularExpressions;

namespace VersionControl.Resolve;

/// <summary>Next.js: files whose place says what they are. app/orders/[id]/page.tsx is /orders/5, inside the layout.tsx nearest to it.</summary>
internal sealed partial class Project
{
    /// <summary>The layout around a page or another layout.</summary>
    private readonly Dictionary<CodeFile, CodeFile> _layoutOf = new();
    private readonly List<(string[] Parts, string Path, bool Api, string Site)> _nextRoutes = new();

    private void FindNextPages()
    {
        lock (_packages) if (_settings == null) ReadSettings();
        foreach (var f in _codeAt.Values) if (Path.GetFileName(f.Path).StartsWith("next.config.", StringComparison.Ordinal)) _nextFolders.Add(f.Folder);
        FindNuxtPages();
        if (_nextFolders.Count == 0) return;
        var app = new List<(CodeFile F, string Root, string Name, string Site)>();
        foreach (var f in _codeAt.Values.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            if (!LoadsFiles(f.Rules)) continue;
            var path = f.Path.Replace('\\', '/');
            foreach (var folder in _nextFolders)
            foreach (var place in new[] { "app/", "src/app/", "pages/", "src/pages/" })
            {
                var root = (folder.Length > 0 ? folder + "/" : "") + place;
                if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                var rest = path[root.Length..];
                rest = rest[..rest.LastIndexOf('.')];
                if (place.EndsWith("app/", StringComparison.Ordinal)) app.Add((f, root, rest, folder.Length > 0 ? folder + "/" : ""));
                else
                {
                    if (_codeAt.Values.FirstOrDefault(x => x != f && x.Folder.Replace('\\', '/') + "/" == root && Path.GetFileNameWithoutExtension(x.Path) == "_app") is { } around) _layoutOf[f] = around;
                    if (Path.GetFileName(rest).StartsWith('_') || rest.EndsWith(".d", StringComparison.Ordinal) || rest.Contains(".test", StringComparison.Ordinal)) continue;
                    if (rest == "index") rest = "";
                    else if (rest.EndsWith("/index", StringComparison.Ordinal)) rest = rest[..^6];
                    _nextRoutes.Add((Route(rest), path, rest.StartsWith("api/", StringComparison.Ordinal), folder.Length > 0 ? folder + "/" : ""));
                }
                goto next;
            }
            next: ;
        }
        var layouts = app.Where(a => Path.GetFileName(a.Name) == "layout").GroupBy(a => a.Root + a.Name).ToDictionary(g => g.Key, g => g.First().F, StringComparer.OrdinalIgnoreCase);
        foreach (var (f, root, rest, site) in app)
        {
            var slash = rest.LastIndexOf('/');
            var name = rest[(slash + 1)..];
            var folder = slash < 0 ? "" : rest[..slash];
            if (name is "page" or "route" && !folder.Contains("(.", StringComparison.Ordinal)) _nextRoutes.Add((Route(folder), f.Path.Replace('\\', '/'), name == "route", site));
            if (name is not ("page" or "layout" or "loading" or "error" or "not-found" or "template" or "default")) continue;
            for (var at = name == "layout" ? Up(folder) : folder; at != null; at = Up(at))
                if (layouts.TryGetValue(root + (at.Length > 0 ? at + "/" : "") + "layout", out var layout)) { _layoutOf[f] = layout; break; }
        }

        static string? Up(string folder) => folder.Length == 0 ? null : folder.LastIndexOf('/') is > 0 and var s ? folder[..s] : "";
    }

    /// <summary>Nuxt: pages/orders/[id].vue is /orders/5, inside layouts/default.vue or the layout it names.</summary>
    private void FindNuxtPages()
    {
        foreach (var site in _codeAt.Values.Where(f => Path.GetFileName(f.Path).StartsWith("nuxt.config.", StringComparison.Ordinal)).Select(f => f.Folder.Length > 0 ? f.Folder + "/" : "").ToList())
        foreach (var place in new[] { "", "app/", "src/" })
        foreach (var p in _pages)
        {
            var path = p.Path.Replace('\\', '/');
            if (!p.IsVue || !path.StartsWith(site + place + "pages/", StringComparison.OrdinalIgnoreCase)) continue;
            var rest = path[(site + place + "pages/").Length..^4];
            if (rest == "index") rest = "";
            else if (rest.EndsWith("/index", StringComparison.Ordinal)) rest = rest[..^6];
            _nextRoutes.Add((Route(rest), path, false, site));
            var t = p.Script!.T;
            var at = Enumerable.Range(0, Math.Max(0, t.Length - 2)).FirstOrDefault(i => t[i].Is("layout") && t[i + 1].Is(":") && t[i + 2].Kind is TokKind.String or TokKind.Word, -1);
            if (at >= 0 && t[at + 2].Is("false")) continue;
            var name = at >= 0 && t[at + 2].Kind == TokKind.String ? Unquote(t[at + 2].Text) : "default";
            if (PageAt(site + place + "layouts/" + name + ".vue") is { IsVue: true } layout) _layoutOf[p.Script] = layout.Script!;
        }
    }

    // (shop) and @modal are not part of the address; [id] is any one part, [...rest] any number of them.
    private static string[] Route(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(x => !(x[0] == '(' && x[^1] == ')') && x[0] != '@')
        .Select(x => x.StartsWith("[[...", StringComparison.Ordinal) || x.StartsWith("[...", StringComparison.Ordinal) ? "{*rest}" : x[0] == '[' ? "{" + x.Trim('[', ']') + "}" : x).ToArray();

    private Dictionary<CodeFile, List<CodeFile>>? _importedBy;
    private readonly Dictionary<CodeFile, List<Sheet>> _reaching = new();

    /// <summary>The sheets imported by the files that lead to this one: what App imports holds for everything App shows.</summary>
    private List<Sheet> SheetsReaching(CodeFile f)
    {
        if (_reaching.TryGetValue(f, out var known)) return known;
        var all = _reaching[f] = new List<Sheet>();
        if (_sheetsOf.Count == 0) return all;
        if (_importedBy == null)
        {
            _importedBy = new();
            foreach (var (from, to) in _importsOf) foreach (var x in to) Put(from, x);
            foreach (var (page, layout) in _layoutOf) Put(layout, page);
            void Put(CodeFile from, CodeFile to) => (_importedBy.TryGetValue(to, out var list) ? list : _importedBy[to] = new List<CodeFile>()).Add(from);
        }
        var seen = new HashSet<CodeFile> { f };
        var next = new Queue<CodeFile>(seen);
        while (next.Count > 0)
        {
            var x = next.Dequeue();
            if (_sheetsOf.TryGetValue(x, out var sheets)) foreach (var s in sheets) if (!all.Contains(s)) all.Add(s);
            foreach (var by in _importedBy.GetValueOrDefault(x) ?? new List<CodeFile>()) if (seen.Add(by)) next.Enqueue(by);
        }
        return all;
    }

    private static readonly HashSet<string> Goes = new(StringComparer.Ordinal) { "push", "replace", "prefetch", "redirect", "permanentRedirect", "navigate", "navigateTo" };

    [GeneratedRegex(@"\$\{[^{}]*(\{[^{}]*\}[^{}]*)*\}")]
    private static partial Regex HoleInText();

    /// <summary>href="/orders", href={`/orders/${id}`}, router.push('/orders'), fetch('/api/orders')</summary>
    /// <returns>True when the string was an address of the project.</returns>
    private bool LinkAddress(CodeFile f, int i)
    {
        if (_nextRoutes.Count == 0) return false;
        var t = f.T;
        var said = Unquote(t[i].Text);
        if (said.Length == 0 || said[0] != '/') return false;
        var k = i - 1;
        if (k >= 0 && t[k].Is("{")) k--;
        var api = false;
        if (k < 1) return false;
        if (t[k].Text is "=" or ":") { if (t[k - 1].Text is not ("href" or "pathname" or "to" or "url" or "action")) return false; }
        else if (t[k].Is("(")) { api = t[k - 1].Is("fetch"); if (!api && !Goes.Contains(t[k - 1].Text)) return false; }
        else return false;
        var url = HoleInText().Replace(said, "\0");
        var cut = url.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) url = url[..cut];
        var parts = url.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && parts.All(x => x.Contains('\0'))) return false;
        var here = f.Path.Replace('\\', '/');
        var fits = _nextRoutes.Where(r => here.StartsWith(r.Site, StringComparison.OrdinalIgnoreCase) && Fits(r.Parts, parts)).OrderByDescending(r => Shared(r.Path, here)).ThenBy(r => r.Parts.Count(x => x[0] == '{')).ThenBy(r => r.Path, StringComparer.Ordinal).ToList();
        if (fits.Count == 0) return false;
        Link(f, t[i].Line, FileSymbol(fits[0].Path), true, api || fits[0].Api ? "asks for it" : "links to it");
        return true;
    }

    private void LinkLayout(CodeFile f)
    {
        if (!_layoutOf.TryGetValue(f, out var layout)) return;
        var root = f.Parsed.Root;
        Uses.Add(new CodeLink { From = root, FromFile = f.Path, To = FileSymbol(layout.Path.Replace('\\', '/')), Line = 0, Sure = true, Why = "gives it a layout" });
    }
}

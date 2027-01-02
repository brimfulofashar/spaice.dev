using System.Text.RegularExpressions;
using VersionControl.Syntax;
using VersionControl.Syntax.Markup;

namespace VersionControl.Resolve;

/// <summary>
/// The code in HTML and Razor files. Each language in a page is a CodeFile of its own over the same file, read like any
/// other; what is around it (the component's name and members, the scripts loaded beside it) is declared here.
/// </summary>
internal sealed partial class Project
{
    private readonly List<Page> _pages = new();
    private readonly List<Sheet> _sheets = new();

    /// <summary>What every view has from its base class: User is the one signed in, not the project's class User.</summary>
    private static readonly HashSet<string> OfViews = new("User Context Html Url Json Model ViewData ViewBag TempData Layout Path Output Component Request Response ModelState ViewContext PageContext HttpContext RouteData".Split(' '), StringComparer.Ordinal);

    private void AddPage(CodeFile f, Func<Language, ResolveRules> rulesOf, Func<Language, CodeTokens> readerOf)
    {
        var language = f.Parsed.Language!;
        var p = new Page(f, f.Parsed.Markup!) { IsComponent = f.Path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) };
        CodeFile? Part(string what, bool always)
        {
            if (!language.Embedded.TryGetValue(what, out var inner) || !inner.HasGrammar || !always && !p.Markup.Pieces.Any(x => x.Language == inner.Name)) return null;
            var rules = rulesOf(inner);
            return !rules.Any ? null : new CodeFile { Path = f.Path, Parsed = f.Parsed, Rules = rules, Reader = readerOf(inner), Folder = f.Folder, Stem = f.Stem, Page = p };
        }
        p.Code = Part("code", language.Template == "razor");
        p.Script = Part("script", false);
        if (Part("style", false) is { } style) p.Style = new Sheet(style);
        _pages.Add(p);
        if (p.Code != null) _files.Add(p.Code);
        if (p.Script != null) _files.Add(p.Script);
    }

    /// <summary>The tokens of one language in a page.</summary>
    private static void ReadPieces(CodeFile f)
    {
        var p = f.Page!;
        var all = new List<Tok>();
        foreach (var piece in p.Markup.Pieces)
        {
            if (piece.Language != f.Rules.Language) continue;
            var start = all.Count;
            var line = p.Markup.LineOf(piece.Start);
            f.Reader.Read(piece.Text, line, all);
            var apart = f != p.Code || piece.Kind is PieceKind.Members or PieceKind.Field || piece.Kind == PieceKind.Code && piece.Text.StartsWith("using", StringComparison.Ordinal);
            if (all.Count > start) all[start] = all[start] with { NewLine = apart, Adjacent = false };
            if (f == p.Code) p.Pieces.Add((piece, start, all.Count));
            else all.Add(new Tok { Text = ";", Kind = TokKind.End, Line = p.Markup.LineOf(piece.Start + piece.Text.Length), Match = -1 });
        }
        f.T = all.ToArray();
        if (f != p.Code) { CodeTokens.Pair(f.T); return; }
        var t = f.T;
        // Html.DisplayFor(m => m.Total): m is the page's model.
        for (var i = 0; i + 3 < t.Length; i++)
        {
            if (t[i].Kind != TokKind.Word || !t[i].Text.EndsWith("For", StringComparison.Ordinal) || !t[i + 1].Is("(") || t[i + 2].Kind != TokKind.Word || !t[i + 3].Is("=>")) continue;
            var name = t[i + 2].Text;
            t[i + 3].Text = ",";
            var depth = 0;
            for (var k = i + 1; k < t.Length; k++)
            {
                if (t[k].Kind == TokKind.Open) depth++;
                else if (t[k].Kind == TokKind.Close && --depth == 0) break;
                if (t[k].Kind == TokKind.Word && t[k].Text == name && !(k > 0 && t[k - 1].Is("."))) t[k].Text = "Model";
            }
        }
        CodeTokens.Pair(t);
    }

    // ---- what a page declares ---------------------------------------------------------------------------------

    private void DeclarePage(Page p, List<(CodeFile, ParsedUnit, string, Symbol?)> later)
    {
        if (p.IsVue) { DeclareVue(p, later); return; }
        var root = p.File.Parsed.Root;
        if (p.Script != null) Declare(p.Script, root, null, "", later);
        if (p.Code is not { } c) return;
        var file = p.Path[(p.Path.LastIndexOfAny(new[] { '/', '\\' }) + 1)..];
        var stem = file[..file.LastIndexOf('.')];
        c.Namespace = NamespaceAround(p);
        Symbol? own = null;
        if (p.IsComponent && stem != "_Imports")
        {
            // OrderCard.razor.cs holds more of the same class.
            if (FamilyOf(c).Types.TryGetValue(stem, out var same)) own = same.FirstOrDefault(s => s.Owner == null && s.Code.Path.Equals(p.Path + ".cs", StringComparison.OrdinalIgnoreCase));
            if (own != null) c.Namespace = own.Namespace;
            else
            {
                own = new Symbol { Name = stem, Kind = "component", Role = Role.Type, Unit = root, IsUnit = true, Code = c, Namespace = c.Namespace };
                own.Units.Add(root);
                Register(own, null);
            }
        }
        else
        {
            own = new Symbol { Name = file, Kind = "file", Role = Role.Type, Unit = root, IsUnit = true, Code = c };
            own.Units.Add(root);
            Symbols.Add(own);
        }
        own.OutsideBase = true;
        p.Symbol = own;
        c.SymbolOf[root] = own;
        Declare(c, root, own, c.Namespace, later);
    }

    private Dictionary<string, string>? _namespaceOf;

    /// <summary>The namespace a component gets from the project's settings: worked out from the C# files around it, or else from the project's file.</summary>
    private string NamespaceAround(Page p)
    {
        if (_namespaceOf == null)
        {
            _namespaceOf = new(StringComparer.OrdinalIgnoreCase);
            var known = Symbols.Where(s => s.Owner == null && s.IsUnit && s.Namespace.Length > 0 && s.Code.Page == null && s.Code.Rules.Family == p.Code!.Rules.Family)
                .GroupBy(s => s.Code.Folder).ToDictionary(g => g.Key, g => g.GroupBy(s => s.Namespace).OrderByDescending(n => n.Count()).ThenBy(n => n.Key, StringComparer.Ordinal).First().Key);
            foreach (var (folder, ns) in known) _namespaceOf[folder] = ns;
            foreach (var (folder, ns) in RootNamespaces()) _namespaceOf.TryAdd(folder, ns);
            // Shop/Data holds Shop.Data, so Shop holds Shop.
            foreach (var (folder, ns) in known.OrderBy(k => k.Key, StringComparer.Ordinal))
                for (var (f, n) = (folder, ns); f.LastIndexOf('/') is > 0 and var a && n.LastIndexOf('.') is > 0 and var b && f[(a + 1)..].Equals(n[(b + 1)..], StringComparison.OrdinalIgnoreCase); )
                {
                    (f, n) = (f[..a], n[..b]);
                    _namespaceOf.TryAdd(f, n);
                }
            foreach (var q in _pages)
                if (q.Markup.Directives.FirstOrDefault(d => d.Name == "namespace").Value is { Length: > 0 } said) _namespaceOf[q.File.Folder] = said;
        }
        var rest = "";
        for (var at = p.File.Folder; ; )
        {
            if (_namespaceOf.TryGetValue(at, out var ns)) return ns + rest;
            var slash = at.LastIndexOf('/');
            if (at.Length == 0) return "";
            rest = "." + at[(slash + 1)..].Replace('-', '_').Replace(' ', '_') + rest;
            at = slash < 0 ? "" : at[..slash];
        }
    }

    /// <summary>The _Imports.razor or _ViewImports.cshtml files whose directives apply to a page, nearest first.</summary>
    private IEnumerable<Page> ImportsFor(Page p)
    {
        var name = p.IsComponent ? "_Imports.razor" : "_ViewImports.cshtml";
        for (var at = p.File.Folder; ; at = at.LastIndexOf('/') is > 0 and var slash ? at[..slash] : "")
        {
            if (PageAt(at.Length == 0 ? name : at + "/" + name) is { } found && found != p) yield return found;
            if (at.Length == 0) yield break;
        }
    }

    private Dictionary<string, Page>? _pageAt;
    private Page? PageAt(string path)
        => (_pageAt ??= _pages.GroupBy(p => p.Path.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)).GetValueOrDefault(path);

    /// <summary>What a page has besides its units: its model, what is injected, members in one line with others, its base types.</summary>
    private void FindPageMembers(Page p)
    {
        if (p.Code is not { } c || p.Symbol is not { } own) return;
        var root = p.File.Parsed.Root;
        var scope = new Scope(this, c, root) { Self = own };
        foreach (var (piece, start, end) in p.Pieces)
        {
            if (piece.Kind == PieceKind.Field) ReadFields(c, own, root, start, FieldEnd(c, end));
            else if (piece.Kind == PieceKind.Members) ReadFields(c, own, root, start, p.Pieces.FindLast(x => x.Piece.Block == piece.Block).End);
            else if (piece.Kind == PieceKind.TypeParameter && start < end) (own.TypeParameters ??= new List<string>()).Add(c.T[start].Text);
            else if (piece.Kind == PieceKind.Base)
                for (var k = start; k < end; k++)
                {
                    var type = ReadType(scope, c.T, ref k, end);
                    if (type != null && !type.Of.Contains(own) && (type.Of.Length > 0 || type.Args.Length > 0)) own.Bases.Add(type);
                }
        }
        foreach (var shared in ImportsFor(p)) if (shared.Symbol != null) own.Bases.Add(Ty.Is(shared.Symbol));

        // "@model Order" has the name in the piece of glue after it.
        static int FieldEnd(CodeFile c, int end)
        {
            while (end < c.T.Length && c.T[end].Kind != TokKind.End) end++;
            return end;
        }
    }

    private static readonly HashSet<string> TextNames = new("class style id name title text label placeholder href src alt role tag format icon category tooltip helpertext caption heading message description cssclass theme".Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Three words in a row with only spaces or a full stop between them: text, and no code.</summary>
    [GeneratedRegex(@"(?<![\w.])(?!(?:new|is|as|await|not|and|or|when|switch|with|out|ref|in|typeof|throw|from|select|where|static|async)\b)[A-Za-z’']+,? (?!(?:is|as|not|and|or|when|switch|with|in)\b [A-Z(])[a-z’']+,? [a-z’']+\b(?! ?[(=.<\[])")]
    private static partial Regex Prose();

    /// <summary>Total="5" is code and Title="Order" a string: what the parameter's type says.</summary>
    private void BindValues(Page p)
    {
        if (p.Code is not { } c) return;
        foreach (var (piece, start, end) in p.Pieces)
        {
            // ToolTip.Tip="…": what comes after the dot is the property of the one before it, and of no other.
            if (piece.Kind == PieceKind.Parameter && piece.Parameter!.Contains('.')) for (var k = start + 1; k < end; k++) c.Settled[k] = true;
            if (piece.Kind == PieceKind.Parameter && start < end && (!FamilyOf(c).Types.TryGetValue(piece.Component!, out var made) || made.Any(m => m.TypeParameters?.Contains(piece.Parameter!) == true)))
            {
                // A library's component, or a type given for T.
                c.Settled[start] = true;
                continue;
            }
            if (piece.Kind != PieceKind.Maybe || start == end) continue;
            bool? text = null;
            if (FamilyOf(c).Types.TryGetValue(piece.Component!, out var types))
            {
                var member = types.SelectMany(t => FindMembers(Ty.Is(t), piece.Parameter!)).Select(m => m.Symbol).FirstOrDefault(m => m.Role == Role.Value);
                if (member?.Declared is { Of.Length: 0, Name: { } said }) text = said.TrimStart('?') is "string" or "String" or "object" or "Object";
                else if (member != null) text = false;
            }
            text ??= TextNames.Contains(piece.Parameter!) || piece.Parameter!.EndsWith("Class", StringComparison.Ordinal) || Prose().IsMatch(piece.Text) || piece.Text.Contains(' ') && !piece.Text.Contains('(') && !piece.Text.Contains('.');
            if (text != true) continue;
            for (var k = start; k < end; k++) c.T[k] = new Tok { Text = k == start ? "\"" + piece.Text + "\"" : ",", Kind = k == start ? TokKind.String : TokKind.Punct, Line = c.T[k].Line, Match = -1 };
        }
        // Its own symbol may be a class in a .cs file, which this file adds to.
        if (p.Symbol is { } own && !own.Units.Contains(p.File.Parsed.Root)) own.Units.Add(p.File.Parsed.Root);
    }

    // ---- what a page loads ---------------------------------------------------------------------------------------

    private Dictionary<string, ParsedFile> _paths = new();
    private Dictionary<string, List<string>> _named = new();
    private readonly Dictionary<CodeFile, List<Page>> _pagesWith = new();
    private readonly Dictionary<string, Sheet> _sheetAt = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CodeFile> _codeAt = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The sheets that code imports: import './site.css'.</summary>
    private readonly Dictionary<CodeFile, List<Sheet>> _sheetsOf = new();
    private List<Sheet> _bundled = new(), _loaded = new();
    private bool? _hasWeb;
    private bool HasWeb => _hasWeb ??= _pages.Count > 0 || _sheets.Count > 0 || _files.Any(f => f.Rules.Family == "javascript");

    /// <summary>The files a script imports.</summary>
    private readonly Dictionary<CodeFile, List<CodeFile>> _importsOf = new();

    internal static bool LoadsFiles(ResolveRules r) => r.Family == "javascript";

    /// <summary>Works out which style sheets and scripts come together in a page, and lets those scripts see each other's names.</summary>
    private void FindLoaded()
    {
        if (!HasWeb) return;
        _paths = Parsed.GroupBy(f => f.Path.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        _named = _paths.Keys.GroupBy(k => k[(k.LastIndexOf('/') + 1)..], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderBy(k => k, StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var s in _sheets) _sheetAt[s.File.Path.Replace('\\', '/')] = s;
        foreach (var f in _files) if (f.Page == null) _codeAt[f.Path.Replace('\\', '/')] = f;
        Parallel.ForEach(_sheets, s => { Split(s.File); s.Read(string.Concat(s.File.Parsed.Lines), 0, s.File.Parsed.Language!.Grammar); });
        Parallel.ForEach(_pages, p =>
        {
            Split(p.File);
            if (p.Style is not { } style) return;
            Split(style.File);
            var language = p.File.Parsed.Language!.Embedded["style"];
            foreach (var piece in p.Markup.Pieces) if (piece.Language == language.Name) style.Read(piece.Text, p.Markup.LineOf(piece.Start), language.Grammar);
        });

        // Usings and the like that apply to a whole folder.
        foreach (var p in _pages)
            if (p.Code != null)
                foreach (var shared in ImportsFor(p))
                {
                    p.Code.Opened.AddRange(shared.Code!.Opened.Where(o => !o.Beside));
                    foreach (var (name, import) in shared.Code.Imports) p.Code.Imports.TryAdd(name, import);
                }

        List<Sheet> With(IEnumerable<Sheet> sheets)
        {
            var all = new List<Sheet>();
            void Take(Sheet s)
            {
                if (all.Contains(s)) return;
                all.Add(s);
                foreach (var (url, _, import) in s.Urls) if (import && FindUrl(s.File.Folder, url) is { } path && _sheetAt.TryGetValue(path, out var more)) Take(more);
            }
            foreach (var s in sheets) Take(s);
            return all;
        }
        foreach (var s in _sheets) if (s.Urls.Any(u => u.Import)) s.Imports.AddRange(With(new[] { s }));

        var modules = new HashSet<CodeFile>();
        var next = _importsOf;
        FindNextPages();
        foreach (var f in _files)
        {
            if (!LoadsFiles(f.Rules) || f.Page is { IsAngular: true }) continue;
            if (f.ImportSpans.Count > 0 || Enumerable.Range(0, f.T.Length).Any(i => f.T[i].Is("export") && (i == 0 || f.T[i].NewLine || f.T[i - 1].Kind == TokKind.End))) modules.Add(f);
            var sheets = new List<Sheet>();
            var files = new List<CodeFile>();
            foreach (var import in f.Imports.Values.Concat(f.Opened))
            {
                if (import.Path == null) continue;
                if (FindUrl(f.Folder, import.Path, exact: true) is { } path && _sheetAt.TryGetValue(path, out var sheet))
                {
                    // The classes of card.module.css have other names in the page.
                    if (!path.Contains(".module.", StringComparison.OrdinalIgnoreCase)) sheets.Add(sheet);
                }
                else files.AddRange(FindFiles(f, import.Path));
            }
            if (sheets.Count > 0) _sheetsOf[f] = With(sheets);
            next[f] = files;
        }
        _bundled = _sheetsOf.Values.SelectMany(s => s).Distinct().ToList();

        var classic = new Dictionary<Page, List<CodeFile>>();
        foreach (var p in _pages)
        {
            var own = new List<Sheet>();
            var scripts = new List<CodeFile>();
            var plain = classic[p] = new List<CodeFile>();
            void Take(CodeFile f)
            {
                if (scripts.Contains(f)) return;
                scripts.Add(f);
                if (_sheetsOf.TryGetValue(f, out var sheets)) own.AddRange(sheets);
                foreach (var n in next.GetValueOrDefault(f) ?? new List<CodeFile>()) Take(n);
            }
            foreach (var e in p.Markup.Elements)
            {
                var tag = e.Tag.ToLowerInvariant();
                if (tag is not ("link" or "script")) continue;
                foreach (var a in e.Attributes)
                {
                    if (a.Name.ToLowerInvariant() is not ("href" or "src")) continue;
                    if (UrlIn(a) is not { } url || FindUrl(p.File.Folder, url) is not { } path) continue;
                    if (_sheetAt.TryGetValue(path, out var sheet)) own.Add(sheet);
                    else if (_codeAt.TryGetValue(path, out var code) && LoadsFiles(code.Rules))
                    {
                        Take(code);
                        if (e["type"]?.Value.Trim().Equals("module", StringComparison.OrdinalIgnoreCase) != true && !modules.Contains(code)) plain.Add(code);
                    }
                }
            }
            // OrderCard.razor.css, card.component.css: styles of this one alone.
            foreach (var beside in new[] { p.Path + ".css", p.File.Stem.EndsWith(".component", StringComparison.Ordinal) ? p.File.Stem + ".css" : "" })
                if (_sheetAt.TryGetValue(beside.Replace('\\', '/'), out var its)) own.Add(its);
            foreach (var at in p.StylesAt) if (_sheetAt.TryGetValue(at, out var said) && !own.Contains(said)) own.Add(said);
            if (p.IsVue) { scripts.Add(p.Script!); own.AddRange(SheetsReaching(p.Script!)); }
            else if (p.Script != null) { Take(p.Script); if (!p.Markup.Elements.Any(e => e.Tag.Equals("script", StringComparison.OrdinalIgnoreCase) && e["type"]?.Value.Trim() == "module") || !modules.Contains(p.Script)) plain.Add(p.Script); }
            if (p.Style != null) own.Add(p.Style);
            p.Sheets.AddRange(With(own));
            p.Scripts.AddRange(scripts);
        }
        foreach (var p in _inline) p.AllSheets = With(p.StylesAt.Where(_sheetAt.ContainsKey).Select(at => _sheetAt[at]));
        FindFrames();
        foreach (var p in _pages)
        {
            var around = new List<Page>();
            void Take(Page q) { if (around.Contains(q)) return; around.Add(q); foreach (var f in q.Frames) Take(f); }
            Take(p);
            p.AllSheets = around.SelectMany(q => q.Sheets).Distinct().ToList();
            p.AllScripts = around.SelectMany(q => q.Scripts).Distinct().ToList();
            foreach (var f in p.AllScripts) (_pagesWith.TryGetValue(f, out var list) ? list : _pagesWith[f] = new List<Page>()).Add(p);
            classic[p] = around.SelectMany(q => classic[q]).Distinct().ToList();
        }
        _loaded = _pages.SelectMany(p => p.Sheets).Concat(_bundled).Distinct().ToList();

        // Scripts without imports share one space of names in the page.
        var together = new Dictionary<CodeFile, List<CodeFile>>();
        foreach (var p in _pages)
        foreach (var f in classic[p])
        {
            FindGlobals(f);
            var list = together.TryGetValue(f, out var known) ? known : together[f] = new List<CodeFile>();
            foreach (var g in classic[p]) if (g != f && !list.Contains(g)) list.Add(g);
        }
        // A module sees them too, but gives nothing out by itself.
        foreach (var p in _pages)
        foreach (var f in p.AllScripts)
        {
            if (classic[p].Count == 0 || classic[p].Contains(f)) continue;
            var list = together.TryGetValue(f, out var known) ? known : together[f] = new List<CodeFile>();
            foreach (var g in classic[p]) if (!list.Contains(g)) list.Add(g);
        }
        foreach (var (f, others) in together)
            foreach (var g in others.OrderByDescending(g => g.Page != null && g.Page == f.Page).Where(g => g.Page == null || f.Page != null))
                f.Opened.Add(new Import { Beside = true, Resolved = new Found { Value = new Ty { Module = new[] { g } }, Why = "imported" } });
    }

    /// <summary>window.save = function () { … } declares save.</summary>
    private void FindGlobals(CodeFile f)
    {
        var t = f.T;
        for (var i = 0; i + 4 < t.Length; i++)
        {
            if (!t[i].Is("window") || !t[i + 1].Is(".") || t[i + 2].Kind != TokKind.Word || !t[i + 3].Is("=") || !(i == 0 || t[i].NewLine || t[i - 1].Kind == TokKind.End) || f.Top.ContainsKey(t[i + 2].Text)) continue;
            var calls = f.Rules.Functions.Contains(t[i + 4].Text) || t[i + 4].Is("async") || t[i + 4].Is("(") && t[i + 4].Match > 0 && t[i + 4].Match + 1 < t.Length && t[t[i + 4].Match + 1].Is("=>");
            AddSmall(f, f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)], t[i + 2].Text, null, calls ? Role.Callable : Role.Value, i + 2, calls ? "function" : "variable");
        }
    }

    /// <summary>The layouts around views, and the page a Blazor app runs in.</summary>
    private void FindFrames()
    {
        var hosts = _pages.Where(p => p.Markup.IsPage && p.Markup.Elements.Any(e => e.Tag is "HeadOutlet" or "component" || e.Tag.Equals("script", StringComparison.OrdinalIgnoreCase) && e["src"]?.Value.Contains("_framework/", StringComparison.Ordinal) == true)).ToList();
        foreach (var p in _pages)
        {
            if (p.Code == null) continue;
            if (p.IsComponent)
            {
                if (p.Markup.IsPage || hosts.Count == 0) continue;
                var near = hosts.Max(h => Shared(h.Path, p.Path));
                p.Frames.AddRange(hosts.Where(h => Shared(h.Path, p.Path) == near));
                continue;
            }
            var (said, name) = LayoutOf(p);
            if (said) { if (name != null && FindView(p.File.Folder, name, null) is { } layout && layout.To != p) p.Frames.Add(layout.To); continue; }
            if (p.Markup.IsPage || Path.GetFileName(p.Path) is "_ViewStart.cshtml" or "_ViewImports.cshtml") continue;
            if (StartOf(p) is { } start && LayoutOf(start).Name is { } given && FindView(start.File.Folder, given, null) is { } frame) p.Frames.Add(frame.To);
        }
    }

    /// <summary>The nearest _ViewStart.cshtml that says which layout views get.</summary>
    private Page? StartOf(Page p)
    {
        for (var at = p.File.Folder; ; at = at.LastIndexOf('/') is > 0 and var slash ? at[..slash] : "")
        {
            if (PageAt(at.Length == 0 ? "_ViewStart.cshtml" : at + "/_ViewStart.cshtml") is { } start && LayoutOf(start).Said) return start;
            if (at.Length == 0) return null;
        }
    }

    /// <summary>Layout = "_Layout"; or = null.</summary>
    private static (bool Said, string? Name) LayoutOf(Page p)
    {
        var t = p.Code!.T;
        for (var i = 0; i + 2 < t.Length; i++)
            if (t[i].Is("Layout") && t[i + 1].Is("=") && (i == 0 || !t[i - 1].Is("."))) return (true, t[i + 2].Kind == TokKind.String ? Unquote(t[i + 2].Text) : null);
        return (false, null);
    }

    // ---- addresses ------------------------------------------------------------------------------------------------

    [GeneratedRegex("@Assets\\[\"([^\"]+)\"\\]|@Url\\.Content\\(\"([^\"]+)\"\\)|url_for\\(\\s*['\"]static['\"]\\s*,\\s*filename\\s*=\\s*['\"]([^'\"]+)|\\{%\\s*static\\s+['\"]([^'\"]+)")]
    private static partial Regex WrittenUrl();

    /// <summary>The address an attribute holds, or null when it is only known at run time.</summary>
    private static string? UrlIn(MarkupAttribute a)
    {
        var m = WrittenUrl().Match(a.Value);
        if (m.Success) return m.Groups.Cast<Group>().Skip(1).First(g => g.Success).Value is var url && (m.Groups[3].Success || m.Groups[4].Success) ? "/" + url : m.Groups[1].Success ? "/" + url.TrimStart('/') : url;
        return a.HasCode || a.Value.Contains("{{", StringComparison.Ordinal) || a.Value.Contains("{%", StringComparison.Ordinal) || a.Value.Contains("<%", StringComparison.Ordinal) || a.Value.Contains("<?", StringComparison.Ordinal) ? null : a.Value;
    }

    private static readonly string[] Roots = { "", "wwwroot/", "public/", "static/", "src/", "app/", "www/" };

    /// <summary>The project's file at an address, or null. "/css/site.css" and "~/css/site.css" count from the site's root, wherever that is.</summary>
    /// <param name="exact">Only relative to the folder: what an import in a script says.</param>
    private string? FindUrl(string folder, string url, bool exact = false)
    {
        url = url.Trim();
        var cut = url.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) url = url[..cut];
        if (url.Length == 0 || url.StartsWith("//", StringComparison.Ordinal) || url.IndexOf(':') is >= 0 || url.Length > 300 || url.IndexOfAny(new[] { '\n', '*', '<', '>', '|' }) >= 0) return null;
        if (url.Contains('%')) url = Uri.UnescapeDataString(url);
        var rooted = url[0] == '/' || url.StartsWith("~/", StringComparison.Ordinal) || url.StartsWith("@/", StringComparison.Ordinal);
        if (!rooted)
        {
            if (exact && url[0] != '.') return null; // a package
            if (There(Normalise(folder.Length > 0 ? folder + "/" + url : url)) is { } beside) return beside;
            if (exact || url[0] == '.' && !url.StartsWith("./", StringComparison.Ordinal)) return null;
        }
        url = Normalise(url.TrimStart('~', '@'));
        if (url.Length == 0) return null;
        var content = url.IndexOf("_content/", StringComparison.Ordinal);
        if (content >= 0)
        {
            // _content/Shop.Parts/parts.js is the wwwroot of the project Shop.Parts.
            var rest = url[(content + 9)..];
            var slash = rest.IndexOf('/');
            if (slash < 0) return null;
            var (library, file) = (rest[..slash], rest[(slash + 1)..]);
            return _named.GetValueOrDefault(file[(file.LastIndexOf('/') + 1)..])?.FirstOrDefault(k => k.EndsWith(library + "/wwwroot/" + file, StringComparison.OrdinalIgnoreCase) || k.EndsWith(library + "/" + file, StringComparison.OrdinalIgnoreCase));
        }
        for (var at = folder; ; at = at.LastIndexOf('/') is > 0 and var up ? at[..up] : "")
        {
            foreach (var root in Roots) if (There((at.Length > 0 ? at + "/" : "") + root + url) is { } hit) return hit;
            if (at.Length == 0) return null;
        }

        string? There(string path)
        {
            if (_paths.TryGetValue(path, out var file)) return file.Path.Replace('\\', '/');
            var name = path[(path.LastIndexOf('/') + 1)..];
            if (!name.Contains('.')) return null;
            if (path.Contains(".min.", StringComparison.OrdinalIgnoreCase) && There(path.Replace(".min.", ".", StringComparison.OrdinalIgnoreCase)) is { } plain) return plain;
            // What it is compiled from.
            foreach (var (made, from) in new[] { (".js", ".ts"), (".js", ".tsx"), (".js", ".jsx"), (".css", ".scss"), (".css", ".less"), (".css", ".sass") })
                if (path.EndsWith(made, StringComparison.OrdinalIgnoreCase) && _paths.TryGetValue(path[..^made.Length] + from, out var source)) return source.Path.Replace('\\', '/');
            return null;
        }
    }

    /// <summary>A view by the name code gives it: "_Card", "~/Views/Shared/_Card.cshtml".</summary>
    /// <param name="folder">Of the file that names it.</param>
    private (Page To, bool Sure)? FindView(string folder, string name, string? controller)
    {
        name = name.Replace('\\', '/');
        var file = name.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) ? name : name + ".cshtml";
        if (file[0] is '/' or '~')
        {
            file = file.TrimStart('~', '/');
            for (var at = folder; ; at = at.LastIndexOf('/') is > 0 and var up ? at[..up] : "")
            {
                foreach (var root in new[] { "", "Pages/", "Views/" }) if (PageAt((at.Length > 0 ? at + "/" : "") + root + file) is { } hit) return (hit, true);
                if (at.Length == 0) return null;
            }
        }
        if (controller == null && PageAt(Normalise(folder + "/" + file)) is { } beside) return (beside, true);
        for (var at = folder; ; at = at.LastIndexOf('/') is > 0 and var up ? at[..up] : "")
        {
            var start = at.Length > 0 ? at + "/" : "";
            foreach (var place in controller != null ? new[] { "Views/" + controller + "/", "Views/Shared/" } : new[] { "", "Shared/", "Views/Shared/", "Pages/Shared/" })
                if (PageAt(start + place + file) is { } hit) return (hit, true);
            if (at.Length == 0) break;
        }
        // Views can be kept elsewhere: Features/Orders/Index.cshtml.
        var end = "/" + (controller != null ? controller + "/" : "") + file;
        var like = _pages.Where(p => p.Path.EndsWith(end, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return like.Count == 1 ? (like[0], false) : null;
    }
}

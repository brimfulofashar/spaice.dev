using System.Text.RegularExpressions;
using VersionControl.Syntax;
using VersionControl.Syntax.Markup;

namespace VersionControl.Resolve;

/// <summary>
/// Links between files of different languages: a page and the scripts, style sheets and pages it names; classes and ids
/// and the rules and elements they stand for; controllers and their views. A link is sure when the page loads the file
/// that declares the name.
/// </summary>
internal sealed partial class Project
{
    private readonly Dictionary<string, Symbol> _fileSymbols = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(Page, string), Symbol> _elements = new();
    private readonly Dictionary<(ParsedUnit, string), Symbol> _variables = new();
    private readonly HashSet<(ParsedUnit, Symbol, string?, int)> _linked = new();
    private readonly Dictionary<ParsedUnit, Symbol> _ruleOf = new();

    /// <summary>Rules become symbols last: nothing that learns types has to go over them.</summary>
    private void DeclareStyles()
    {
        foreach (var sheet in _sheets.Concat(_pages.Where(p => p.Style != null).Select(p => p.Style!)))
        {
            void Declare(ParsedUnit parent)
            {
                foreach (var u in parent.Children)
                {
                    if (u.Language != null && u.Language != sheet.File.Rules.Language) continue;
                    var s = new Symbol { Name = u.Name, Kind = u.Kind, Role = Role.Value, Unit = u, IsUnit = true, Code = sheet.File, Line = u.StartLine };
                    s.Units.Add(u);
                    _ruleOf[u] = s;
                    Symbols.Add(s);
                    Declare(u);
                }
            }
            Declare(sheet.File.Parsed.Root);
        }
    }

    /// <summary>The symbol of a whole file.</summary>
    internal Symbol FileSymbol(string path)
    {
        if (_fileSymbols.TryGetValue(path, out var known)) return known;
        if (PageAt(path) is { Symbol: { } own }) return _fileSymbols[path] = own;
        var parsed = _paths[path];
        var code = PageAt(path)?.File ?? _sheetAt.GetValueOrDefault(path)?.File ?? _codeAt.GetValueOrDefault(path)
            ?? new CodeFile { Path = parsed.Path, Parsed = parsed, Rules = (_pages.Count > 0 ? _pages[0].File : _sheets.Count > 0 ? _sheets[0].File : _files[0]).Rules };
        var s = new Symbol { Name = path[(path.LastIndexOf('/') + 1)..], Kind = "file", Role = Role.Value, Unit = parsed.Root, IsUnit = true, Code = code };
        s.Units.Add(parsed.Root);
        if (_sheetAt.TryGetValue(path, out var sheet))
        {
            var named = sheet.Rules.Values.SelectMany(r => r.Select(x => x.Unit)).Concat(sheet.Animations.Values.SelectMany(u => u)).ToHashSet();
            s.Common = parsed.Root.SelfAndDescendants().Skip(1).Where(u => u.Kind != "block" && !named.Contains(u)).ToList();
        }
        Symbols.Add(s);
        return _fileSymbols[path] = s;
    }

    private void Link(CodeFile f, int line, Symbol to, bool sure, string why, string? says = null)
    {
        var from = f.UnitAt[Math.Clamp(line, 0, f.UnitAt.Length - 1)];
        if (to.Unit == from || to.Units.Contains(from) || to.IsFile && to.File == f.Path || !_linked.Add((from, to, says, line))) return;
        Uses.Add(new CodeLink { From = from, FromFile = f.Path, To = to, Line = line, Sure = sure, Why = why, Says = says });
    }

    private bool LinkFile(CodeFile f, int line, string? path, string why)
    {
        if (path == null || !_paths.ContainsKey(path)) return false;
        Link(f, line, FileSymbol(path), true, why);
        return true;
    }

    private void LinkFiles(IReadOnlySet<string>? only)
    {
        if (!HasWeb) return;
        bool Wanted(CodeFile f) => only == null || only.Contains(f.Path);
        foreach (var s in _sheets) if (Wanted(s.File)) Find(Phase.Sheet, s.File, 0, () => LinkSheet(s, null));
        foreach (var p in _pages)
        {
            if (!Wanted(p.File)) continue;
            if (p.Style != null) Find(Phase.PageStyle, p.File, 0, () => LinkSheet(p.Style, p));
            Find(Phase.Page, p.File, 0, () => LinkPage(p));
        }
        var nth = new Dictionary<string, int>();
        foreach (var p in _inline) { var n = nth[p.File.Path] = nth.GetValueOrDefault(p.File.Path) + 1; if (Wanted(p.File)) Find(Phase.Inline, p.File, n, () => LinkPage(p)); }
        var code = _pages.Select(p => p.Code?.Rules.Family).FirstOrDefault(x => x != null);
        foreach (var f in _files)
        {
            if (!Wanted(f)) continue;
            if (f.Page is { IsAngular: true }) { Find(Phase.Tags, f, Nth(f), () => LinkAngular(f)); continue; }
            if (LoadsFiles(f.Rules))
            {
                Find(Phase.Script, f, Nth(f), () => LinkScript(f));
                Find(Phase.Tags, f, Nth(f), () => { LinkTags(f); LinkLayout(f); });
            }
            else if (f.Rules.Family == code) Find(Phase.Views, f, Nth(f), () => LinkCode(f));
        }
    }

    // ---- style sheets ----------------------------------------------------------------------------------------------

    private void LinkSheet(Sheet s, Page? page)
    {
        foreach (var (url, line, import) in s.Urls) LinkFile(s.File, line, FindUrl(s.File.Folder, url), import ? "imports it" : "names the file");
        var near = page != null ? page.AllSheets : Beside(s).Union(s.Imports).ToList();
        foreach (var (name, line) in s.UsesVariables) LinkVariable(s.File, line, name, near);
        foreach (var (name, line) in s.UsesAnimations)
        {
            var from = new[] { s }.Concat(near).FirstOrDefault(x => x.Animations.ContainsKey(name));
            var sure = from != null;
            if (from == null && _loaded.Concat(_sheets).Distinct().Where(x => x.Animations.ContainsKey(name)).Take(2).ToList() is [var one]) from = one;
            if (from != null) foreach (var u in from.Animations[name]) if (_ruleOf.TryGetValue(u, out var rule)) Link(s.File, line, rule, sure, "declares the animation", "animation " + name);
        }
    }

    private Dictionary<Sheet, List<Sheet>>? _beside;

    /// <summary>The sheets that come with this one in some page or script.</summary>
    private List<Sheet> Beside(Sheet s)
    {
        if (_beside == null)
        {
            _beside = new();
            foreach (var set in _pages.Select(p => p.AllSheets).Where(x => x.Count > 1).Distinct(new SameSheets()).Append(_bundled))
                foreach (var x in set)
                {
                    var list = _beside.TryGetValue(x, out var known) ? known : _beside[x] = new List<Sheet>();
                    foreach (var y in set) if (!list.Contains(y)) list.Add(y);
                }
        }
        return _beside.TryGetValue(s, out var all) ? all : new List<Sheet> { s };
    }

    private sealed class SameSheets : IEqualityComparer<List<Sheet>>
    {
        public bool Equals(List<Sheet>? a, List<Sheet>? b) => a!.SequenceEqual(b!);
        public int GetHashCode(List<Sheet> x) => x.Count == 0 ? 0 : HashCode.Combine(x.Count, x[0], x[^1]);
    }

    private void LinkVariable(CodeFile f, int line, string name, List<Sheet> near)
    {
        var from = near.Where(x => x.Variables.ContainsKey(name)).ToList();
        var sure = from.Count > 0;
        if (!sure) from = _loaded.Concat(_sheets).Distinct().Where(x => x.Variables.ContainsKey(name)).ToList();
        if (!sure && from.Count > 1) return;
        foreach (var sheet in from)
        foreach (var (unit, at) in sheet.Variables[name].Take(6))
        {
            if (!_variables.TryGetValue((unit, name), out var s))
            {
                _variables[(unit, name)] = s = new Symbol { Name = name, Kind = "variable", Role = Role.Value, Unit = unit, Code = sheet.File, Line = at };
                s.Units.Add(unit);
                Symbols.Add(s);
            }
            Link(f, line, s, sure, sure ? "gives it a value" : "the only one with this name", "variable " + name);
        }
    }

    /// <summary>The rules for a class or an id.</summary>
    /// <param name="name">".card" or "#menu"</param>
    /// <param name="has">All classes of the element, when they are known.</param>
    private void LinkRules(CodeFile f, int line, string name, List<Sheet> near, bool known, HashSet<string>? has = null)
    {
        var from = near.Where(s => s.Rules.ContainsKey(name)).ToList();
        var sure = from.Count > 0;
        if (!sure)
        {
            // A part of a page does not say which style sheets there will be.
            if (known) return;
            from = _loaded.Where(s => s.File.Page == null && s.Rules.ContainsKey(name)).ToList();
            if (from.Count == 0) from = _sheets.Where(s => s.Rules.ContainsKey(name)).ToList();
            if (from.Count != 1) return;
        }
        var says = (name[0] == '.' ? "class " : "id ") + name[1..];
        foreach (var sheet in from)
        {
            var rules = sheet.Rules[name];
            var subject = rules.Where(r => r.Subject).ToList();
            foreach (var r in (subject.Count > 0 ? subject.Where(r => r.Fits(has)) : rules).OrderByDescending(r => r.Exact).Take(12))
                if (_ruleOf.TryGetValue(r.Unit, out var rule)) Link(f, line, rule, sure, sure ? "gives it a style" : "the only style sheet with this name", says);
                else if (r.Unit.Parent == null && sheet.File.Page == null) Link(f, line, FileSymbol(sheet.File.Path.Replace('\\', '/')), sure, "gives it a style", says); // many rules in one line
        }
    }

    // ---- pages -------------------------------------------------------------------------------------------------------

    [GeneratedRegex("var\\(\\s*(--[\\w-]+)")]
    private static partial Regex VariableIn();

    private void LinkPage(Page p)
    {
        var f = p.File;
        var folder = f.Folder;
        var known = p.Markup.IsPage || p.Frames.Count > 0 || p.Sheets.Any(s => s != p.Style);
        foreach (var shared in ImportsFor(p)) Link(f, 0, shared.Symbol!, true, "its directives apply here");
        if (!p.IsComponent && p.Code != null && p.Frames.Count > 0)
        {
            if (LayoutOf(p).Said) Link(f, LayoutLine(p), p.Frames[0].Symbol!, true, "its layout");
            else if (!System.IO.Path.GetFileName(p.Path).StartsWith('_') && StartOf(p) is { } start) Link(f, 0, start.Symbol!, true, "gives it a layout");
        }
        foreach (var beside in p.Sheets.Where(s => s.File.Page == null && s.File.Path.StartsWith(p.Path, StringComparison.OrdinalIgnoreCase))) LinkFile(f, 0, beside.File.Path.Replace('\\', '/'), "its own styles");
        foreach (var e in p.Markup.Elements.Concat(p.More))
        {
            var tag = e.Tag.ToLowerInvariant();
            foreach (var a in e.Attributes)
            {
                var name = a.Name.ToLowerInvariant();
                var line = p.Markup.LineOf(a.Start);
                if (a.Value.Length == 0) continue;
                switch (name)
                {
                    case "href" or "src" or "poster" or "data-src" or "xlink:href" or "action" or "data" when !(tag == "link" && e["rel"]?.Value.Trim().ToLowerInvariant() is "canonical" or "alternate" or "preconnect" or "dns-prefetch"):
                        if (UrlIn(a) is not { } url) { LinkRoute(f, line, a); break; }
                        if (LinkFile(f, line, FindUrl(folder, url), tag switch { "script" or "link" => "loads it", "a" => "links to it", _ => "names the file" })) break;
                        LinkRoute(f, line, a);
                        break;
                    case "srcset" when !a.HasCode:
                        foreach (var part in a.Value.Split(',')) if (part.Trim().Split(' ')[0] is { Length: > 0 } one) LinkFile(f, line, FindUrl(folder, one), "names the file");
                        break;
                    case "id" when !a.HasCode: LinkRules(f, line, "#" + a.Value.Trim(), p.AllSheets, known); break;
                    case "style": foreach (Match m in VariableIn().Matches(a.Value)) LinkVariable(f, p.Markup.LineOf(a.Start + m.Index), m.Groups[1].Value, p.AllSheets); break;
                    default:
                        if (!name.EndsWith("class", StringComparison.Ordinal) || name[0] == '@') break;
                        var words = Page.Words(a).ToList();
                        var has = name == "class" && !(p.IsComponent && char.IsUpper(e.Tag[0])) ? words.Select(w => "." + w.Word).ToHashSet(StringComparer.Ordinal) : null;
                        foreach (var (word, at) in words) LinkRules(f, p.Markup.LineOf(at), "." + word, p.AllSheets, known, has);
                        break;
                }
            }
            if (p.Code != null && !p.IsComponent) LinkHelpers(p, e, tag);
        }
    }

    private static int LayoutLine(Page p)
    {
        var t = p.Code!.T;
        for (var i = 0; i + 1 < t.Length; i++) if (t[i].Is("Layout") && t[i + 1].Is("=")) return t[i].Line;
        return 0;
    }

    /// <summary>The classes and ids in a selector: "#menu .item > a".</summary>
    [GeneratedRegex("(?<![\\w\\]\\)-])?[.#](-?[A-Za-z_][\\w-]*)")]
    private static partial Regex NameInSelector();

    [GeneratedRegex("\\[[^\\]]*\\]|\\([^)]*\\)")]
    private static partial Regex Brackets();

    /// <summary>The element with an id or class, in the pages that run this code.</summary>
    private void LinkElement(CodeFile f, int line, string name)
    {
        var pages = _pagesWith.GetValueOrDefault(f);
        var here = f.Page != null && f.Page.Hooks.ContainsKey(name) ? new List<Page> { f.Page } : (pages ?? _pages).Where(p => p.Hooks.ContainsKey(name)).Take(4).ToList();
        if (here.Count is 0 or > 3) return;
        var sure = pages != null && here.Count == 1;
        foreach (var p in here)
        {
            // A class on many elements is no particular one of them.
            if (!_elements.TryGetValue((p, name), out var s))
            {
                _elements[(p, name)] = s = new Symbol { Name = name, Kind = "element", Role = Role.Value, Unit = p.File.Parsed.Root, Code = p.File, Line = p.Hooks[name].Line };
                s.Units.Add(p.File.Parsed.Root);
                Symbols.Add(s);
            }
            Link(f, line, s, sure, sure ? "an element of the page" : "an element with this name", (name[0] == '#' ? "id " : "elements with class ") + name[1..]);
        }
    }

    // ---- scripts -----------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> ById = new() { "getElementById" };
    private static readonly HashSet<string> BySelector = new() { "querySelector", "querySelectorAll", "closest", "matches", "$", "jQuery", "$$" };
    private static readonly HashSet<string> OnClasses = new() { "addClass", "removeClass", "toggleClass", "hasClass" };
    private static readonly HashSet<string> Loads = new() { "import", "require", "Worker", "SharedWorker", "importScripts", "register", "fetch", "URL", "getJSON" };

    /// <summary>import store from './store', where the file exports a value without a name: it depends on the file.</summary>
    private void LinkUnnamed(CodeFile f, int line, string path)
    {
        foreach (var import in f.Imports.Values)
            if (import.Path == path && (import.Default || import.Whole) && Resolve(f, import) is { Outside: false, Symbols.Count: 0, Value.Module: [var file] }) { LinkFile(f, line, file.Path.Replace('\\', '/'), "imports it"); return; }
    }

    private void LinkScript(CodeFile f)
    {
        var t = f.T;
        var sheets = new List<Sheet>(_sheetsOf.GetValueOrDefault(f) ?? new List<Sheet>());
        foreach (var p in _pagesWith.GetValueOrDefault(f)?.Take(50) ?? Enumerable.Empty<Page>()) foreach (var s in p.AllSheets) if (!sheets.Contains(s)) sheets.Add(s);
        var known = _pagesWith.ContainsKey(f);
        foreach (var s in SheetsReaching(f)) if (!sheets.Contains(s)) sheets.Add(s);
        if (!known) foreach (var s in _bundled) if (!sheets.Contains(s) && _bundled.Count == 1) sheets.Add(s);
        var imported = ModulesOfStyles(f);
        for (var i = 0; i < t.Length; i++)
        {
            if (imported.Count > 0 && t[i].Kind == TokKind.Word && imported.TryGetValue(t[i].Text, out var module) && i + 2 < t.Length && t[i + 1].Text is "." or "[" && t[i + 2].Kind is TokKind.Word or TokKind.String)
                LinkRules(f, t[i].Line, "." + (t[i + 2].Kind == TokKind.String ? Unquote(t[i + 2].Text) : t[i + 2].Text), new List<Sheet> { module }, true);
            if (t[i].Kind != TokKind.String || t[i].Text.Length < 3 || LinkAddress(f, i) || t[i].Text.Contains("${", StringComparison.Ordinal)) continue;
            var said = Unquote(t[i].Text);
            if (said.Length is 0 or > 300) continue;
            var line = t[i].Line;
            var before = i > 0 ? t[i - 1] : default;
            if (said.StartsWith("--", StringComparison.Ordinal)) { LinkVariable(f, line, said, sheets); continue; }
            // import './site.css', and import x from './logo.svg'
            if (before.Kind == TokKind.Word && before.Text is "import" or "from") { if (FindUrl(f.Folder, said, exact: true) is { } file && !IsCode(f, file)) LinkFile(f, line, file, "imports it"); else LinkUnnamed(f, line, said); continue; }
            if (before.Text is "=" or ":" && i > 1 && t[i - 2].Text is "className" or "class")
            {
                foreach (var (word, _) in Page.Split(said, 0, said.Length)) LinkRules(f, line, "." + word, sheets, known);
                continue;
            }
            if (before.Text is ":" && i > 1 && t[i - 2].Text is "templateUrl" or "styleUrl") { LinkFile(f, line, FindUrl(f.Folder, said), "names the file"); continue; }
            // The call it is an argument of.
            var open = i - 1;
            while (open >= 0 && t[open].Kind != TokKind.Open && open > i - 12) open = t[open].Kind == TokKind.Close && t[open].Match >= 0 ? t[open].Match - 1 : open - 1;
            if (open < 1 || t[open].Kind != TokKind.Open) continue;
            if (t[open].Is("["))
            {
                if (open > 1 && t[open - 1].Is(":") && t[open - 2].Is("styleUrls")) LinkFile(f, line, FindUrl(f.Folder, said), "names the file");
                continue;
            }
            if (!t[open].Is("(")) continue;
            var called = t[open - 1].Text;
            var first = open == i - 1;
            if (first && ById.Contains(called)) LinkElement(f, line, "#" + said);
            else if (first && BySelector.Contains(called) && !said.StartsWith('<')) foreach (Match m in NameInSelector().Matches(Brackets().Replace(said, " "))) LinkElement(f, line, m.Value);
            else if (first && called == "getElementsByClassName") foreach (var (word, _) in Page.Split(said, 0, said.Length)) LinkElement(f, line, "." + word);
            else if (OnClasses.Contains(called) || called is "add" or "remove" or "toggle" or "contains" or "replace" && open > 2 && t[open - 2].Is(".") && t[open - 3].Is("classList"))
                foreach (var (word, _) in Page.Split(said, 0, said.Length)) LinkRules(f, line, "." + word, sheets, known);
            else if (first && Loads.Contains(called) && FindUrl(f.Folder, said, exact: called is "import" or "require") is { } path && !(called is "import" or "require" && IsCode(f, path))) LinkFile(f, line, path, "names the file");
        }
    }

    /// <summary>A file of the same family: its names are linked one by one.</summary>
    private bool IsCode(CodeFile f, string path) => _codeAt.TryGetValue(path, out var g) && g.Rules.Family == f.Rules.Family;

    /// <summary>import styles from './card.module.css': styles.card is its class card.</summary>
    private Dictionary<string, Sheet> ModulesOfStyles(CodeFile f)
    {
        var all = new Dictionary<string, Sheet>(StringComparer.Ordinal);
        if (_sheets.Count > 0)
            foreach (var (name, import) in f.Imports)
                if (import.Path != null && FindUrl(f.Folder, import.Path, exact: true) is { } path && _sheetAt.TryGetValue(path, out var sheet)) all[name] = sheet;
        return all;
    }

    // ---- C# and views -------------------------------------------------------------------------------------------------

    private static readonly HashSet<string> Views = new() { "View", "PartialView" };
    private static readonly HashSet<string> Partials = new() { "Partial", "PartialAsync", "RenderPartial", "RenderPartialAsync" };
    private static readonly HashSet<string> Actions = new() { "RedirectToAction", "RedirectToActionPermanent", "Action", "ActionLink", "BeginForm", "CreatedAtAction" };
    private static readonly HashSet<string> RazorPages = new() { "RedirectToPage", "RedirectToPagePermanent", "Page", "PageLink" };

    private void LinkCode(CodeFile f)
    {
        var t = f.T;
        for (var i = 0; i + 1 < t.Length; i++)
        {
            if (t[i].Kind == TokKind.String && f.Page != null && t[i].Text.StartsWith("\"~/", StringComparison.Ordinal)) { LinkFile(f, t[i].Line, FindUrl(f.Folder, Unquote(t[i].Text)), "names the file"); continue; }
            if (t[i].Kind != TokKind.Word) continue;
            var open = i + 1;
            if (t[open].Is("<") && AngleEnd(t, open, Math.Min(t.Length, open + 30)) is > 0 and var past) open = past + 1; // InvokeAsync<string>(
            if (open >= t.Length || !t[open].Is("(") || t[open].Match < 0) continue;
            var word = t[i].Text;
            var args = SplitCommas(t, open + 1, t[open].Match);
            string? Said(int k) => k < args.Count && args[k].End - args[k].Start == 1 && t[args[k].Start].Kind == TokKind.String && !t[args[k].Start].Text.StartsWith('$') ? Unquote(t[args[k].Start].Text) : null;
            var line = t[i].Line;
            if (Views.Contains(word) && f.Page == null) LinkView(f, i, args.Count == 0 ? null : Said(0), args.Count == 0 || Said(0) == null);
            else if (Partials.Contains(word) && Said(0) is { Length: > 0 } partial) { if (FindView(f.Folder, partial, null) is { } view) Link(f, line, view.To.Symbol!, view.Sure, "shows it"); }
            else if (Actions.Contains(word)) LinkAction(f, line, word == "ActionLink" ? Said(1) : Said(0), word == "ActionLink" ? Said(2) : Said(1));
            else if (RazorPages.Contains(word) && Said(0) is { Length: > 0 } page) LinkRazorPage(f, line, page);
            else if (word is "InvokeAsync" or "ViewComponent" && Said(0) is { Length: > 0 } part && (word == "ViewComponent" || i > 1 && t[i - 2].Is("Component"))) LinkViewComponent(f, line, part);
            else if (word is "InvokeAsync" or "InvokeVoidAsync" or "Invoke" or "InvokeVoid" && Said(0) is { Length: > 0 } function) LinkInterop(f, line, function, Said(1));
            else if (word == "NavigateTo" && args.Count > 0 && t[args[0].Start].Kind == TokKind.String) LinkRoute(f, line, Hole().Replace(Unquote(t[args[0].Start].Text), "\0"));
        }
    }

    [GeneratedRegex("\\{[^{}]*\\}|@\\([^()]*\\)|@[\\w.]+")]
    private static partial Regex Hole();

    /// <summary>return View(order); in OrdersController.Pay shows Views/Orders/Pay.cshtml.</summary>
    private void LinkView(CodeFile f, int at, string? name, bool byAction)
    {
        var line = f.T[at].Line;
        var unit = f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)];
        if (!f.SymbolOf.TryGetValue(unit, out var action) || action.Role != Role.Callable || action.Owner is not { } type) return;
        if (at > 0 && f.T[at - 1].Is(".") && !f.T[at - 2].Is("this")) return;
        if (type.Name.EndsWith("ViewComponent", StringComparison.Ordinal))
        {
            if (FindView(f.Folder, "Components/" + type.Name[..^13] + "/" + (name ?? "Default"), "Shared") is { } shown) Link(f, line, shown.To.Symbol!, shown.Sure, "shows it");
            return;
        }
        if (!type.Name.EndsWith("Controller", StringComparison.Ordinal) && !type.OutsideBase) return;
        var controller = type.Name.EndsWith("Controller", StringComparison.Ordinal) ? type.Name[..^10] : type.Name;
        name ??= action.Name;
        var found = FindView(f.Folder, name, controller);
        if (found == null && byAction && name.EndsWith("Async", StringComparison.Ordinal)) found = FindView(f.Folder, name[..^5], controller);
        if (found is { } view) Link(f, line, view.To.Symbol!, view.Sure, "shows it");
    }

    /// <summary>The controller and action that asp-controller="Orders" asp-action="Pay" names; without a controller, that of the view itself.</summary>
    private void LinkAction(CodeFile f, int line, string? action, string? controller)
    {
        if (action == null && controller == null) return;
        var family = _families[f.Rules.Family];
        Symbol? type = null;
        if (controller == null)
        {
            if (f.Page == null) { var unit = f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)]; type = SelfOf(f, unit); }
            else controller = f.Folder[(f.Folder.LastIndexOf('/') + 1)..];
        }
        if (type == null)
        {
            if (!family.Types.TryGetValue(controller + "Controller", out var all)) return;
            type = all.OrderByDescending(s => Shared(s.Code.Path, f.Path)).First();
            Link(f, line, type, true, "its controller");
        }
        if (action == null || type == null) return;
        foreach (var (m, _) in FindMembers(Ty.Is(type), action).Concat(FindMembers(Ty.Is(type), action + "Async")).Where(m => m.Symbol.Role == Role.Callable).Take(4))
            Link(f, line, m, true, "names the action", "action " + type.Name + "." + action);
    }

    private void LinkRazorPage(CodeFile f, int line, string name)
    {
        if (FindView(f.Folder, name, null) is { } page && page.To.Markup.Directives.Any(d => d.Name == "page")) Link(f, line, page.To.Symbol!, page.Sure, "links to it");
    }

    /// <summary>order-list or OrderList: the class OrderListViewComponent.</summary>
    private void LinkViewComponent(CodeFile f, int line, string name)
    {
        var types = _families[f.Rules.Family].Types;
        if (!types.TryGetValue(name + "ViewComponent", out var found) && !types.TryGetValue(name, out found)) return;
        var type = found.OrderByDescending(s => Shared(s.Code.Path, f.Path)).First();
        Link(f, line, type, true, "shows it");
        foreach (var (m, _) in FindMembers(Ty.Is(type), "InvokeAsync").Concat(FindMembers(Ty.Is(type), "Invoke"))) Link(f, line, m, true, "shows it");
    }

    /// <summary>js.InvokeVoidAsync("orders.show"): a function of a script the pages load.</summary>
    private void LinkInterop(CodeFile f, int line, string name, string? file)
    {
        if (name is "import") { if (file != null) LinkFile(f, line, FindUrl(f.Folder, file), "imports it"); return; }
        var parts = name.Split('.');
        if (parts[0] == "window") parts = parts[1..];
        if (parts.Length == 0) return;
        var found = _files.Where(x => LoadsFiles(x.Rules)).Select(x => (File: x, Symbols: x.Top.GetValueOrDefault(parts[0]))).Where(x => x.Symbols != null).ToList();
        if (found.Count == 0) return;
        var loaded = found.Where(x => _pagesWith.ContainsKey(x.File)).ToList();
        var from = loaded.Count > 0 ? loaded : found;
        if (from.Count > 1) return;
        var s = from[0].Symbols![0];
        for (var k = 1; k < parts.Length; k++) if (FindMembers(Ty.Is(s), parts[k]) is [var (m, _), ..]) s = m; else break;
        Link(f, line, s, loaded.Count == 1, loaded.Count == 1 ? "calls it from C#" : "the only one with this name");
    }

    private static string Pascal(string name) => string.Concat(name.Split('-').Where(x => x.Length > 0).Select(x => char.ToUpperInvariant(x[0]) + x[1..]));

    /// <summary>Tag helpers: asp-action, asp-page, partial, vc:order-list, and the project's own.</summary>
    private void LinkHelpers(Page p, MarkupElement e, string tag)
    {
        var f = p.Code!;
        MarkupAttribute? Said(string name) => e[name] is { HasCode: false, Value.Length: > 0 } a ? a : null;
        if (Said("asp-action") is { } action) LinkAction(f, p.Markup.LineOf(action.Start), action.Value.Trim(), Said("asp-controller")?.Value.Trim());
        else if (Said("asp-controller") is { } controller && e["asp-action"] == null) LinkAction(f, p.Markup.LineOf(controller.Start), "Index", controller.Value.Trim());
        if (Said("asp-page") is { } page) LinkRazorPage(f, p.Markup.LineOf(page.Start), page.Value.Trim());
        if (Said("asp-page-handler") is { } handler && e["asp-page"] == null && p.Symbol?.Members?.GetValueOrDefault("Model")?[0].Declared is { Of.Length: > 0 } model)
            foreach (var on in new[] { "OnPost", "OnGet", "OnPut", "OnDelete" })
            foreach (var end in new[] { "", "Async" })
            foreach (var (m, _) in FindMembers(model, on + Pascal(handler.Value.Trim()) + end))
                Link(f, p.Markup.LineOf(handler.Start), m, true, "names the handler", "handler " + handler.Value.Trim());
        if (tag == "partial" && Said("name") is { } name && FindView(f.Folder, name.Value.Trim(), null) is { } view) Link(f, p.Markup.LineOf(name.Start), view.To.Symbol!, view.Sure, "shows it");
        if (tag.StartsWith("vc:", StringComparison.Ordinal)) LinkViewComponent(f, p.Markup.LineOf(e.Start), Pascal(tag[3..]));
        else if (tag.Contains('-') && _families[f.Rules.Family].Types.TryGetValue(Pascal(tag) + "TagHelper", out var helpers)) Link(f, p.Markup.LineOf(e.Start), helpers[0], true, "the tag's class");
    }

    // ---- routes --------------------------------------------------------------------------------------------------------

    private List<(string[] Parts, Page Page)>? _routes;

    private void LinkRoute(CodeFile f, int line, MarkupAttribute a)
    {
        if (_pages.Any(p => p.Code != null)) LinkRoute(f, line, a.HasCode ? Hole().Replace(a.Value, "\0") : a.Value);
    }

    /// <summary>"/orders/5" is the page that says @page "/orders/{id:int}".</summary>
    private void LinkRoute(CodeFile f, int line, string url)
    {
        if (_routes == null)
        {
            _routes = new();
            foreach (var p in _pages)
            foreach (var (_, value, _) in p.Markup.Directives.Where(d => d.Name == "page"))
            {
                var route = value.Trim('"', ' ');
                if (!p.IsComponent && !route.StartsWith('/'))
                {
                    // Pages/Orders/Edit.cshtml is /Orders/Edit.
                    var path = "/" + p.File.Stem;
                    var at = path.LastIndexOf("/Pages/", StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;
                    path = path[(at + 7)..];
                    if (path.EndsWith("Index", StringComparison.OrdinalIgnoreCase) && (path.Length == 5 || path[^6] == '/')) path = path[..^5];
                    route = path.TrimEnd('/') + "/" + route;
                }
                _routes.Add((route.Split('/', StringSplitOptions.RemoveEmptyEntries), p));
            }
        }
        if (_routes.Count == 0) return;
        var cut = url.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) url = url[..cut];
        if (url.Contains(':') || url.StartsWith("//", StringComparison.Ordinal) || url.Length == 0 || url[0] == '\0' || url == "." || url.StartsWith("..", StringComparison.Ordinal)) return;
        var parts = url.TrimStart('~').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0 && parts.All(x => x == "\0")) return;
        var fits = _routes.Where(r => Fits(r.Parts, parts)).OrderByDescending(r => Shared(r.Page.Path, f.Path)).ThenBy(r => r.Parts.Count(x => x[0] == '{')).ToList();
        if (fits.Count == 0 || fits.Count > 1 && Shared(fits[0].Page.Path, f.Path) == Shared(fits[1].Page.Path, f.Path) && fits[0].Page != fits[1].Page && fits[0].Parts.Count(x => x[0] == '{') == fits[1].Parts.Count(x => x[0] == '{')) return;
        Link(f, line, fits[0].Page.Symbol!, true, "links to it");
    }

    private static bool Fits(string[] route, string[] parts)
    {
        for (var i = 0; i < route.Length; i++)
        {
            if (route[i].StartsWith("{*", StringComparison.Ordinal)) return true;
            var free = route[i][0] == '{';
            if (i >= parts.Length) return free && (route[i].Contains('?') || route[i].Contains('='));
            if (!free && !route[i].Equals(parts[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return parts.Length == route.Length;
    }

    // ---- for a check between features -----------------------------------------------------------------------------------

    /// <summary>What other files say of these: a script's name, a view's, an element's id, a class.</summary>
    public HashSet<string> SaidOf(IEnumerable<string> files)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!HasWeb) return names;
        foreach (var path in files.Select(x => x.Replace('\\', '/')))
        {
            var file = path[(path.LastIndexOf('/') + 1)..];
            var web = file.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || PageAt(path) != null || _sheetAt.ContainsKey(path) || _paths.TryGetValue(path, out var p) && (p.Language == null || _codeAt.TryGetValue(path, out var code) && LoadsFiles(code.Rules));
            if (!web) continue;
            names.Add(file);
            names.Add(file[..Math.Max(1, file.LastIndexOf('.'))]);
            if (PageAt(path) is { } page) names.UnionWith(page.Hooks.Keys.Where(k => k[0] == '#').Select(k => k[1..]));
            var sheet = _sheetAt.GetValueOrDefault(path);
            if (sheet != null) { names.UnionWith(sheet.Rules.Keys.Select(k => k[1..])); names.UnionWith(sheet.Variables.Keys); names.UnionWith(sheet.Animations.Keys); }
        }
        return names;
    }

    private static readonly char[] Between = " \t\r\n\"'`/\\.#,()[]{}<>=:;?&+|!~*$@".ToCharArray();

    /// <summary>The files that say one of these names in a page, a style sheet or a string.</summary>
    public IEnumerable<string> FilesMentioning(HashSet<string> names)
    {
        if (!HasWeb || names.Count == 0) return Enumerable.Empty<string>();
        bool In(string text) => names.Contains(text) || text.Split(Between, StringSplitOptions.RemoveEmptyEntries).Any(names.Contains) || text.Split('/', '"', '\'', '?').Any(names.Contains);
        return _pages.AsParallel().Where(p => p.Markup.Elements.Any(e => e.Attributes.Any(a => In(a.Value)) || names.Contains(e.Tag))).Select(p => p.Path)
            .Concat(_sheets.AsParallel().Where(s => s.UsesVariables.Concat(s.UsesAnimations).Any(u => names.Contains(u.Name)) || s.Urls.Any(u => In(u.Url))).Select(s => s.File.Path))
            .Concat(_files.AsParallel().Where(f => f.T.Any(t => t.Kind == TokKind.String && t.Text.Length < 400 && In(t.Text))).Select(f => f.Path)).ToList();
    }
}

using System.Text.RegularExpressions;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>Reading declarations: imports, signatures, types, and members that are not units.</summary>
internal sealed partial class Project
{
    private static readonly HashSet<string> TypeModifiers = new(
        "const mut dyn impl some any inout unsigned signed struct enum class typename volatile readonly keyof out ref in params vararg borrowing consuming sending lateinit unique final late required covariant var val override public private protected internal static abstract open sealed partial crossinline noinline extends super isolated type".Split(' '), StringComparer.Ordinal);

    // ---- imports --------------------------------------------------------------------------------------

    private void ReadImports(CodeFile f)
    {
        var r = f.Rules;
        var t = f.T;
        if (r.Include.Count > 0)
            for (var at = 0; at < f.Parsed.Lines.Count; at++)
            {
                var text = f.Parsed.Lines[at].TrimStart();
                if (text.Length == 0 || !r.Include.Any(w => text.Replace("# ", "#", StringComparison.Ordinal).StartsWith(w, StringComparison.Ordinal))) continue;
                var m = QuotedPath().Match(text);
                if (m.Success) { f.Opened.Add(new Import { Path = m.Groups[1].Value }); f.ImportNames.Add((at, null, null)); }
            }

        for (var i = 0; i < t.Length; i++)
        {
            if (t[i].Kind != TokKind.Word && !(r.Commands && t[i].Is(".") && t[i].NewLine)) continue;
            if (r.Require.Contains(t[i].Text)) { ReadRequire(f, i); continue; }
            if (!r.Import.Contains(t[i].Text)) continue;
            var forAll = i > 0 && t[i - 1].Is("global") && t[i - 1].Reserved; // global using Shop.Orders;
            if (!(i == 0 || forAll || t[i].NewLine || t[i - 1].Kind is TokKind.End || t[i - 1].Is("{") || t[i - 1].Is("}"))) continue;
            if (t[i].Is("export") && !(i + 1 < t.Length && (t[i + 1].Text is "{" or "*" || t[i + 1].Kind == TokKind.String))) continue;
            if (i + 1 >= t.Length || t[i + 1].Is("(") && !r.FolderModules && !(t[i + 1].Match > 0 && t[i + 2].Kind == TokKind.String && r.GlobalNames) || t[i + 1].Is("=") || r.Member.Contains(t[i + 1].Text) && !t[i + 1].Text.StartsWith('.')) continue;
            // PHP's "use" inside a class adds a trait instead.
            var home = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
            if (r.Mixin.Contains(t[i].Text) && f.SymbolOf.TryGetValue(home, out var s) && s.Role == Role.Type) continue;
            // C#'s using var file = Open(path); is a statement.
            if (t[i].Is("using") && r.Include.Count == 0 && (f.SymbolOf.TryGetValue(home, out var within) && within.Role != Role.Type
                || t[i + 1].Kind == TokKind.Word && t[i + 1].Text is not ("static" or "unsafe") && i + 2 < t.Length && t[i + 2].Name && !t[i + 2].NewLine)) continue;

            var end = i + 1;
            while (end < t.Length && t[end].Kind != TokKind.End)
            {
                if (t[end].NewLine && (r.LineEnds || r.Commands) && !t[end - 1].Is(",") && !r.Member.Contains(t[end - 1].Text) && !t[end].Is(".")) break;
                if (t[end].Kind == TokKind.Close) break;
                end = t[end].Kind == TokKind.Open && t[end].Match > end ? t[end].Match + 1 : end + 1;
            }
            var (opened, named) = (f.Opened.Count, forAll ? f.Imports.Keys.ToHashSet() : null);
            if (ReadImport(f, i, end)) { f.ImportSpans[i] = end; f.ImportBlocks.Add((t[i].Line, t[end - 1].Line)); }
            if (forAll)
            {
                f.ForAll.AddRange(f.Opened.Skip(opened).Select(x => ((string?)null, x)));
                f.ForAll.AddRange(f.Imports.Where(x => !named!.Contains(x.Key)).Select(x => ((string?)x.Key, x.Value)));
            }
            i = end - 1;
        }
    }

    private static void Bind(CodeFile f, int at, string name, Import import)
    {
        f.Imports[name] = import;
        f.ImportUses.Add((at, import));
        f.ImportNames.Add((f.T[at].Line, name, null));
    }

    internal static string Unquote(string s)
    {
        s = s.Trim();
        var q = s.IndexOfAny(new[] { '"', '\'', '`' });
        if (q < 0) return s.Trim('<', '>');
        var e = s.LastIndexOf(s[q]);
        return e > q ? s[(q + 1)..e] : s[(q + 1)..];
    }

    private bool ReadImport(CodeFile f, int start, int end)
    {
        var r = f.Rules;
        var t = f.T;
        var strings = new List<int>();
        for (var i = start + 1; i < end; i++) if (t[i].Kind == TokKind.String) strings.Add(i);
        if (strings.Count > 0)
        {
            if (r.FolderModules)
            {
                foreach (var at in strings)
                {
                    var path = Unquote(t[at].Text);
                    var before = t[at - 1];
                    var import = new Import { Path = path };
                    if (before.Is(".") && !before.NewLine || before.Is(".")) { f.Opened.Add(import); f.ImportNames.Add((t[at].Line, null, null)); continue; }
                    var last = path.Split('/').Last(p => !Regex.IsMatch(p, "^v\\d+$"));
                    var called = at - 1 > start && before.Kind == TokKind.Word && before.Line == t[at].Line ? before.Text : last;
                    f.Imports[called] = import;
                    f.ImportNames.Add((t[at].Line, called, null));
                }
                return true;
            }
            var file = Unquote(t[strings[^1]].Text);
            var named = false;
            for (var i = start + 1; i < end; i++)
            {
                if (i > strings[^1] && !(t[i].Is("as") && i + 1 < end)) continue;
                if (t[i].Is("as") && i > strings[^1] && t[i + 1].Kind == TokKind.Word) { f.Imports[t[i + 1].Text] = new Import { Path = file }; f.ImportNames.Add((t[i + 1].Line, t[i + 1].Text, null)); named = true; break; }
                if (t[i].Is("{") && t[i].Match > i)
                {
                    named = true;
                    for (var k = i + 1; k < t[i].Match; k++)
                    {
                        if (t[k].Kind != TokKind.Word) continue;
                        if (t[k].Is("type") && t[k + 1].Kind == TokKind.Word && !t[k + 1].Is("as")) continue;
                        var member = t[k].Text;
                        var name = member;
                        var at = k;
                        if (t[k + 1].Is("as") && t[k + 2].Kind == TokKind.Word) { name = t[k + 2].Text; k += 2; }
                        Bind(f, at, name, member == "default" ? new Import { Path = file, Default = true } : new Import { Path = file, Member = member });
                    }
                    i = t[i].Match;
                    continue;
                }
                if (t[i].Is("*"))
                {
                    if (t[i + 1].Is("as") && t[i + 2].Kind == TokKind.Word) { f.Imports[t[i + 2].Text] = new Import { Path = file, Whole = true }; f.ImportNames.Add((t[i + 2].Line, t[i + 2].Text, null)); named = true; i += 2; }
                    continue;
                }
                if (t[i].Name && !t[i].Is("from") && !t[i].Is("type") && !t[i].Is("typeof") && i < strings[^1] && !t[i - 1].Is("*") && r.FileModules)
                {
                    Bind(f, i, t[i].Text, new Import { Path = file, Default = true });
                    named = true;
                }
            }
            if (!named || t[start].Is("export")) foreach (var at in strings) { f.Opened.Add(new Import { Path = Unquote(t[at].Text) }); if (!t[start].Is("export")) f.ImportNames.Add((t[at].Line, null, null)); }
            return true;
        }
        if (t[start].Is("export")) return false;

        if (r.Commands)
        {
            // source lib/pay.sh, . ./pay.ps1: a bare word is a path.
            var path = string.Concat(Enumerable.Range(start + 1, Math.Max(0, end - start - 1)).Where(k => !t[k].Hole).TakeWhile(k => k == start + 1 || t[k].Adjacent).Select(k => t[k].Text));
            path = path[(path.LastIndexOf('}') + 1)..];
            if (path.Length > 0) { f.Opened.Add(new Import { Path = path.TrimStart('/') is var p && path.Contains('/') ? p : path }); f.ImportNames.Add((t[start].Line, null, null)); }
            return true;
        }

        var j = start + 1;
        while (j < end && t[j].Kind == TokKind.Word && t[j].Text is "static" or "type" or "namespace" or "function" or "const" or "typing" && j + 1 < end && t[j + 1].Kind == TokKind.Word) j++;
        if (t[start].Is("from"))
        {
            var names = ReadPath(t, ref j, end);
            while (j < end && !t[j].Is("import")) j++;
            for (j++; j < end; j++)
            {
                if (t[j].Is("*")) { f.Opened.Add(new Import { Names = names }); f.ImportNames.Add((t[j].Line, null, string.Join(".", names))); continue; }
                if (t[j].Kind != TokKind.Word) continue;
                var at = j;
                var member = t[j].Text;
                var name = member;
                if (j + 2 < end && t[j + 1].Is("as")) { name = t[j + 2].Text; j += 2; }
                Bind(f, at, name, new Import { Names = names.Append(member).ToArray() });
            }
            return true;
        }
        if (j + 1 < end && t[j].Kind == TokKind.Word && t[j + 1].Is("="))
        {
            // using Alias = A.B.C;
            var alias = t[j].Text;
            var at = j;
            j += 2;
            Bind(f, at, alias, new Import { Names = ReadPath(t, ref j, end) });
            return true;
        }
        var wild = t[start + 1].Is("namespace") || r.GlobalNames && r.Member.Contains(".") && !r.Member.Contains("->"); // C# and Swift open a namespace, PHP and C++ name one thing
        while (j < end)
        {
            var before = j;
            ReadTree(f, Array.Empty<string>(), ref j, end, wild);
            if (j < end && t[j].Is(",")) j++;
            if (j == before) j++;
        }
        return true;
    }

    private static string[] ReadPath(Tok[] t, ref int j, int end)
    {
        var names = new List<string>();
        for (; j < end; j++)
        {
            if (t[j].Is("global") && j + 1 < end && t[j + 1].Is("::")) continue; // global::Shop.Orders is Shop.Orders
            if (t[j].Kind == TokKind.Word && !(names.Count > 0 && names[^1] != "." && t[j - 1].Kind == TokKind.Word)) { if (t[j].Is("import")) break; names.Add(t[j].Text); }
            else if (names.All(n => n == ".") && t[j].Kind == TokKind.Punct && t[j].Text.All(c => c == '.')) names.AddRange(t[j].Text.Select(_ => "."));
            else if (t[j].Text is not ("." or "::" or "\\")) break;
        }
        return names.ToArray();
    }

    /// <summary>a.b.C, a::{B, c::D as E, *}, A\B as C, a.{B, C => D}, a.b._</summary>
    private void ReadTree(CodeFile f, string[] prefix, ref int j, int end, bool wild)
    {
        var t = f.T;
        var names = prefix.ToList();
        var last = -1;
        for (; j < end; j++)
        {
            if (t[j].Text is "." or "::" or "\\" || t[j].Is("&")) continue;
            if (t[j].Is("{") && t[j].Match > j)
            {
                var close = t[j].Match;
                j++;
                while (j < close)
                {
                    var before = j;
                    ReadTree(f, names.ToArray(), ref j, close, wild);
                    if (j < close && t[j].Is(",")) j++;
                    if (j == before) j++;
                }
                j = close + 1;
                return;
            }
            if (t[j].Is("*") || t[j].Is("_") || t[j].Is("given")) { f.Opened.Add(new Import { Names = names.ToArray() }); f.ImportNames.Add((t[j].Line, null, string.Join(".", names))); j++; return; }
            if (t[j].Kind != TokKind.Word) break;
            if ((t[j].Is("as") || t[j].Is("=>")) && last >= 0) break;
            if (last >= 0 && t[j - 1].Kind == TokKind.Word) break;
            names.Add(t[j].Text);
            last = j;
        }
        if (last < 0) return;
        var name = names[^1];
        if (name == "self" && names.Count > 1) { names.RemoveAt(names.Count - 1); name = names[^1]; }
        if (j + 1 < end && (t[j].Is("as") || t[j].Is("=>")) && t[j + 1].Kind == TokKind.Word) { name = t[j + 1].Text; j += 2; }
        var import = new Import { Names = names.ToArray() };
        if (wild) { f.ImportNames.Add((t[last].Line, null, string.Join(".", names))); f.Opened.Add(import); if (t[last].Line >= 0 && f.Rules.NamesParts && IsStatic(t, last)) f.ImportUses.Add((last, import)); f.Imports.TryAdd(name, import); if (f.Rules.FileModules) return; f.Imports.Remove(name); return; }
        // import a.b used as a.b.C: the whole path is the name.
        if (f.Rules.FileModules && f.Rules.Functions.Contains("def") && names.Count > 1 && name == names[^1]) { f.Imports[string.Join(".", names)] = import; f.ImportNames.Add((t[last].Line, names[0], null)); return; }
        Bind(f, last, name, import);
    }

    /// <summary>using static Shop.Money; names a type, and not only a namespace.</summary>
    private static bool IsStatic(Tok[] t, int at)
    {
        while (at > 0 && !t[at].Is("using") && t[at].Kind != TokKind.End) at--;
        return t[at + 1].Is("static");
    }

    /// <summary>const { A, B: C } = require('./x'), local x = require "x", x = require('./x').A</summary>
    private static void ReadRequire(CodeFile f, int i)
    {
        var t = f.T;
        var j = i + 1;
        if (j < t.Length && t[j].Is("(")) j++;
        if (j >= t.Length || t[j].Kind != TokKind.String) return;
        var path = Unquote(t[j].Text);
        if (i < 2 || !t[i - 1].Is("=")) { f.Opened.Add(new Import { Path = path }); f.ImportNames.Add((t[i].Line, null, null)); return; }
        j++;
        if (j < t.Length && t[j].Is(")")) j++;
        f.ImportBlocks.Add((t[t[i - 2].Match >= 0 ? t[i - 2].Match : i - 2].Line, t[i].Line));
        var member = j + 1 < t.Length && t[j].Is(".") && t[j].Adjacent && t[j + 1].Kind == TokKind.Word ? t[j + 1].Text : null;
        var k = i - 2;
        if (t[k].Is("}") && t[k].Match >= 0)
        {
            for (var n = t[k].Match + 1; n < k; n++)
            {
                if (t[n].Kind != TokKind.Word) continue;
                var name = t[n].Text;
                var at = n;
                if (t[n + 1].Is(":") && t[n + 2].Kind == TokKind.Word) { Bind(f, at, t[n + 2].Text, new Import { Path = path, Member = name }); n += 2; }
                else Bind(f, at, name, new Import { Path = path, Member = name });
            }
            return;
        }
        if (t[k].Kind == TokKind.Word && !(k > 0 && f.Rules.Member.Contains(t[k - 1].Text)))
        {
            f.Imports[t[k].Text] = member == null ? new Import { Path = path } : new Import { Path = path, Member = member };
            f.ImportNames.Add((t[k].Line, t[k].Text, null));
        }
    }

    /// <summary>The module a require('./x') call gives, for the walker.</summary>
    internal Ty? Required(CodeFile f, string path)
    {
        var found = Resolve(f, new Import { Path = Unquote(path) });
        return found.Outside ? Ty.Outside : ValueOf(found);
    }

    internal static Ty? ValueOf(Found found)
        => found.Symbols.Count == 0 ? found.Value : found.Symbols[0].Role == Role.Type ? Ty.Is(found.Symbols[0], true) : found.Symbols[0].Members != null ? Ty.Is(found.Symbols[0]) : found.Value ?? found.Symbols[0].Type;

    // ---- types ------------------------------------------------------------------------------------------

    /// <summary>Reads a type at i and moves past it. Every project type it names is reported to the scope.</summary>
    internal Ty? ReadType(Scope sc, Tok[] t, ref int i, int end, bool arrows = false, int depth = 0)
    {
        var start = i;
        var all = ReadWholeType(sc, t, ref i, end, arrows, depth);
        return all == null || ReferenceEquals(all, Ty.Outside) || !sc.File.Rules.ChecksTypes ? all : Weigh(sc, all, t, start, i);
    }

    private HashSet<string>? _localTypes;

    /// <summary>Declared somewhere in the project without being one of its symbols: a class inside a method.</summary>
    private bool IsLocalType(string name)
    {
        if (_localTypes == null)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in _files)
                for (var i = 0; i + 1 < f.T.Length; i++)
                    if (f.T[i].Text is "class" or "interface" or "enum" or "record" or "struct" or "object" or "trait" or "protocol" or "type" && f.T[i].Kind == TokKind.Word && f.T[i + 1].Kind == TokKind.Word) found.Add(f.T[i + 1].Text);
            _localTypes = found; // whole before another thread sees it
        }
        return _localTypes.Contains(name);
    }

    /// <summary>Whether the type read from tokens start to end is all that is written there.</summary>
    private Ty Weigh(Scope sc, Ty type, Tok[] t, int start, int end)
    {
        var r = sc.File.Rules;
        var exact = type.Name != "()" && type.Of.Length < 2 && !type.Soft && !(type.Of.Length == 0 && type.Name != null && (sc.IsTypeParameter(type.Name) || IsLocalType(type.Name)));
        var pointer = false;
        for (var i = start; i < end && exact; i++)
        {
            if (t[i].Kind == TokKind.Word) { if (t[i].Text is "keyof" or "typeof" or "infer" or "is" or "asserts" or "extends" or "super" or "Union" or "Type" or "type" or "Partial" or "Awaited" or "Awaitable" or "ClassVar" or "unsigned" or "signed" or "auto" or "typename" or "out") exact = false; continue; }
            if (t[i].Kind == TokKind.Open && t[i].Match > i && t[i].Match < end) { if (t[i].Is("{")) exact = false; if (t[i].Text is "[" or "(" && i > start) i = t[i].Match; continue; }
            if (t[i].Kind != TokKind.Punct) { if (t[i].Kind == TokKind.String && r.Typed == TypePlace.After && !r.Deref) exact = t[i].Kind == TokKind.String && r.AssignDeclares; continue; }
            if (t[i].Is("<") && AngleEnd(t, i, end) is > 0 and var close && close < end) { i = close; continue; }
            if (t[i].Text is "|") exact = i == start + 1 && Nothing(t[start]) || i + 2 == end && Nothing(t[i + 1]);
            else if (t[i].Text is "+" or "->" or "=>" or "&&" or "..." || t[i].Is("&") && r.Declare.Contains("const") && r.Typed == TypePlace.After && !r.Deref) exact = false;
            else if (t[i].Text is "*" or "**") pointer = true;
        }
        // Order[]: what is held was read on the way.
        if (exact && type is { Name: "[]", Args: [{ Exact: false, Soft: false } held] } && r.Typed != TypePlace.Space && held.Of.Length < 2 && held.Name is not ("()" or "?") && !(held.Name != null && sc.IsTypeParameter(held.Name)))
            type = type with { Args = new Ty?[] { held with { Exact = true } } };
        return type with { Exact = exact, Pointer = pointer };
        static bool Nothing(Tok t) => t.Text is "None" or "null" or "undefined" or "nil" or "Null";
    }

    private Ty? ReadWholeType(Scope sc, Tok[] t, ref int i, int end, bool arrows, int depth)
    {
        Ty? all = null;
        var first = true;
        while (i < end && depth < 12)
        {
            var before = i;
            var one = ReadOneType(sc, t, ref i, end, arrows, depth);
            if (i == before) break;
            all = first || all is { Of.Length: 0, Name: "?None" or "?null" or "?undefined" or "null" or "undefined" or "None" } ? one : Ty.Merge(all, one);
            first = false;
            if (i < end && (t[i].Is("|") || t[i].Is("&") && (sc.File.Rules.Typed == TypePlace.After && sc.File.Rules.Declare.Contains("const") || sc.File.Rules.DocTypes) || t[i].Is("+") && sc.File.Rules.Deref)) { i++; continue; }
            break;
        }
        return all;
    }

    private Ty? ReadOneType(Scope sc, Tok[] t, ref int i, int end, bool arrows, int depth)
    {
        var r = sc.File.Rules;
        if (r.DocTypes && i + 3 < end && t[i].Is("import") && t[i + 1].Is("(") && t[i + 2].Kind == TokKind.String && t[i + 1].Match == i + 3)
        {
            // import("./order").Order
            var found = Resolve(sc.File, new Import { Path = Unquote(t[i + 2].Text), Whole = true });
            i += 4;
            while (i + 1 < end && t[i].Is(".") && t[i + 1].Kind == TokKind.Word)
            {
                var inner = found.Symbols.Count > 0 ? new Found { Symbols = FindMembers(Ty.Is(found.Symbols[0]), t[i + 1].Text).Select(m => m.Symbol).ToList() } : found.Value != null ? InModule(found.Value, t[i + 1].Text, sc.File) : null;
                found = inner ?? Found.External;
                if (found is { Outside: false, Symbols.Count: > 0 }) Report(sc, found, t[i + 1].Line, t, -1);
                i += 2;
            }
            var types = found.Symbols.Where(s => s.Role == Role.Type || s.Members != null).ToArray();
            return types.Length > 0 ? new Ty { Of = types } : Ty.Outside;
        }
        while (i < end)
        {
            var x = t[i];
            if (x.Kind == TokKind.Punct && x.Text is "*" or "&" or "&&" or "?" or "..." or "~" or "\\" or "::" or "@" or "**" || x.Kind == TokKind.Punct && x.Text[0] == '\'') { i++; continue; }
            if (x.Kind == TokKind.String && x.Text[0] == '\'' && x.Text.Length > 1 && x.Text[^1] != '\'') { i++; continue; } // Rust lifetime
            if (r.LeadingDot && i > 0 && t[i - 1].Is("@") && x.Kind == TokKind.Word) { i = i + 1 < end && t[i + 1].Is("(") && t[i + 1].Adjacent && t[i + 1].Match > 0 ? t[i + 1].Match + 1 : i + 1; continue; } // @escaping, @convention(c)
            if (x.Kind == TokKind.Word && TypeModifiers.Contains(x.Text) && i + 1 < end && (t[i + 1].Kind is TokKind.Word or TokKind.Open || t[i + 1].Text is "*" or "&") && !r.Self.Contains(x.Text) && !(r.Typed == TypePlace.Space && x.Is("struct") && t[i + 1].Is("{"))) { i++; continue; }
            break;
        }
        if (i >= end) return null;
        var tok = t[i];
        Ty? type;
        if (tok.Is("typeof") && r.Declare.Contains("const") && i + 1 < end && t[i + 1].Kind == TokKind.Word)
        {
            // typeof schema, ReturnType<typeof load>
            var what = Lookup(sc.File, sc.Unit, sc.Self, t[i + 1].Text, false);
            i += 2;
            if (what is { Outside: false }) Report(sc, what, t[i - 1].Line, t, i - 1);
            var of = what is { Outside: false, Symbols: [var one, ..] } ? one : null;
            while (i + 1 < end && t[i].Is(".") && t[i + 1].Kind == TokKind.Word)
            {
                of = of == null ? null : FindMembers(Ty.Is(of), t[i + 1].Text).Select(m => m.Symbol).FirstOrDefault();
                if (of != null) sc.Use(of, t[i + 1].Line, true, "member of the value's type", i + 1);
                i += 2;
            }
            return of == null ? Ty.Outside : of.Role == Role.Callable ? new Ty { Name = "()", Result = of.Type } : of.Members != null ? Ty.Is(of) : of.Type;
        }
        if (tok.Kind == TokKind.Open)
        {
            var m = tok.Match;
            if (m < 0 || m > end) return null;
            if (tok.Text == "[")
            {
                if (r.Typed == TypePlace.Space && (m == i + 1 || m == i + 2 && t[i + 1].Kind != TokKind.Word || t[i + 1].Text == "..."))
                {
                    i = m + 1;
                    return Ty.Named("[]", ReadType(sc, t, ref i, end, arrows, depth + 1));
                }
                // Swift: [Name: Order]
                var pair = r.LeadingDot && SplitCommas(t, i + 1, m).Count == 1 ? Enumerable.Range(i + 1, m - i - 1).FirstOrDefault(k => t[k].Is(":") && t[k].Kind == TokKind.Punct) : 0;
                var args = pair > 0 ? new[] { ReadTypeList(sc, t, i + 1, pair, depth).FirstOrDefault(), ReadTypeList(sc, t, pair + 1, m, depth).FirstOrDefault() } : ReadTypeList(sc, t, i + 1, m, depth);
                i = m + 1;
                if (r.TypeBrackets) return args.FirstOrDefault() ?? Ty.Outside;
                type = r.Family == "javascript" && args.Length > 1 && !t[i - 2].Is("...") && !Top(t, t[i - 1].Match + 1, i - 1).Any(k => t[k].Is("...")) ? Ty.Tuple(args, null) : Ty.Named("[]", args);
            }
            else if (tok.Text == "(")
            {
                if (r.Entry.Count > 0 && r.Typed == TypePlace.Before && i + 1 < m && t[i + 1].Is("{") && t[i + 1].Match == m - 1)
                {
                    // Dart: ({Order order, Ticket slip})
                    var held = new List<Ty?>();
                    var called = new List<string?>();
                    foreach (var (a, b) in SplitCommas(t, i + 2, m - 1)) { var k = a; held.Add(ReadType(sc, t, ref k, b, arrows, depth + 1)); called.Add(t[b - 1].Text); sc.Settle(t, b - 1); }
                    i = m + 1;
                    type = Ty.Tuple(held.ToArray(), called.ToArray());
                    goto after;
                }
                var args = ReadTypeList(sc, t, i + 1, m, depth);
                i = m + 1;
                if (r.LeadingDot) { var k = i; while (k < end && t[k].Text is "throws" or "async" or "rethrows") k = k + 1 < end && t[k + 1].Is("(") && t[k + 1].Match > 0 ? t[k + 1].Match + 1 : k + 1; if (k < end && t[k].Is("->")) i = k; }
                if (i < end && t[i].Text is "->" or "=>")
                {
                    i++;
                    return new Ty { Name = "()", Args = args, Result = ReadType(sc, t, ref i, end, arrows, depth + 1) };
                }
                var names = (r.NamesParts || r.LeadingDot) && args.Length > 1 ? PartNames(t, i - 1 == m ? t[m].Match : m, args.Length, at => sc.Settle(t, at)) : null;
                type = args.Length == 1 && args[0] != null ? args[0] : Ty.Tuple(args, names);
            }
            else { if (sc is Walker && r.Family == "javascript") TypesInside(sc, t, i + 1, m); type = ReferenceEquals(t, sc.File.T) && _literals.TryGetValue((sc.File, i), out var written) ? Ty.Is(written) : Ty.Outside; i = m + 1; }
        }
        else if (tok.Kind == TokKind.String)
        {
            // Python: "Order" before Order is defined.
            i++;
            var inner = Unquote(tok.Text);
            if (r.Holes.Count == 0 || inner.Length == 0 || !(char.IsLetter(inner[0]) || inner[0] == '_') || r.Declare.Contains("const") || inner.Any(char.IsWhiteSpace) && !inner.Contains('[')) return Ty.Outside;
            var sub = sc.File.Reader.Read(inner, tok.Line);
            var k = 0;
            return ReadType(sc, sub, ref k, sub.Length, arrows, depth + 1);
        }
        else if (tok.Kind == TokKind.Word)
        {
            if (r.Self.Contains(tok.Text) || tok.Text is "Self" && r.Self.Count > 0)
            {
                i++;
                type = sc.Self != null ? Ty.Is(sc.Self) : null;
                // Self::Item, Self.Element
                while (i + 1 < end && r.Member.Contains(t[i].Text) && t[i + 1].Kind == TokKind.Word) { i += 2; type = Ty.Outside; }
            }
            else if (r.Functions.Contains(tok.Text) && i + 1 < end && t[i + 1].Is("(") && t[i + 1].Match > 0)
            {
                // func(o Order) error, fn(Order) -> T
                var m = t[i + 1].Match;
                var args = ReadTypeList(sc, t, i + 2, m, depth);
                i = m + 1;
                Ty? result = null;
                if (i < end && t[i].Is("->")) { i++; result = ReadType(sc, t, ref i, end, arrows, depth + 1); }
                else if (r.Typed == TypePlace.Space && i < end && !t[i].NewLine && (t[i].Kind == TokKind.Word || t[i].Text is "*" or "[" or "(")) result = ReadType(sc, t, ref i, end, arrows, depth + 1);
                return new Ty { Name = "()", Args = args, Result = result };
            }
            else if (tok.Text == "chan" && r.Typed == TypePlace.Space) { i++; if (i < end && t[i].Is("<-")) i++; return Ty.Named("chan", ReadType(sc, t, ref i, end, arrows, depth + 1)); }
            else if (tok.Text == "struct" && r.Typed == TypePlace.Space && i + 1 < end && t[i + 1].Is("{") && t[i + 1].Match is > 0 and var shut && shut < end)
            {
                // []struct{ Name string; Want *Order }{ … }
                var held = new List<Ty?>();
                var called = new List<string?>();
                for (var k = i + 2; k < shut;)
                {
                    if (!t[k].Name) { k++; continue; }
                    var names = new List<int> { k++ };
                    while (k + 1 < shut && t[k].Is(",") && t[k + 1].Name) { names.Add(k + 1); k += 2; }
                    var of = ReadType(sc, t, ref k, shut, arrows, depth + 1);
                    foreach (var n in names) { held.Add(of); called.Add(t[n].Text); sc.Settle(t, n); }
                    while (k < shut && t[k].Kind != TokKind.End && !t[k].NewLine) k++;
                }
                i = shut + 1;
                return held.Count == 0 ? Ty.Outside : Ty.Tuple(held.ToArray(), called.ToArray());
            }
            else type = ReadNamedType(sc, t, ref i, end, depth);
        }
        else return null;

    after:
        while (i < end)
        {
            if (t[i].Is("(") && i + 2 < end && IsPointerName(r, t, i + 2) && t[t[i].Match + 1].Match < end)
            {
                // struct bill *(*open)(struct order *order)
                var open = t[i].Match + 1;
                var takes = new List<Ty?>();
                foreach (var (a, b) in SplitCommas(t, open + 1, t[open].Match)) { var k = a; takes.Add(ReadType(sc, t, ref k, b, arrows, depth + 1)); if (k < b && t[b - 1].Name) sc.Settle(t, b - 1); }
                type = new Ty { Name = "()", Args = takes.ToArray(), Result = type ?? Ty.Outside };
                i = t[open].Match + 1;
                continue;
            }
            if (r.Typed == TypePlace.Before && r.WrittenFunctions.Contains(t[i].Text) && i + 1 < end && t[i + 1].Is("(") && t[i + 1].Match > 0 && t[i + 1].Match < end)
            {
                // Dart: Bill Function(Order)
                var m = t[i + 1].Match;
                type = new Ty { Name = "()", Args = ReadTypeList(sc, t, i + 2, m, depth), Result = type ?? Ty.Outside };
                i = m + 1;
                continue;
            }
            if (t[i].Is("[") && t[i].Match > 0 && !t[i].NewLine && r.GenericOpen != "[")
            {
                var m = t[i].Match;
                if (m == i + 1 || Enumerable.Range(i + 1, m - i - 1).All(k => t[k].Is(",") || t[k].Kind == TokKind.Number)) { type = Ty.Named("[]", type); i = m + 1; continue; }
                if (r.Declare.Contains("const") && t[i + 1].Kind == TokKind.String) { i = m + 1; type = Ty.Outside; continue; }
                break;
            }
            if (t[i].Text is "?" or "*" or "!" or "&&" or "&" or "..." && t[i].Kind == TokKind.Punct)
            {
                if (t[i].Is("&") && r.Typed == TypePlace.After || t[i].Is("&&") && r.Include.Count == 0) break; // x is Order && …
                if (t[i].Is("?") && r.Typed == TypePlace.After && i + 1 < end && t[i + 1].Is(".")) break;
                i++;
                continue;
            }
            if (t[i].Is("const") && r.Typed == TypePlace.Before) { i++; continue; }
            if (arrows && t[i].Text is "=>" or "->" && r.Typed == TypePlace.After)
            {
                i++;
                return new Ty { Name = "()", Args = new[] { type }, Result = ReadType(sc, t, ref i, end, arrows, depth + 1) };
            }
            break;
        }
        return type;
    }

    /// <summary>(string Name, int Count): what the parts of the tuple type at the bracket are called, or null when none has a name.</summary>
    private static string?[]? PartNames(Tok[] t, int open, int count, Action<int> settle)
    {
        var parts = SplitCommas(t, open + 1, t[open].Match);
        if (parts.Count != count) return null;
        string?[]? names = null;
        for (var n = 0; n < count; n++)
        {
            var (a, b) = parts[n];
            if (a + 2 < b && t[a + 1].Is(":") && t[a].Kind == TokKind.Word)
            {
                // Swift: (order: Order, slip: Ticket)
                (names ??= new string?[count])[n] = t[a].Text;
                settle(a);
                continue;
            }
            if (b - a < 2 || t[b - 1].Kind != TokKind.Word || !(t[b - 2].Kind is TokKind.Word or TokKind.Close || t[b - 2].Text is "?" or ">")) continue;
            (names ??= new string?[count])[n] = t[b - 1].Text;
            settle(b - 1);
        }
        return names;
    }

    /// <summary>Whether the brackets hold a tuple's type with a name in it, (string Name, int Count), and no value.</summary>
    internal static bool IsTupleType(Tok[] t, int open)
    {
        var parts = SplitCommas(t, open + 1, t[open].Match);
        if (parts.Count < 2) return false;
        var named = false;
        foreach (var (a, b) in parts)
        {
            for (var k = a; k < b; k++)
            {
                if (t[k].Kind == TokKind.Word ? t[k].Is("var") || Walker.NotTypes.Contains(t[k].Text) : !(t[k].Text is "." or "::" or "?" or "<" or ">" or "," or "[" or "]" or "(" or ")")) return false;
            }
            if (a >= b || t[a].Kind is not (TokKind.Word or TokKind.Open) || t[b - 1].Text is "<" or ".") return false;
            named |= b - a > 1 && t[b - 1].Kind == TokKind.Word && (t[b - 2].Kind is TokKind.Word or TokKind.Close || t[b - 2].Text is "?" || t[b - 2].Is(">") && Enumerable.Range(a, b - a).Any(k => t[k].Is("<")));
        }
        return named;
    }

    private Ty?[] ReadTypeList(Scope sc, Tok[] t, int i, int end, int depth)
    {
        var list = new List<Ty?>();
        if (sc.File.Rules.Typed == TypePlace.Space && SplitCommas(t, i, end) is { Count: > 1 } parts && parts.Any(NameAndType) && parts.Any(p => p.End == p.Start + 1))
        {
            // (before, name string, ok bool): before is a name and shares the type of the next.
            for (var n = parts.Count - 1; n >= 0; n--)
            {
                var from = parts[n].Start + (NameAndType(parts[n]) ? 1 : 0);
                list.Insert(0, parts[n].End == parts[n].Start + 1 && n + 1 < parts.Count ? list[0] : ReadType(sc, t, ref from, parts[n].End, true, depth + 1));
            }
            return list.ToArray();
        }
        bool NameAndType((int Start, int End) p) => p.End - p.Start > 1 && t[p.Start].Name && (t[p.Start + 1].Kind == TokKind.Word || t[p.Start + 1].Text is "*" or "[" or "..." or "(") && !t[p.Start + 1].Adjacent;
        while (i < end)
        {
            var before = i;
            // name: Type inside a function type
            if (i + 2 < end && t[i].Kind == TokKind.Word && (t[i + 1].Is(":") || t[i + 1].Is("?") && t[i + 2].Is(":"))) i += t[i + 1].Is(":") ? 2 : 3;
            else if (sc.File.Rules.Typed == TypePlace.Space && i + 1 < end && t[i].Name && (t[i + 1].Kind == TokKind.Word || t[i + 1].Text is "*" or "[") && !t[i + 1].Adjacent) i++;
            list.Add(ReadType(sc, t, ref i, end, true, depth + 1));
            // Step over what is left up to the next comma.
            while (i < end && !t[i].Is(",") && !t[i].Is(":"))
            {
                if (t[i].Is("=")) { while (i < end && !t[i].Is(",")) i = t[i].Match > i ? t[i].Match + 1 : i + 1; break; }
                if (t[i].Name && sc.File.Rules.Typed != TypePlace.Before) { var u = i; ReadType(sc, t, ref u, end, true, depth + 1); if (u > i) { i = u; continue; } }
                i = t[i].Match > i ? t[i].Match + 1 : i + 1;
            }
            if (i < end) i++;
            if (i == before) i++;
        }
        return list.ToArray();
    }

    private Ty? ReadNamedType(Scope sc, Tok[] t, ref int i, int end, int depth)
    {
        var r = sc.File.Rules;
        var name = t[i].Text;
        var line = t[i].Line;
        var at = i;
        var reserved = t[i].Reserved;
        Found? found = null;
        if (!reserved && !sc.IsTypeParameter(name))
        {
            found = Lookup(sc.File, sc.Unit, sc.Self, name, true);
            if (r.AttributeSuffix != null && IsAttributeName(t, i, end)) found = AttributeNamed(sc.File, sc.Unit, sc.Self, name, found);
        }
        if (found == null && IsLibrary(r, t, i, end)) found = new Found { Outside = true, Certain = true, Value = Ty.Outside };
        i++;
        if (!reserved && found == null && r.Matches && sc.Imported(name) is { Count: > 0 } opened) found = new Found { Symbols = opened, Why = "imported" };
        if (!reserved && found == null && r.AssignDeclares && Lookup(sc.File, sc.Unit, sc.Self, name, false) is { Outside: false, Symbols: [{ Role: Role.Value, Owner: null }, ..] } variable)
        {
            // Python: V = TypeVar("V") is a name like any other, and stands for a type.
            Report(sc, variable, line, t, at);
            return Ty.Named(name);
        }
        var known = found != null;
        while (i + 1 < end && (t[i].Text is "." or "::" or "\\") && t[i + 1].Kind == TokKind.Word && !t[i + 1].NewLine)
        {
            name = t[i + 1].Text;
            line = t[i + 1].Line;
            var before = at;
            at = i + 1;
            i += 2;
            if (r.LeadingDot && name is "Type" or "Protocol" && found is { Symbols.Count: > 0 } && !FindMembers(new Ty { Of = found.Symbols.ToArray() }, name).Any())
            {
                // Swift: Order.Type is the type itself as a value
                Report(sc, found, line, t, before);
                return new Ty { Of = found.Symbols.Where(s => s.Role == Role.Type).ToArray() };
            }
            if (found?.Value?.Module != null) sc.Settle(t, before); // new bills.Order(): the module itself
            if (found is { Certain: true } || found == null && r.NamesParts && IsOutside(sc.File, t[before].Text)) sc.Settle(t, at);
            if (found == null || found.Outside) continue;
            if (found.Symbols.Count > 0)
            {
                Report(sc, found, line, t, before);
                var inner = FindMembers(new Ty { Of = found.Symbols.ToArray() }, name).Select(m => m.Symbol).ToList();
                found = inner.Count > 0 ? new Found { Symbols = inner, Why = "member of the type before it" } : found.Symbols[0].Kind is "module" or "package" ? null : Found.External;
            }
            else found = found.Value != null ? InModule(found.Value, name, sc.File) ?? Found.External : null;
        }
        if (found is { Outside: false } && found.Symbols.Count > 1 && found.Symbols.Any(s => s.Kind == "object") && found.Symbols.Any(s => s.Role == Role.Type && s.Kind != "object"))
            found = new Found { Symbols = found.Symbols.Where(s => s.Kind != "object").ToList(), Sure = found.Sure, Why = found.Why, Value = found.Value }; // Scala: a companion object is not a type
        var types = found?.Symbols.Where(s => s.Role == Role.Type || s.Members != null).ToArray() ?? Array.Empty<Symbol>();
        var args = Array.Empty<Ty?>();
        if (types.Length == 0 && Written(sc, t, ref i, end, name, depth) is { } written) return written;
        if (r.DocTypes && i + 1 < end && t[i].Is(".") && t[i + 1].Is("<")) i++; // Array.<Order>
        if (i < end && t[i].Is(r.GenericOpen) && !t[i].NewLine)
        {
            var close = t[i].Match > 0 ? t[i].Match : AngleEnd(t, i, end);
            if (close > 0 && close < end || close == end - 1)
            {
                args = ReadTypeList(sc, t, i + 1, close, depth);
                i = close + 1;
                if (name == "map" && r.Typed == TypePlace.Space) args = args.Append(ReadType(sc, t, ref i, end, false, depth + 1)).ToArray();
            }
        }
        if (r.TypesByArity && args.Length > 0 && types.Length > 0 && types.All(s => s.Role == Role.Type && s.IsUnit && s.Arity == 0 && s.TypeParameters == null) && !types.Any(s => ByArity(new List<Symbol> { s }, args.Length).Any(x => x.Arity == args.Length)))
        {
            // List<Order>, and the project has a class List without <…>: another one.
            found = Found.External;
            types = Array.Empty<Symbol>();
        }
        if (types.Length > 0 && found!.Symbols.All(s => s.Role == Role.Type) && ByArity(found.Symbols, args.Length) is { } exact && !ReferenceEquals(exact, found.Symbols))
        {
            found = new Found { Symbols = exact, Sure = found.Sure, Why = found.Why };
            types = exact.ToArray();
        }
        if (found is { Outside: false }) Report(sc, found, line, t, at);
        if (types.Length == 0 && name == "ReturnType" && args is [{ Result: { } gives }]) return gives;
        if (types.Length == 0 && args.Length > 0 && r.Wrappers.Contains(name)) return args.Aggregate((Ty?)null, Ty.Merge);
        if (types.Length == 0 && Shaped(r, name, args) is { } shaped) return shaped;
        if (types.Length == 0) return Ty.Named(reserved ? "?" + name : name, args) with { Foreign = found?.Certain ?? !reserved && r.BuiltIns.Contains(name) && !sc.IsTypeParameter(name) };
        // Optional[Order] and unions keep every alternative; a class that takes arguments keeps them for T.
        return new Ty { Of = types, Args = args, Soft = !found!.Sure };
    }

    /// <summary>Fn(Order) -> Bill, callable(Order): Bill, std::function&lt;Bill(Order)&gt;, array{order: Order, Ticket}: types of the library that are written out.</summary>
    private Ty? Written(Scope sc, Tok[] t, ref int i, int end, string name, int depth)
    {
        var r = sc.File.Rules;
        if (i >= end || t[i].Match is not (> 0 and var m) && !t[i].Is("<")) return null;
        if (t[i].Is("{") && r.Sigil != null && name is "array" or "object" && t[i].Match is > 0 and var shut && shut <= end)
        {
            var parts = new List<Ty?>();
            var names = new List<string?>();
            foreach (var (a, b) in SplitCommas(t, i + 1, shut))
            {
                var colon = Top(t, a, b).FirstOrDefault(k => t[k].Is(":"), -1);
                var k = colon > 0 ? colon + 1 : a;
                parts.Add(ReadType(sc, t, ref k, b, true, depth + 1));
                names.Add(colon > 0 ? Unquote(t[a].Text) : null);
            }
            i = shut + 1;
            return parts.Count == 0 ? null : Ty.Tuple(parts.ToArray(), names.Any(n => n != null) ? names.ToArray() : null);
        }
        if (!r.WrittenFunctions.Contains(name)) return null;
        Ty? result = Ty.Outside;
        if (t[i].Is("<"))
        {
            var close = AngleEnd(t, i, end);
            if (close < 0) return null;
            var k = i + 1;
            result = ReadType(sc, t, ref k, close, false, depth + 1);
            var takes = k < close && t[k].Is("(") && t[k].Match > 0 ? ReadTypeList(sc, t, k + 1, t[k].Match, depth) : [];
            i = close + 1;
            return new Ty { Name = "()", Args = takes, Result = result ?? Ty.Outside };
        }
        if (!t[i].Is("(") || t[i].Match > end) return null;
        var given = ReadTypeList(sc, t, i + 1, t[i].Match, depth);
        i = t[i].Match + 1;
        if (i < end && (t[i].Is("->") || t[i].Is(":") && r.Sigil != null)) { i++; result = ReadType(sc, t, ref i, end, true, depth + 1); }
        return new Ty { Name = "()", Args = given, Result = result ?? Ty.Outside };
    }

    /// <summary>Pair&lt;Order, int&gt; is a tuple and Supplier&lt;Order&gt; a function that gives an order, whatever the language calls them.</summary>
    private static Ty? Shaped(ResolveRules r, string name, Ty?[] args)
    {
        if (args.Length == 0) return null;
        if (r.Tuples.Contains(name) && !(args.Length == 2 && args[1] == null && r.AssignDeclares)) return Ty.Tuple(args, null);
        if (!r.FunctionTypes.TryGetValue(name, out var shape)) return null;
        var takes = shape.Takes.SelectMany(c => c == '*' ? args[0]?.Args ?? [] : char.IsAsciiDigit(c) && c - '1' < args.Length ? [args[c - '1']] : Array.Empty<Ty?>()).ToArray();
        return new Ty { Name = "()", Args = takes, Result = shape.Gives > 0 && shape.Gives <= args.Length && args[shape.Gives - 1] is { } gives ? gives : Ty.Outside };
    }

    private static void Report(Scope sc, Found found, int line, Tok[] t, int at)
    {
        if (!ReferenceEquals(t, sc.File.T)) at = -1; // a type written in a comment
        foreach (var s in found.Symbols) sc.Use(s, line, found.Sure, found.Why, at);
    }

    /// <summary>The '&gt;' that closes the '&lt;' at i if what is between reads as type arguments, or -1.</summary>
    internal static int AngleEnd(Tok[] t, int i, int end)
    {
        var depth = 0;
        var stop = Math.Min(end, i + 200);
        for (var k = i; k < stop; k++)
        {
            var x = t[k];
            if (x.Is("{") && x.Match > k && x.Match < end && depth > 0) { stop = Math.Min(end, stop + x.Match - k); k = x.Match; continue; } // <{ total: number; paid: boolean }>
            if (x.Kind == TokKind.Punct)
            {
                if (x.Text == "<") { depth++; continue; }
                if (x.Text == ">") { if (--depth == 0) return k; continue; }
                if (x.Text is "," or "." or "?" or "*" or "&" or "::" or ":" or "|" or "->" or "=>" or "=" or "\\" or "..." or "+" or "@" or "~" or "&&" or "!" || x.Text[0] == '\'') continue;
                return -1;
            }
            if (x.Kind is TokKind.Open or TokKind.Close or TokKind.Word or TokKind.Number) { if (x.Is("{") && x.Match < 0) return -1; continue; }
            if (x.Kind == TokKind.String) continue;
            return -1;
        }
        return -1;
    }

    // ---- parameters ---------------------------------------------------------------------------------------

    /// <summary>Declared as a number, a string or a bool: a comment does not say it better, as it does for "array".</summary>
    private static bool Plainly(Scope sc, Ty? t)
        => t is { Exact: true, Of.Length: 0, Name: { } name } && name.TrimStart('?') is var n && (sc.File.Rules.Numbers.Contains(n) || sc.File.Rules.Texts.Contains(n) || sc.File.Rules.Bools.Contains(n));

    /// <summary>The tokens from i to end that stand in no brackets of their own.</summary>
    internal static IEnumerable<int> Top(Tok[] t, int i, int end)
    {
        for (; i < end; i = t[i].Match > i ? t[i].Match + 1 : i + 1) yield return i;
    }

    internal static List<(int Start, int End)> SplitCommas(Tok[] t, int i, int end)
    {
        var parts = new List<(int, int)>();
        var start = i;
        while (i < end)
        {
            if (t[i].Is(",") || t[i].Kind == TokKind.End && t[i].Text == ";") { parts.Add((start, i)); start = ++i; continue; }
            if (t[i].Is("<") && AngleEnd(t, i, end) is > 0 and var close && i > start && t[i - 1].Kind == TokKind.Word && t[i].Adjacent) { i = close + 1; continue; }
            i = t[i].Kind == TokKind.Open && t[i].Match > i && t[i].Match < end ? t[i].Match + 1 : i + 1;
        }
        if (start < end) parts.Add((start, end));
        return parts;
    }

    internal static List<Parameter> ReadParameters(CodeFile f, Tok[] t, int start, int end)
    {
        var r = f.Rules;
        var list = new List<Parameter>();
        var parts = SplitCommas(t, start, end);
        foreach (var (a0, b) in parts)
        {
            var a = a0;
            // Annotations and attributes come first.
            while (a < b && (t[a].Is("@") || t[a].Is("#") || t[a].Is("[") && t[a].Match > 0 && t[a].Match + 1 < b && r.Typed == TypePlace.Before && !r.TypeBrackets && a == a0))
            {
                if (t[a].Is("[")) { if (list.Count >= 0 && t[t[a].Match + 1].Kind != TokKind.Word) break; a = t[a].Match + 1; continue; }
                a++;
                if (a < b && t[a].Is("[") && t[a].Match > 0) { a = t[a].Match + 1; continue; }
                while (a + 1 < b && (t[a].Kind == TokKind.Word && t[a + 1].Is(".") || t[a].Is("."))) a++;
                a++;
                if (a < b && t[a].Is("(") && t[a].Match > 0) a = t[a].Match + 1;
            }
            if (a >= b) continue;
            if (r.Typed == TypePlace.Before && !r.TypeBrackets && t[a].Text is "{" or "[" && t[a].Kind == TokKind.Open && t[a].Match > 0)
            {
                // Dart: optional parameters in { } or [ ].
                foreach (var inner in ReadParameters(f, t, a + 1, t[a].Match)) { inner.Optional = !(inner.TypeEnd > inner.TypeStart && t[inner.TypeStart].Is("required")) || inner.DefaultEnd > 0; list.Add(inner); }
                continue;
            }
            var p = new Parameter();
            if (r.Typed == TypePlace.After && r.GenericOpen == "[" && t[start].Text is "implicit" or "using") p.Optional = true;
            if (r.Tables && t[a].Kind == TokKind.Word && a + 1 < b && t[a + 1].Kind == TokKind.Word && t[a].Text.ToUpperInvariant() is "IN" or "OUT" or "INOUT") { p.Optional = t[a].Text.ToUpperInvariant() == "OUT"; a++; }
            var stop = b;
            for (var k = a; k < b; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
                if (t[k].Is("=") || t[k].Is(":=")) { stop = k; p.Optional = true; p.DefaultStart = k + 1; p.DefaultEnd = b; break; }
            foreach (var k in Top(t, a, stop)) if (t[k].Text is "..." or "*" or "**" && r.Typed is TypePlace.None or TypePlace.After || t[k].Is("...") || t[k].Text is "params" or "vararg" && k + 1 < stop && r.Typed != TypePlace.Space || t[k].Is("*") && k == a && r.Typed == TypePlace.After) p.Rest = true;
            if (t[stop - 1].Is("*") && r.Typed == TypePlace.After) p.Rest = true; // Scala xs: Int*

            if (t[a].Text is "{" or "[" && t[a].Kind == TokKind.Open && t[a].Match > 0 && !r.TypeBrackets)
            {
                // { a, b }: Props
                p.PatternStart = a;
                p.PatternEnd = t[a].Match + 1;
                var c = p.PatternEnd;
                if (c < stop && t[c].Is(":")) { p.TypeStart = c + 1; p.TypeEnd = stop; }
                list.Add(p);
                continue;
            }
            switch (r.Typed)
            {
                case TypePlace.After:
                {
                    var colon = a;
                    while (colon < stop && !t[colon].Is(r.Annotation)) colon = t[colon].Match > colon ? t[colon].Match + 1 : colon + 1;
                    for (var k = Math.Min(colon, stop) - 1; k >= a; k--) if (t[k].Kind == TokKind.Word) { p.Name = t[k].Text; p.NameAt = k; break; }
                    if (colon < stop) { p.TypeStart = colon + 1; p.TypeEnd = stop; }
                    if (p.NameAt >= 0 && p.NameAt + 1 < b && t[p.NameAt + 1].Text is "?" or "?:") p.Optional = true; // total?: number
                    if (r.Labels && colon < stop && p.NameAt >= 0)
                    {
                        var first = a;
                        while (first < p.NameAt && t[first].Kind != TokKind.Word) first++;
                        if (first < p.NameAt) f.Labels.Add(first);
                        p.Label = t[first].Is("_") ? null : t[first].Text;
                    }
                    if (p.Name != null && r.Self.Contains(p.Name)) continue;
                    if (colon >= stop && r.Functions.Contains("fn") && t[a].Is("pub") && a + 1 < stop) a = t[a + 1].Is("(") && t[a + 1].Match is > 0 and var seen && seen + 1 < stop ? seen + 1 : a + 1; // struct Wrapped(pub Order)
                    if (colon >= stop && r.Functions.Contains("fn")) { p.Name = null; p.TypeStart = a; p.TypeEnd = stop; }
                    break;
                }
                case TypePlace.Space:
                {
                    if (t[a].Kind == TokKind.Word && a + 1 < stop && t[a + 1].Text is not ("." or "[") || t[a].Kind == TokKind.Word && a + 1 < stop && t[a + 1].Is("[") && !t[a + 1].Adjacent)
                    {
                        p.Name = t[a].Text; p.NameAt = a; p.TypeStart = a + 1; p.TypeEnd = stop;
                        // a, b Order: the names before share the type.
                        for (var q = list.Count - 1; q >= 0 && list[q].TypeEnd == 0; q--) { list[q].TypeStart = a + 1; list[q].TypeEnd = stop; }
                    }
                    else if (t[a].Kind == TokKind.Word && a + 1 == stop) { p.Name = t[a].Text; p.NameAt = a; }
                    else { p.TypeStart = a; p.TypeEnd = stop; }
                    break;
                }
                case TypePlace.Before:
                {
                    var k = stop - 1;
                    while (k > a && t[k].Kind == TokKind.Close && t[k].Match > a) k = t[k].Match - 1;
                    while (k > a && t[k].Kind != TokKind.Word) k--;
                    if (t[k].Kind != TokKind.Word) break;
                    p.Name = t[k].Text;
                    p.NameAt = k;
                    while (r.Sigil != null && a + 1 < k && t[a].Text is "public" or "private" or "protected" or "readonly") a++; // public ?Order $order
                    if (k > a && r.TypeBrackets)
                    {
                        if (t[k - 1].Is("]") && t[k - 1].Match >= a) { p.TypeStart = t[k - 1].Match; p.TypeEnd = k; }
                    }
                    else if (k > a && !(t[k - 1].Is(".") || t[k - 1].Is("->"))) { p.TypeStart = a; p.TypeEnd = k; }
                    break;
                }
                default:
                {
                    for (var k = a; k < stop; k++) if (t[k].Kind == TokKind.Word) { p.Name = t[k].Text; p.NameAt = k; break; }
                    if (p.Name != null && r.Self.Contains(p.Name)) continue;
                    break;
                }
            }
            list.Add(p);
        }
        if (r.Typed == TypePlace.Space && list.Count > 0 && list.All(p => p.TypeEnd == 0))
            foreach (var p in list) if (p.NameAt >= 0) { p.TypeStart = p.NameAt; p.TypeEnd = p.NameAt + 1; p.Name = null; }
        if (r.Typed == TypePlace.Before && list.Count == 1 && list[0].Name == "void" && end == start + 1) list.Clear(); // not f(void*)
        return list;
    }

    // ---- signatures ---------------------------------------------------------------------------------------

    private void ReadSignature(Symbol s)
    {
        if (!s.IsUnit || !s.Code.Ranges.TryGetValue(s.Unit, out var ranges)) return;
        var f = s.Code;
        var (start, end) = ranges[0];
        s.RangeEnd = end;
        ReadSignature(f, s, start, end);
    }

    private static readonly HashSet<string> AfterName = new() { "(", "=", ";", "{", ",", ":", ":=", "<-", "=>", "[", "<", "->" };

    private void ReadSignature(CodeFile f, Symbol s, int start, int end)
    {
        var r = f.Rules;
        var t = f.T;
        var at = -1;
        for (var i = start; i < end; i++)
        {
            if (t[i].Kind == TokKind.String && Unquote(t[i].Text) == s.Name && at < 0) { at = i; continue; }
            if (t[i].Kind != TokKind.Word || !r.Comparer.Equals(t[i].Text, s.Name)) continue;
            if (at < 0 || t[at].Kind == TokKind.String) at = i;
            var next = i + 1 < end ? t[i + 1].Text : ";";
            var fits = s.Role == Role.Callable ? next is "(" or "<" or "[" or "=" or "<-" : s.Role == Role.Value ? AfterName.Contains(next) || r.Typed != TypePlace.Before : true;
            if (r.Aliases.Contains(s.Kind) && r.Typed == TypePlace.Before) { at = i; continue; } // typedef struct Order { … } Order;
            if (fits) { at = i; break; }
            if (i > at + 60) break;
        }
        if (at < 0 && s.Role == Role.Callable && s.Name.Length > 0 && !char.IsLetter(s.Name[0]) && s.Name[0] != '_')
            // def [](key), def <=>(other): the name is an operator
            for (var i = start; i + 1 < end; i++)
                if (t[i].Is("def")) { at = i + 1; while (at + 1 < end && !s.Name.StartsWith(t[at].Text, StringComparison.Ordinal)) at++; while (at + 1 < end && !t[at + 1].Is("(") && t[at + 1].Adjacent && t[at + 1].Kind != TokKind.Word) at++; break; }
        // [PAID](bill) { … }: the name is a value
        var computed = start;
        while (r.Family == "javascript" && s.Role == Role.Callable && s.Owner != null && computed < end && (t[computed].Text is "async" or "*" or "static" or "get" or "set" || t[computed].Is("@"))) computed++;
        if (computed + 1 < end && r.Family == "javascript" && s.Role == Role.Callable && s.Owner != null && t[computed].Is("[") && t[computed].Match is > 0 and var named && named + 1 < end && t[named + 1].Is("(")) at = named;
        else computed = -1;
        s.NameAt = at;
        if (r.Family == "javascript" && s.Role == Role.Callable && s.Owner != null && at > start && at + 1 < end && t[at + 1].Is("(")) (s.Getter, s.Setter) = (t[at - 1].Is("get"), t[at - 1].Is("set"));
        if (at >= 0 && computed < 0) f.Declares.Add(at);
        s.Line = at >= 0 ? t[at].Line : s.Line;

        if (r.Receiver.Contains("group") && s.Role == Role.Callable)
            for (var i = start; i + 1 < end && i < at; i++)
                if (r.Functions.Contains(t[i].Text) && t[i + 1].Is("(") && t[i + 1].Match > 0 && t[i + 2].Kind == TokKind.Word && t[i + 1].Match > i + 3)
                { s.ReceiverName = t[i + 2].Text; f.Declares.Add(i + 2); break; }

        var j = at >= 0 ? at + 1 : start;
        if (r.LeadingDot && s.Role == Role.Callable && j + 1 < end && t[j].Text is "?" or "!") j++;
        if (at < 0 && s.Role == Role.Callable) while (j < end && !t[j].Is("(") && !t[j].Is("{")) j++;
        if (s.Role != Role.Value && j < end && t[j].Is(r.GenericOpen))
        {
            var close = t[j].Match > 0 ? t[j].Match : AngleEnd(t, j, end);
            if (close > 0 && close < end)
            {
                s.TypeParameters = ReadTypeParameters(r, t, j + 1, close);
                ReadBounds(r, t, j + 1, close, s.Bounds ??= new());
                j = close + 1;
            }
        }
        // template <class T>, public <T> T get(): the parameters come before the name.
        if (s.TypeParameters == null && s.Role != Role.Value && r.GenericOpen == "<")
            for (var i = start; i < at && i < start + 12; i++)
                if (t[i].Is("<") && (i == start || t[i - 1].Is("template") || t[i - 1].Reserved || r.Functions.Contains(t[i - 1].Text)) && AngleEnd(t, i, at) is > 0 and var c)
                { s.TypeParameters = ReadTypeParameters(r, t, i + 1, c); ReadBounds(r, t, i + 1, c, s.Bounds ??= new()); break; }
        if (s.Role != Role.Value && (s.TypeParameters != null || s.Owner?.TypeParameters != null || s.Role == Role.Callable)) ReadWhere(r, t, j, end, s.Bounds ??= new());
        if (s.Bounds?.Count == 0) s.Bounds = null;

        if (s.Role == Role.Type)
        {
            // class Order private (by: User), class Order internal constructor(by: User)
            if (r.ImplicitSelf && r.Declare.Contains("val"))
            {
                var past = j;
                while (past < end && (t[past].Text is "private" or "protected" or "internal" or "constructor" or "public" && t[past].Kind == TokKind.Word || t[past].Is("[") && past > j && t[past].Match > past)) past = t[past].Match > past ? t[past].Match + 1 : past + 1;
                if (past > j && past < end && t[past].Is("(")) j = past;
            }
            if (j < end && t[j].Is("(") && t[j].Match > 0 && t[j].Match < f.T.Length && !r.Inherit.Contains("(") && !r.Aliases.Contains(s.Kind))
                s.Parameters = ReadParameters(f, t, j + 1, t[j].Match);
            s.BodyAt = j;
            return;
        }

        // name = function (…), name = (…) => …, name <- function(…)
        var k = j;
        if (k < end && t[k].Is(r.Annotation) && r.Typed == TypePlace.After && (s.Role == Role.Value || r.AssignedFields && !t[at + 1].Is("(")))
        {
            s.TypeStart = k + 1;
            while (k < end && !t[k].Is("=") && t[k].Kind != TokKind.End && !(t[k].NewLine && r.LineEnds && k > j + 1 && !t[k - 1].Is("|"))) k = t[k].Match > k ? t[k].Match + 1 : k + 1;
            s.TypeEnd = Math.Min(k, end);
        }
        if (k < end && r.Assign.Contains(t[k].Text))
        {
            var v = k + 1;
            while (v < end && t[v].Is("async")) v++;
            if (v < end && r.Functions.Contains(t[v].Text) || v < end && t[v].Is("(") && t[v].Match > 0 && t[v].Match + 1 < end && (r.Lambda.Contains(t[t[v].Match + 1].Text) || t[t[v].Match + 1].Is(":") && r.Lambda.Contains("=>")) && r.Lambda.Count > 0
                || v + 1 < end && t[v].Name && t[v + 1].Is("=>") && r.Lambda.Contains("=>"))
            {
                s.Role = Role.Callable;
                s.TypeStart = s.TypeEnd = 0;
                if (r.Functions.Contains(t[v].Text)) { v++; while (v < end && (t[v].Is("*") || t[v].Name)) v++; }
                if (v < end && t[v].Is("(") && t[v].Match > 0)
                {
                    s.Parameters = ReadParameters(f, t, v + 1, t[v].Match);
                    ReadReturn(s, r, t, t[v].Match + 1, end);
                }
                else if (v < end && t[v].Name) { s.Parameters = new List<Parameter> { new() { Name = t[v].Text, NameAt = v } }; s.BodyAt = v + 1; }
                return;
            }
        }

        if (s.Role == Role.Callable)
        {
            var open = j;
            if (at >= 0 && r.Commands && !(open < end && t[open].Is("(")))
            {
                // PowerShell: function Pay { param([Order]$order) … }
                for (var i = at; i < end && i < at + 200; i++)
                    if (t[i].Is("param") && i + 1 < end && t[i + 1].Is("(") && t[i + 1].Match > 0) { s.Parameters = ReadParameters(f, t, i + 2, t[i + 1].Match); break; }
            }
            if (open < end && t[open].Is("(") && t[open].Match > 0 && t[open].Match < f.T.Length)
            {
                s.Parameters ??= ReadParameters(f, t, open + 1, t[open].Match);
                // def show(self, x) outside a class: self is passed like any other.
                if (s.Owner == null && r.Self.Count > 0 && r.Functions.Contains("lambda") && t[open + 1].Kind == TokKind.Word && r.Self.Contains(t[open + 1].Text))
                    s.Parameters.Insert(0, new Parameter { Name = t[open + 1].Text, NameAt = open + 1 });
                var after = t[open].Match + 1;
                while (after < end && t[after].Is("(") && t[after].Match > 0 && r.Typed == TypePlace.After && r.Lambda.Contains("=>") && r.GenericOpen == "[")
                {
                    s.Parameters.AddRange(ReadParameters(f, t, after + 1, t[after].Match));
                    after = t[after].Match + 1;
                }
                ReadReturn(s, r, t, after, end);
            }
            else ReadReturn(s, r, t, open, end);
            if (r.Typed == TypePlace.Before && s.TypeEnd == 0 && at > start) BackType(r, t, start, at, s);
            return;
        }

        if (r.LeadingDot && s.Owner is { IsEnum: true } && j < end && t[j].Is("(") && t[j].Match > 0) s.Parameters ??= ReadPayload(f, t, j);
        var more = new List<int>(); // a, b Order   Order a, b;
        if (r.Typed == TypePlace.Before && at > start)
        {
            var typeEnd = at;
            while (typeEnd > start && t[typeEnd - 1].Text is "get" or "set" && t[typeEnd - 1].Kind == TokKind.Word && r.Words.Contains("covariant")) typeEnd--; // Dart: Order get last
            BackType(r, t, start, typeEnd, s);
            for (var q = j; q < end && t[q].Kind != TokKind.End && s.Kind != "constant"; q = t[q].Match > q ? t[q].Match + 1 : q + 1)
                if (t[q].Is(",") && q + 2 < end && t[q + 1].Name && t[q + 2].Text is "," or ";" or "=") more.Add(q + 1);
        }
        else if (r.Typed == TypePlace.Space && at >= 0)
        {
            while (j + 1 < end && t[j].Is(",") && t[j + 1].Kind == TokKind.Word) { more.Add(j + 1); j += 2; }
            if (j < end && !t[j].Is("=") && !t[j].NewLine && t[j].Kind != TokKind.End)
            {
                s.TypeStart = j;
                while (j < end && !t[j].Is("=") && t[j].Kind is not (TokKind.End or TokKind.String) && !t[j].NewLine) j = t[j].Match > j ? t[j].Match + 1 : j + 1;
                s.TypeEnd = j;
            }
        }
        else if (r.Typed == TypePlace.None && at >= 0 && !r.Commands)
            while (j + 1 < end && t[j].Is(",") && t[j + 1].Name) { more.Add(j + 1); j += 2; }
        if (r.Declare.Contains("const") && at > start && r.FileModules && r.Require.Count > 0)
            // const a = …, b = …
            for (var q = at + 1; q + 2 < end && t[q].Kind != TokKind.End; q = t[q].Match > q ? t[q].Match + 1 : q + 1)
                if (t[q].Is(",") && t[q + 1].Name && t[q + 2].Is("=")) more.Add(q + 1);
        foreach (var q in more)
        {
            var twin = AddSmall(f, s.Unit, t[q].Text, s.Owner, Role.Value, q, s.Kind);
            f.Declares.Add(q);
            (twin.TypeStart, twin.TypeEnd) = (s.TypeStart, s.TypeEnd);
        }
    }

    /// <summary>What a case of an enum holds: case card(Card, limit: Int).</summary>
    private static List<Parameter> ReadPayload(CodeFile f, Tok[] t, int open)
    {
        var list = new List<Parameter>();
        foreach (var (a, b) in SplitCommas(t, open + 1, t[open].Match))
        {
            var p = new Parameter { TypeStart = a, TypeEnd = b };
            var colon = a;
            while (colon < b && colon < a + 3 && t[colon].Kind == TokKind.Word) colon++;
            if (colon > a && colon < b && t[colon].Is(":"))
            {
                p.TypeStart = colon + 1;
                p.Label = t[a].Is("_") ? null : t[a].Text;
                for (var k = a; k < colon; k++) f.Labels.Add(k);
            }
            for (var k = p.TypeStart; k < b; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
                if (t[k].Is("=")) { p.Optional = true; p.TypeEnd = k; break; }
            list.Add(p);
        }
        return list;
    }

    /// <summary>What type parameters must be: [T: Order], T extends Order, where T : Order.</summary>
    private static void ReadBounds(ResolveRules r, Tok[] t, int i, int end, List<(string, int, int)> into)
    {
        foreach (var (a, b) in SplitCommas(t, i, end))
        {
            var k = a;
            while (k < b && (t[k].Kind != TokKind.Word || TypeModifiers.Contains(t[k].Text) && k + 1 < b && t[k + 1].Kind == TokKind.Word)) k++;
            if (k + 2 > b - 1 + 1 || k + 1 >= b) continue;
            var by = t[k + 1].Text;
            if (by is ":" or "extends" or "<:" && k + 2 < b) into.Add((t[k].Text, k + 2, b));
            else if (r.Typed == TypePlace.Space && !t[k + 1].Is("any")) into.Add((t[k].Text, k + 1, b));
        }
    }

    /// <summary>The bound a declaration gives one of its type parameters.</summary>
    internal Ty? BoundOf(Symbol s, string name)
    {
        if (s.Bounds == null) return null;
        Ty? found = null;
        foreach (var (n, start, end) in s.Bounds)
            if (n == name) found = Ty.Merge(found, ReadBound(new Scope(this, s.Code, s.Unit) { Self = s.Role == Role.Type ? s : s.Owner, Function = s.Role == Role.Callable ? s : null }, start, end));
        return found;
    }

    /// <summary>extension Box where T: Order { … }</summary>
    internal Ty? HeaderBound(Scope sc, int start, int end, string name)
    {
        var list = new List<(string Name, int Start, int End)>();
        ReadWhere(sc.File.Rules, sc.File.T, start, end, list);
        Ty? found = null;
        foreach (var (n, a, b) in list) if (n == name) found = Ty.Merge(found, ReadBound(sc, a, b));
        return found;
    }

    /// <summary>Order &amp; Payable, Order + Payable: all of them.</summary>
    private Ty? ReadBound(Scope sc, int i, int end)
    {
        var quiet = new Scope(this, sc.File, sc.Unit) { Self = sc.Self, Function = sc.Function };
        Ty? all = null;
        while (i < end)
        {
            var before = i;
            if (sc.File.T[i].Text is "+" or "&" or "?" or "some" or "any") { i++; continue; }
            var one = ReadType(quiet, sc.File.T, ref i, end);
            if (one is { Of.Length: > 0 }) all = all == null ? one : all with { Of = all.Of.Concat(one.Of).Distinct().ToArray() };
            if (i == before) i++;
        }
        return all?.Instance;
    }

    /// <summary>The where that follows a declaration's header, up to its body.</summary>
    private static void ReadWhere(ResolveRules r, Tok[] t, int i, int end, List<(string, int, int)> into)
    {
        for (var stop = Math.Min(end, i + 200); i < stop && !t[i].Is("{") && t[i].Kind != TokKind.End && !t[i].Is("=>"); i = t[i].Match > i ? t[i].Match + 1 : i + 1)
        {
            if (!t[i].Is("where") || t[i].Kind != TokKind.Word) continue;
            var from = ++i;
            while (i < stop && !t[i].Is("{") && t[i].Kind != TokKind.End && !t[i].Is("=>") && !t[i].Is("where") && !(t[i].Is("=") && r.LineEnds)) i = t[i].Match > i && !t[i].Is("{") ? t[i].Match + 1 : i + 1;
            ReadBounds(r, t, from, i, into);
            i--;
        }
    }

    private static List<string> ReadTypeParameters(ResolveRules r, Tok[] t, int i, int end)
    {
        var names = new List<string>();
        foreach (var (a, b) in SplitCommas(t, i, end))
            for (var k = a; k < b; k++)
                if (t[k].Kind == TokKind.Word && !TypeModifiers.Contains(t[k].Text) && !(t[k].Reserved && t[k].Text.Length > 1)) { names.Add(t[k].Text); break; }
        return names;
    }

    private static void ReadReturn(Symbol s, ResolveRules r, Tok[] t, int i, int end)
    {
        // Words between the parameters and the return type: throws, async, const, override…
        while (i < end && t[i].Kind == TokKind.Word && t[i].Text is "throws" or "async" or "rethrows" or "const" or "noexcept" or "override") i++;
        if (i < end && r.Returns.Contains(t[i].Text) && !(t[i].Is(":") && r.Typed == TypePlace.Before && !r.Holes.Any()))
        {
            s.TypeStart = i + 1;
            for (i++; i < end; i = t[i].Match > i ? t[i].Match + 1 : i + 1)
                if (t[i].Text is "{" && i > s.TypeStart || t[i].Text is "=" or "=>" or "where" or ":" || t[i].Kind == TokKind.End || t[i].NewLine && r.LineEnds && i > s.TypeStart) break;
            s.TypeEnd = i;
        }
        else if (r.Typed == TypePlace.Space && i < end && !t[i].Is("{") && !t[i].NewLine && t[i].Kind != TokKind.End)
        {
            s.TypeStart = i;
            for (; i < end; i = t[i].Match > i ? t[i].Match + 1 : i + 1) if (t[i].Is("{") && t[i].Match != i + 1 || t[i].Kind == TokKind.End || t[i].NewLine) break;
            s.TypeEnd = i;
        }
        s.BodyAt = i;
    }

    /// <summary>C: the name in int (*pay)(struct bill *bill), a pointer to a function.</summary>
    private static bool IsPointerName(ResolveRules r, Tok[] t, int at)
        => r.Include.Count > 0 && at > 1 && at + 2 < t.Length && t[at].Name && t[at - 1].Is("*") && t[at - 2].Is("(") && t[at - 2].Match == at + 1 && t[at + 2].Is("(") && t[at + 2].Match > 0;

    private static void BackType(ResolveRules r, Tok[] t, int start, int at, Symbol s)
    {
        var k = at - 1;
        while (k > start && t[k].Text is "::" or "." && t[k - 1].Kind is TokKind.Word) k -= 2;
        while (k > start && t[k].Text is "::" or "." && t[k - 1].Is(">")) { k = BackAngle(t, k - 1, start) - 2; }
        var end = k + 1;
        if (r.TypeBrackets && t[k].Is("]") && t[k].Match >= start) { s.TypeStart = t[k].Match; s.TypeEnd = end; return; }
        while (k >= start && (t[k].Kind == TokKind.Punct && t[k].Text is "*" or "&" or "?" or "&&" or "!" || t[k].Kind == TokKind.Close && t[k].Text is "]" && t[k].Match >= start)) k = t[k].Kind == TokKind.Close ? t[k].Match - 1 : k - 1;
        if (k < start) return;
        if (t[k].Is(">")) { k = BackAngle(t, k, start) - 1; if (k < start) return; }
        else if (t[k].Is(")") && t[k].Match >= start) { s.TypeStart = t[k].Match; s.TypeEnd = end; return; }
        if (t[k].Kind != TokKind.Word || r.Functions.Contains(t[k].Text) || Walker.NotTypes.Contains(t[k].Text)) return;
        while (k - 2 >= start && t[k - 1].Text is "." or "::" or "\\" && t[k - 2].Kind == TokKind.Word) k -= 2;
        if (k - 1 >= start && t[k - 1].Is("\\")) k--;
        s.TypeStart = k;
        s.TypeEnd = end;
    }

    private static int BackAngle(Tok[] t, int k, int start)
    {
        var d = 0;
        for (; k >= start; k--)
        {
            if (t[k].Is(">")) d++;
            else if (t[k].Is("<") && --d == 0) return k;
        }
        return start;
    }

    // ---- small members --------------------------------------------------------------------------------------

    /// <summary>class Order(val total: Int, by: User): total is a member, by is only there while an order is made.</summary>
    private static bool IsField(Symbol s, Parameter p)
    {
        var r = s.Code.Rules;
        if (!r.ImplicitSelf || !r.Declare.Contains("val")) return true;
        var t = s.Code.T;
        for (var k = p.NameAt - 1; k > 0 && t[k].Kind != TokKind.Open && !t[k].Is(","); k--) if (t[k].Text is "val" or "var") return true;
        return r.Matches && s.NameAt >= 2 && (Says(s, "case") || s.Kind == "enum");
    }

    private void FindSmallMembers(Symbol s)
    {
        if (!s.IsUnit || s.IsFile) return;
        var f = s.Code;
        var r = f.Rules;
        if (s.Role == Role.Type)
        {
            if (s.Parameters != null)
                foreach (var p in s.Parameters)
                    if (p.Name != null && p.NameAt >= 0 && (s.Members == null || !s.Members.ContainsKey(p.Name)))
                    {
                        var m = AddSmall(f, s.Unit, p.Name, s, Role.Value, p.NameAt, "field");
                        m.Inner = !IsField(s, p);
                        (m.TypeStart, m.TypeEnd) = (p.TypeStart, p.TypeEnd);
                    }
            foreach (var unit in s.Units)
            {
                var file = _files.Count == 1 || f.Ranges.ContainsKey(unit) ? f : _files.FirstOrDefault(x => x.Ranges.ContainsKey(unit)) ?? f;
                if (!file.Ranges.TryGetValue(unit, out var ranges)) continue;
                if (s.IsEnum) { ReadConstants(file, s, unit, ranges); foreach (var c in unit.Children) if (c.Name.StartsWith('(') && r.Enums.Contains(c.Kind) && file.Ranges.TryGetValue(c, out var inner)) ReadConstants(file, s, c, inner, whole: true); continue; }
                ReadBody(file, s, unit, ranges);
            }
            return;
        }
        if (s.Role == Role.Value && f.Rules.Typed == TypePlace.After) ReadTypeLiteral(f, s, s.Unit);
        if (s.IsConstructor && s.Owner != null && s.Parameters != null)
            foreach (var p in s.Parameters)
            {
                // constructor(private repo: Repo), __construct(private Repo $repo): the parameter is a field too.
                if (p.Name == null || p.NameAt < 2) continue;
                var visible = false;
                for (var k = p.NameAt - 1; k > p.NameAt - 5 && k > 0 && f.T[k].Kind != TokKind.Open && !f.T[k].Is(","); k--) visible |= f.T[k].Text is "private" or "public" or "protected" or "readonly";
                if (!visible) continue;
                var m = AddSmall(f, s.Unit, p.Name, s.Owner, Role.Value, p.NameAt, "field");
                if (m.TypeEnd == 0) (m.TypeStart, m.TypeEnd) = (p.TypeStart, p.TypeEnd);
            }
        if (!r.AssignedFields) return;
        if (s.Role == Role.Callable)
        {
            // self.x = … in a method; this.x = … in a constructor function.
            var owner = s.Owner ?? (r.New.Count > 0 && r.Prototype.Count > 0 ? s : null);
            if (owner != null && f.Ranges.TryGetValue(s.Unit, out var ranges))
                foreach (var (a, b) in ranges) FindAssignedFields(f, owner, s.Unit, a, b);
        }
        else if (s.NameAt >= 0 && f.Ranges.TryGetValue(s.Unit, out var ranges)) ReadObject(f, s, ranges[0].End);
    }

    private void FindAssignedFields(CodeFile f, Symbol owner, ParsedUnit home, int a, int b)
    {
        var r = f.Rules;
        var t = f.T;
        for (var i = a; i + 1 < b; i++)
        {
            int at;
            if (t[i].Kind == TokKind.Word && r.Self.Contains(t[i].Text) && r.Member.Contains(t[i + 1].Text) && i + 3 < b && t[i + 2].Kind == TokKind.Word) at = i + 2;
            else continue;
            var next = t[at + 1];
            var annotated = r.Typed == TypePlace.After && next.Is(":") && !r.Prototype.Any();
            if (next.Text is "=" or "<-" or "||=" or "??=" || annotated)
            {
                var name = t[at].Text;
                if (owner.Members != null && owner.Members.ContainsKey(name)) continue;
                var m = AddSmall(f, home, name, owner, Role.Value, at, "field");
                if (annotated) { m.TypeStart = at + 2; m.TypeEnd = Until(t, at + 2, b); }
            }
        }
    }

    private static int Until(Tok[] t, int i, int end)
    {
        while (i < end && !t[i].Is("=") && t[i].Kind != TokKind.End && !t[i].Is(",")) i = t[i].Match > i ? t[i].Match + 1 : i + 1;
        return Math.Min(i, end);
    }

    private void ReadConstants(CodeFile f, Symbol s, ParsedUnit unit, List<(int Start, int End)> ranges, bool whole = false)
    {
        var t = f.T;
        var (i, end) = ranges[0];
        if (!whole)
        {
            i = Math.Max(i, s.NameAt);
            while (i < end && !t[i].Is("{")) i++;
            if (i >= end) return;
            end = t[i].Match > 0 ? t[i].Match : end;
            i++;
        }
        var expect = true;
        var cases = f.Rules.LeadingDot; // Swift writes case before them, and its enums have other members too
        for (; i < end; i++)
        {
            if (f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)] != unit) continue;
            if (t[i].Kind == TokKind.End && !f.Rules.LineEnds) break;
            if (cases && t[i].NewLine && !t[i].Is("case") && !t[i - 1].Is(",")) expect = false;
            if (t[i].Is(",") || t[i].Is("case") || !cases && t[i].NewLine && t[i].Kind == TokKind.Word && f.Rules.LineEnds) expect = true;
            if (t[i].Kind == TokKind.Open && t[i].Match > i) { i = t[i].Match; continue; }
            if (t[i].Is("@") || t[i].Is("#")) { i++; if (i < end && t[i].Is("[")) i = Math.Max(i, t[i].Match); continue; }
            if (!expect || !t[i].Name) continue;
            var m = AddSmall(f, unit, t[i].Text, s, Role.Value, i, "constant");
            m.Declared ??= Ty.Is(s);
            if (f.Rules.LeadingDot && i + 1 < end && t[i + 1].Is("(") && t[i + 1].Match > 0) m.Parameters ??= ReadPayload(f, t, i + 1);
            if (f.Rules.Patterns == "bare" && !cases && i + 1 < end && t[i + 1].Kind == TokKind.Open && t[i + 1].Match > 0) m.Parameters ??= ReadParameters(f, t, i + 2, t[i + 1].Match); // Rust: Paid(Bill), Sent { to: Ticket }
            if (f.Rules.OpenEnums) { Put(FamilyOf(f).Top, m.Name, m); Put(f.Top, m.Name, m); }
            f.Declares.Add(i);
            expect = false;
        }
    }

    /// <summary>Fields and one-line methods in a type's own text (what is left when its member units are taken out).</summary>
    private void ReadBody(CodeFile f, Symbol s, ParsedUnit unit, List<(int Start, int End)> ranges)
    {
        var r = f.Rules;
        var t = f.T;
        var i = Math.Max(ranges[0].Start, s.Unit == unit ? s.NameAt : ranges[0].Start);
        if (r.Aliases.Contains(s.Kind) && r.Typed == TypePlace.Before)
        {
            // typedef struct order { … } Order; the tag is a second name for it.
            for (i = ranges[0].Start; i < s.NameAt && !t[i].Is("{"); i++)
                if (i > 0 && t[i].Name && t[i - 1].Text is "struct" or "union" or "enum" && !r.Comparer.Equals(t[i].Text, s.Name))
                    AddSmall(f, unit, t[i].Text, null, Role.Type, i, "struct").AliasOf = Ty.Is(s);
            if (i >= s.NameAt) return;
        }
        // R6Class("Order", list(pay = function(…) …)): members are functions named inside calls.
        if (r.Typed == TypePlace.None && r.Lambda.Contains("fn"))
        {
            foreach (var (a, b) in ranges)
                for (var k = Math.Max(a, s.NameAt + 1); k + 2 < b; k++)
                    if (t[k].Name && t[k + 1].Is("=") && !(k > 0 && r.Member.Contains(t[k - 1].Text)))
                    {
                        var fn = r.Functions.Contains(t[k + 2].Text);
                        if (!fn && !(t[k - 1].Text is "(" or ",")) continue;
                        if (t[k].Text is "public" or "private" or "active" or "inherit" or "contains" or "representation" or "slots") continue;
                        var m = AddSmall(f, unit, t[k].Text, s, fn ? Role.Callable : Role.Value, k, fn ? "method" : "field");
                        f.Declares.Add(k);
                        if (fn && t[k + 3].Is("(") && t[k + 3].Match > 0) { m.Parameters ??= ReadParameters(f, t, k + 4, t[k + 3].Match); FindAssignedFields(f, s, unit, k, b); }
                    }
            return;
        }
        while (i < ranges[0].End && !t[i].Is("{") && !(r.Words.Contains("end") && t[i].NewLine && i > s.NameAt)) i = t[i].Is("(") && t[i].Match > i ? t[i].Match + 1 : i + 1;
        if (i >= t.Length) return;
        var stop = t[i].Is("{") && t[i].Match > 0 ? t[i].Match : ranges[^1].End;
        if (!t[i].Is("{") && !r.Words.Contains("end")) return;
        if (t[i].Is("{")) i++;
        ReadFields(f, s, unit, i, stop);
        if (r.Aliases.Contains(s.Kind) && r.Typed == TypePlace.After && r.Declare.Contains("const"))
            // type Shape = { width: number } | Readonly<{ radius: number }>
            for (i = stop + 1; i < ranges[^1].End && t[i].Kind != TokKind.End; i++)
            {
                if (t[i].Match <= i) continue;
                if (t[i].Is("{") && (t[i - 1].Text is "|" or "&" || t[i - 1].Is("<") && r.Wrappers.Contains(t[i - 2].Text)) && !(t[i].Match + 1 < t.Length && t[t[i].Match + 1].Is("["))) ReadFields(f, s, unit, i + 1, t[i].Match);
                i = t[i].Match;
            }
        if (r.AssignedFields) foreach (var (a, b) in ranges) FindAssignedFields(f, s, unit, a, b);
    }

    private void ReadFields(CodeFile f, Symbol s, ParsedUnit unit, int i, int stop)
    {
        var r = f.Rules;
        var t = f.T;
        while (i < stop)
        {
            if (f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)] != unit) { i++; continue; }
            if (r.Typed == TypePlace.Before && t[i].Text is "struct" or "union" or "enum" && t[i].Kind == TokKind.Word)
            {
                // union { int count; char *text; } u;   the fields belong to u, or to the outer type without a name
                var open = i + 1;
                while (open < stop && open < i + 4 && t[open].Kind == TokKind.Word) open++;
                if (open < stop && t[open].Is("{") && t[open].Match > 0)
                {
                    var after = t[open].Match + 1;
                    while (after < stop && t[after].Is("*")) after++;
                    var holder = s;
                    if (after < stop && t[after].Kind == TokKind.Word)
                    {
                        holder = AddSmall(f, unit, t[after].Text, s, Role.Value, after, "field");
                        f.Declares.Add(after);
                        holder.Members ??= new Dictionary<string, List<Symbol>>(r.Comparer);
                    }
                    if (!t[i].Is("enum")) ReadFields(f, holder, unit, open + 1, t[open].Match);
                    i = after;
                    while (i < stop && t[i].Kind != TokKind.End) i++;
                    i++;
                    continue;
                }
            }
            // One declaration: up to ';', ',' or a line end, or a body.
            var b = i;
            var bodied = false;
            while (b < stop && f.UnitAt[Math.Min(t[b].Line, f.UnitAt.Length - 1)] == unit)
            {
                if (t[b].Kind == TokKind.End || t[b].Is(",") && r.Typed == TypePlace.After && !r.AssignDeclares) break;
                if (b > i && t[b].NewLine && (r.LineEnds || r.Typed == TypePlace.After) && !t[b].Is("{") && !t[b - 1].Is(",") && !t[b - 1].Is("=")) break;
                if (t[b].Kind == TokKind.Open && t[b].Match > b)
                {
                    if (t[b].Is("{") && b > i) { b = t[b].Match + 1; bodied = true; break; }
                    b = t[b].Match + 1;
                    continue;
                }
                if (t[b].Is("<") && AngleEnd(t, b, stop) is > 0 and var close) { b = close + 1; continue; }
                b++;
            }
            if (b > i) ReadBodyLine(f, s, unit, i, Math.Min(b, stop), bodied);
            i = Math.Max(b, i + 1);
            if (i < stop && (t[i].Kind == TokKind.End || t[i].Is(","))) i++;
        }
    }

    /// <summary>{ order: Order; (e: 'pay', order: Order): void }: the types it names are used where it is written.</summary>
    private void TypesInside(Scope sc, Tok[] t, int i, int end)
    {
        while (i < end)
        {
            if (t[i].Is(":") && i + 1 < end) { var k = i + 1; ReadType(sc, t, ref k, end, true); i = Math.Max(k, i + 1); }
            else if (t[i].Is("(") && t[i].Match > i) { TypesInside(sc, t, i + 1, t[i].Match); i = t[i].Match + 1; }
            else i++;
        }
    }

    /// <summary>The types without a name in a file, by their '{'.</summary>
    private readonly Dictionary<(CodeFile, int), Symbol> _literals = new();

    /// <summary>function Card({ total }: { total: number }), useState&lt;{ open: boolean }&gt;(…)</summary>
    private void FindTypeLiterals(CodeFile f)
    {
        if (f.Rules.Typed != TypePlace.After || !f.Rules.Declare.Contains("const")) return;
        var t = f.T;
        var typed = new HashSet<int>();
        foreach (var s in f.SymbolOf.Values)
            foreach (var p in s.Parameters ?? new List<Parameter>())
                for (var k = p.TypeStart; k < p.TypeEnd; k = t[k].Match > k ? t[k].Match + 1 : k + 1) if (t[k].Is("{")) typed.Add(k);
        var around = new Stack<int>();
        for (var i = 2; i < t.Length; i++)
        {
            while (around.Count > 0 && t[around.Peek()].Match <= i) around.Pop();
            if (t[i].Kind == TokKind.Open && t[i].Match > i) around.Push(i);
            // memo(function Row(props: { order: Order }) …)
            if (t[i].Is("{") && i > 3 && t[i - 1].Is(":") && (t[i - 2].Is("?") ? i - 3 : i - 2) is var named && t[named].Name && t[named - 1].Text is "(" or "," && around.Skip(1).FirstOrDefault(-1) is >= 0 and var outer && t[outer].Is("(")) typed.Add(i);
            if (!t[i].Is("{") || t[i].Match < i + 2 || !(typed.Contains(i) || t[i - 1].Is(":") && t[i - 2].Is("}") || t[i - 1].Is("<") && t[i - 1].Adjacent && t[i - 2].Name)) continue;
            if (t[i + 1].Kind != TokKind.Word || !(t[i + 2].Text is ":" or "?" || t[i + 1].Is("readonly"))) continue;
            var unit = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
            var s = new Symbol { Name = unit.Parent == null ? "type" : unit.Name, Kind = "type", Role = Role.Type, Unit = unit, Code = f, Line = t[i].Line, StandsAt = i, Members = new Dictionary<string, List<Symbol>>(f.Rules.Comparer) };
            s.Units.Add(unit);
            Symbols.Add(s);
            _literals[(f, i)] = s;
            ReadFields(f, s, unit, i + 1, t[i].Match);
        }
    }

    /// <summary>range: { from: Money; to: Money }: a type without a name, whose members are reached through this one.</summary>
    private void ReadTypeLiteral(CodeFile f, Symbol s, ParsedUnit unit)
    {
        var t = f.T;
        if (!f.Rules.Declare.Contains("const") || s.TypeEnd <= s.TypeStart || s.Members != null) return;
        var open = s.TypeStart;
        while (open + 2 < s.TypeEnd && t[open].Text is "null" or "undefined" && t[open + 1].Is("|")) open += 2;
        if (!t[open].Is("{") || t[open].Match <= open) return;
        var close = t[open].Match;
        if (close + 1 < s.TypeEnd && t[close + 1].Is("[")) return;
        s.Members = new Dictionary<string, List<Symbol>>(f.Rules.Comparer);
        ReadFields(f, s, unit, open + 1, close);
    }

    private void ReadBodyLine(CodeFile f, Symbol s, ParsedUnit unit, int a, int b, bool bodied)
    {
        var r = f.Rules;
        var t = f.T;
        if (r.Mixin.Contains(t[a].Text) || t[a].Is("friend")) return;
        while (a < b && (t[a].Is("#") || t[a].Is("@") || t[a].Is("[") && r.Typed == TypePlace.Before))
        {
            if (t[a].Is("[")) { a = t[a].Match > 0 ? t[a].Match + 1 : a + 1; continue; }
            a++;
            if (a < b && t[a].Is("[") && t[a].Match > 0) a = t[a].Match + 1;
            else { a++; if (a < b && t[a].Is("(") && t[a].Match > 0) a = t[a].Match + 1; }
        }
        for (var k = a; k < b && r.Include.Count > 0; k++)
        {
            if (!IsPointerName(r, t, k)) continue;
            var m = AddSmall(f, unit, t[k].Text, s, Role.Value, k, "field");
            f.Declares.Add(k);
            (m.TypeStart, m.TypeEnd) = (a, t[k + 2].Match + 1);
            return;
        }
        // A name with a parameter list, or a name with a type.
        for (var k = a; k < b; k++)
        {
            if (t[k].Is("=") || t[k].Is("{")) break;
            if (!t[k].Name || k + 1 >= b || !t[k + 1].Is("(") || t[k + 1].Match < 0 || t[k + 1].Match >= f.T.Length) continue;
            if (!(bodied || r.Typed is TypePlace.Before && k > a || r.Typed == TypePlace.After && t[k + 1].Match + 1 < f.T.Length && r.Returns.Contains(t[t[k + 1].Match + 1].Text))) break;
            var m = AddSmall(f, unit, t[k].Text, s, Role.Callable, k, "method");
            f.Declares.Add(k);
            m.IsConstructor |= m.Name == s.Name;
            m.Parameters ??= ReadParameters(f, t, k + 2, t[k + 1].Match);
            if (m.TypeEnd == 0)
            {
                ReadReturn(m, r, t, t[k + 1].Match + 1, b);
                if (r.Typed == TypePlace.Before && k > a) BackType(r, t, a, k, m);
            }
            if (r.AssignedFields) FindAssignedFields(f, s, unit, t[k + 1].Match, b);
            return;
        }
        switch (r.Typed)
        {
            case TypePlace.After:
            {
                var k = a;
                while (k < b && t[k].Kind == TokKind.Word && k + 1 < b && t[k + 1].Kind == TokKind.Word) k++;
                if (k >= b || !t[k].Name && !(r.Family == "javascript" && t[k].Kind == TokKind.Word && k + 1 < b && t[k + 1].Text is ":" or "?")) return;
                var c = k + 1;
                while (c < b && t[c].Text is "?" or "!") c++;
                var typed = c < b && t[c].Is(":");
                if (!typed && !(c < b && t[c].Is("=") && (r.AssignDeclares || r.Family == "javascript" && s.Role == Role.Type))) return;
                var m = AddSmall(f, unit, t[k].Text, s, Role.Value, k, "field");
                f.Declares.Add(k);
                if (typed && m.TypeEnd == 0) { m.TypeStart = c + 1; m.TypeEnd = Until(t, c + 1, b); }
                ReadTypeLiteral(f, m, unit);
                break;
            }
            case TypePlace.Before:
            {
                var stop = Until(t, a, b);
                var k = stop - 1;
                while (k > a && t[k].Kind == TokKind.Close && t[k].Match > a) k = t[k].Match - 1;
                if (k <= a || !t[k].Name || bodied && !r.ImplicitSelf) return;
                var m = AddSmall(f, unit, t[k].Text, s, Role.Value, k, "field");
                f.Declares.Add(k);
                if (m.TypeEnd == 0) BackType(r, t, a, k, m);
                // int high, *low;
                for (; stop + 1 < b && t[stop].Is(","); stop++)
                {
                    while (stop + 2 < b && t[stop + 1].Is("*")) stop++;
                    if (!t[++stop].Name) break;
                    var twin = AddSmall(f, unit, t[stop].Text, s, Role.Value, stop, "field");
                    f.Declares.Add(stop);
                    (twin.TypeStart, twin.TypeEnd) = (m.TypeStart, m.TypeEnd);
                    while (stop + 2 < b && t[stop + 1].Is("[") && t[stop + 1].Match > 0) stop = t[stop + 1].Match;
                }
                break;
            }
            case TypePlace.Space:
            {
                var names = new List<int>();
                var k = a;
                while (k < b && t[k].Name) { names.Add(k); if (k + 1 < b && t[k + 1].Is(",")) k += 2; else { k++; break; } }
                if (k >= b) return;
                foreach (var n in names)
                {
                    var m = AddSmall(f, unit, t[n].Text, s, Role.Value, n, "field");
                    f.Declares.Add(n);
                    if (m.TypeEnd == 0) (m.TypeStart, m.TypeEnd) = (k, b);
                }
                break;
            }
            default:
                if (a + 1 < b && t[a].Name && t[a + 1].Is("=") && r.AssignDeclares) AddSmall(f, unit, t[a].Text, s, Role.Value, a, "field");
                break;
        }
    }

    /// <summary>const { naming, globals: { es6 } } = something: names of the file, unless they are imports.</summary>
    private void FindTopPatterns(CodeFile f)
    {
        var t = f.T;
        if (!f.Rules.Declare.Contains("const") || !f.Ranges.TryGetValue(f.Parsed.Root, out var ranges)) return;
        foreach (var (a, b) in ranges)
            for (var i = a; i + 2 < b; i++)
            {
                if (t[i].Is("{") && t[i].Match > i) { i = t[i].Match; continue; }
                if (t[i].Kind != TokKind.Word || !f.Rules.Declare.Contains(t[i].Text) || !(t[i].NewLine || i == a || t[i - 1].Kind == TokKind.End || t[i - 1].Is("export")) || t[i + 1].Text is not ("{" or "[") || t[i + 1].Match < 0) continue;
                var close = t[i + 1].Match;
                for (var k = i + 2; k < close; k++)
                {
                    if (!t[k].Name || t[k + 1].Is(":") || t[k - 1].Is("=") || t[k - 1].Is(".") || f.Imports.ContainsKey(t[k].Text) || f.Top.ContainsKey(t[k].Text)) continue;
                    AddSmall(f, f.Parsed.Root, t[k].Text, null, Role.Value, k, "variable");
                }
                i = close;
            }
    }

    /// <summary>const api = { pay(order) {…}, repo: new Repo() }: the object's keys are members.</summary>
    private void ReadObject(CodeFile f, Symbol s, int end)
    {
        var t = f.T;
        var i = s.NameAt + 1;
        while (i < end && !f.Rules.Assign.Contains(t[i].Text)) i = t[i].Match > i ? t[i].Match + 1 : i + 1;
        if (i + 1 >= end || !t[i + 1].Is("{") || t[i + 1].Match < 0) return;
        ReadKeys(f, s, s.Unit, i + 2, t[i + 1].Match);
        s.Members ??= new Dictionary<string, List<Symbol>>(f.Rules.Comparer);
    }

    private void ReadKeys(CodeFile f, Symbol? s, ParsedUnit unit, int i, int end)
    {
        var t = f.T;
        foreach (var (a0, b) in SplitCommas(t, i, end))
        {
            var a = a0;
            while (a < b && t[a].Is("async")) a++;
            if (a >= b || t[a].Kind != TokKind.Word) continue;
            var next = a + 1 < b ? t[a + 1].Text : "";
            if (s == null && next == "") continue; // module.exports = { Order }: already a name of this file
            var body = next is ":" or "=" ? a + 2 : a + 1;
            var fn = next == "(" || body < b && (f.Rules.Functions.Contains(t[body].Text) || t[body].Is("async") || t[body].Is("(") && t[body].Match > 0 && t[body].Match + 1 < b && t[t[body].Match + 1].Is("=>") || body + 1 < b && t[body + 1].Is("=>"));
            if (s == null && (f.Top.ContainsKey(t[a].Text) || body + 1 == b && t[body].Is(t[a].Text))) continue;
            var m = AddSmall(f, unit, t[a].Text, s, fn ? Role.Callable : Role.Value, a, fn ? "method" : "field");
            f.Declares.Add(a);
            if (fn)
            {
                var open = body;
                while (open < b && !t[open].Is("(") && !t[open].Is("=>")) open++;
                if (next == "(") open = a + 1;
                if (open < b && t[open].Is("(") && t[open].Match > 0) { m.Parameters ??= ReadParameters(f, t, open + 1, t[open].Match); if (m.TypeEnd == 0) ReadReturn(m, f.Rules, t, t[open].Match + 1, b); }
                else if (open < b && t[open].Is("=>") && t[open - 1].Name) m.Parameters ??= ReadParameters(f, t, open - 1, open);
            }
        }
    }

    /// <summary>Members and exports written as statements: Order.prototype.pay = …, module.exports = …, return M.</summary>
    private void FindFileMembers(CodeFile f)
    {
        var r = f.Rules;
        var t = f.T;
        if (r.Exports.Count == 0 && r.Prototype.Count == 0) return;
        FindTopPatterns(f);
        Symbol? Own(string name) => f.Top.TryGetValue(name, out var l) ? l[0] : null;
        var given = new List<Symbol>(); // exports.x = …
        ParsedUnit Home(int i) => f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i].Kind != TokKind.Word || i > 0 && r.Member.Contains(t[i - 1].Text) && !t[i].Is("defineProperty")) continue;
            if (t[i].Is("module") && r.Exports.Contains("module.exports") && i + 3 < t.Length && t[i + 1].Is(".") && t[i + 2].Is("exports"))
            {
                if (t[i + 3].Is("=")) { Main(i + 4); continue; }
                if (t[i + 3].Is(".") && i + 5 < t.Length && t[i + 5].Is("=")) Member(null, i + 4);
                continue;
            }
            if (t[i].Is("exports") && r.Exports.Contains("exports") && i + 3 < t.Length && t[i + 1].Is(".") && t[i + 3].Is("=")) { Member(null, i + 2); continue; }
            if (t[i].Is("defineProperty") && r.Prototype.Count > 0 && i + 7 < t.Length && t[i + 1].Is("(") && t[i + 3].Is(".") && r.Prototype.Contains(t[i + 4].Text) && t[i + 5].Is(",") && t[i + 6].Kind == TokKind.String && Own(t[i + 2].Text) is { } holder)
            {
                // Object.defineProperty(Logger.prototype, 'transports', { … })
                var name = t[i + 6].Text.Trim('"', '\'', '`');
                if (holder.Members?.ContainsKey(name) != true) AddSmall(f, Home(i), name, holder, Role.Value, i + 6, "field");
                continue;
            }
            if (t[i].Is("default") && r.Exports.Contains("default") && i > 0 && t[i - 1].Is("export")) { Main(i + 1); continue; }
            if (t[i].Is("return") && r.Exports.Contains("return") && i + 1 < t.Length && (i + 2 >= t.Length || i + 3 == t.Length && t[i + 2].Kind == TokKind.End) && Home(i) == f.Parsed.Root) { f.Default = Own(t[i + 1].Text); continue; }
            if (i + 2 >= t.Length || !t[i + 1].Is(".") || t[i + 2].Kind != TokKind.Word || Own(t[i].Text) is not { } owner) continue;
            if (r.Prototype.Contains(t[i + 2].Text))
            {
                if (i + 5 < t.Length && t[i + 3].Is(".") && t[i + 5].Is("=")) Member(owner, i + 4);
                else if (i + 4 < t.Length && t[i + 3].Is("=") && t[i + 4].Is("{") && t[i + 4].Match > 0) ReadKeys(f, owner, Home(i), i + 5, t[i + 4].Match);
                else if (i + 6 < t.Length && t[i + 3].Is("=")) for (var k = i + 4; k < Math.Min(t.Length, i + 12) && !t[k].NewLine; k++) if (t[k].Name && Own(t[k].Text) is { } parent && parent != owner) owner.Bases.Add(Ty.Is(parent));
                continue;
            }
            if (i + 3 < t.Length && t[i + 3].Is("=") && (Home(i) == f.Parsed.Root || r.Exports.Contains("return"))) Member(owner, i + 2);
        }

        // module.exports = Base; exports.cursor = …: cursor is reached through Base.
        if (f.Default is { } main)
            foreach (var g in given)
            {
                main.Members ??= new Dictionary<string, List<Symbol>>(r.Comparer);
                if (!main.Members.ContainsKey(g.Name)) main.Members[g.Name] = new List<Symbol> { g };
            }

        void Main(int k)
        {
            if (k >= t.Length || f.Page is { IsVue: true }) return;
            if (t[k].Is("{") && t[k].Match > 0) { ReadKeys(f, null, Home(k), k + 1, t[k].Match); return; }
            if (t[k].Is("async") && k + 1 < t.Length && t[k + 1].Is("function")) k++;
            // module.exports = Base => class Timed extends Base { … }
            var head = t[k].Is("(") && t[k].Match > k ? t[k].Match + 1 : k + 1;
            if (head + 2 < t.Length && t[head].Is("=>") && t[head + 1].Is("class") && f.SymbolOf.TryGetValue(Home(head + 1), out var maker) && maker.Role == Role.Type) { f.Default = maker; return; }
            if (t[k].Name && k + 1 < t.Length && t[k + 1].Is("(") && t[k + 1].Match > 0 && t[k - 1].Is("default"))
            {
                // export default memo(Card), connect(state)(Card): it is still Card. extend(load, 10) is a value of its own.
                Symbol? held = null;
                for (var open = k + 1; open < t.Length && t[open].Is("(") && t[open].Match > 0; open = t[open].Match + 1)
                    for (var a = open + 1; a < t[open].Match; a++)
                        if (t[a].Name && t[a + 1].Text is ")" or "," or "(" && Own(t[a].Text) is { } arg && (char.IsUpper(arg.Name[0]) || held == null && arg.Role == Role.Callable && !t[a + 1].Is("("))) { if (held == null || char.IsUpper(arg.Name[0])) held = arg; }
                        else if (t[a].Kind == TokKind.Open && t[a].Text != "(" && t[a].Match > a) a = t[a].Match;
                var callee = Own(t[k].Text);
                var known = f.Stem[(f.Stem.LastIndexOf('/') + 1)..];
                f.Default = held != null && (callee == null || char.IsUpper(held.Name[0])) ? held : callee == null || f.Top.ContainsKey(known) ? callee : AddSmall(f, Home(k), known, null, Role.Value, k, "variable");
            }
            else if (t[k].Name && !(k + 1 < t.Length && t[k + 1].Is("=>"))) f.Default = Own(t[k].Text);
            else if (t[k].Is("new") && k + 1 < t.Length) return;
            else if (t[k].Is("function") || t[k].Is("async") || t[k].Name || t[k].Is("(") && t[k].Match > 0 && t[k].Match + 1 < t.Length && t[t[k].Match + 1].Is("=>"))
            {
                // module.exports = (text) => …: known by the file's name
                if (t[k].Is("async") && t[k + 1].Name && k + 2 < t.Length && t[k + 2].Is("=>")) k++;
                var bare = t[k].Name;
                while (!bare && !t[k].Is("(") && k + 1 < t.Length && !t[k].NewLine | t[k].Is("function")) { k++; if (t[k].Name && f.Default == null) f.Default = Own(t[k].Text); }
                if (f.Default != null || !bare && (!t[k].Is("(") || t[k].Match < 0)) return;
                var stem = f.Stem[(f.Stem.LastIndexOf('/') + 1)..];
                if (f.Top.ContainsKey(stem)) return;
                var m = AddSmall(f, Home(k), stem, null, Role.Callable, k, "function");
                m.Parameters = bare ? ReadParameters(f, t, k, k + 1) : ReadParameters(f, t, k + 1, t[k].Match);
                f.Default = m;
            }
            else if (f.SymbolOf.TryGetValue(Home(k), out var s)) f.Default = s;
        }

        void Member(Symbol? owner, int k)
        {
            if (k + 2 >= t.Length || owner is { Role: Role.Value } && t[k].Is("value") && HasVue) return; // total.value = 5: what a ref holds
            var v = k + 2;
            if (t[v].Is("async")) v++;
            var fn = r.Functions.Contains(t[v].Text) || t[v].Is("(") && t[v].Match > 0 && t[v].Match + 1 < t.Length && t[t[v].Match + 1].Is("=>") || v + 1 < t.Length && t[v + 1].Is("=>");
            if (owner == null) f.Declares.Add(k);
            if (owner == null && f.Top.TryGetValue(t[k].Text, out var has)) { given.Add(has[0]); return; }
            if (owner == null && t[v].Name && !fn && Own(t[v].Text) is { } same && same.Name == t[k].Text) return;
            var m = AddSmall(f, Home(k), t[k].Text, owner, fn ? Role.Callable : Role.Value, k, fn ? "method" : "field");
            f.Declares.Add(k);
            m.OnPrototype = k >= 2 && r.Prototype.Contains(t[k - 2].Text);
            if (owner == null) given.Add(m);
            if (!fn && t[v].Is("{") && t[v].Match > 0) { m.Members ??= new Dictionary<string, List<Symbol>>(r.Comparer); ReadKeys(f, m, Home(k), v + 1, t[v].Match); }
            if (!fn) return;
            while (v < t.Length && !t[v].Is("(") && !t[v].Is("=>") && !t[v].Is("{")) v++;
            if (v < t.Length && t[v].Is("(") && t[v].Match > 0) { m.Parameters ??= ReadParameters(f, t, v + 1, t[v].Match); if (m.BodyAt < 0) ReadReturn(m, r, t, t[v].Match + 1, t.Length); }
            else if (v < t.Length && t[v].Is("=>") && t[v - 1].Name) m.Parameters ??= ReadParameters(f, t, v - 1, v);
            if (owner != null && r.Prototype.Count > 0 && v < t.Length)
            {
                var body = t[v].Match > 0 && t[v].Match + 1 < t.Length && t[t[v].Match + 1].Is("{") ? t[v].Match + 1 : -1;
                if (body > 0 && t[body].Match > 0) FindAssignedFields(f, owner, Home(k), body, t[body].Match);
            }
        }
    }

    // ---- declared types -----------------------------------------------------------------------------------------

    [GeneratedRegex(@"@(param|parameter|arg|return|returns|type|var|field)\b\s*(\{[^}]*\}|\[[^\]]*\]|)\s*(.*)")]
    private static partial Regex DocTag();

    private void BindTypes(Symbol s)
    {
        var f = s.Code;
        var r = f.Rules;
        var t = f.T;
        var sc = new Scope(this, f, s.Unit) { Self = s.Role == Role.Type ? s : s.Owner, Function = s.Role == Role.Callable ? s : null };
        if (s.TypeEnd > s.TypeStart && s.Declared == null)
        {
            var i = s.TypeStart;
            s.Declared = ReadType(sc, t, ref i, s.TypeEnd, true);
            if (i < s.TypeEnd && !t[i].NewLine && t[i].Kind != TokKind.End || s.NameAt >= s.TypeEnd && s.NameAt + 1 < t.Length && t[s.NameAt + 1].Is("[") && s.Role == Role.Value) s.Declared = s.Declared?.Vague;
            if (r.Embeds.Contains(s.Kind)) s.Declared ??= null;
            // Go: x, y := f() gives (T, error); a declared "?auto" says nothing.
            if (s.Declared is { Name: { } n } && n.TrimStart('?') is var word && r.Declare.Contains(word)) s.Declared = null;
        }
        if (s.Parameters != null)
            foreach (var p in s.Parameters)
            {
                if (p.TypeEnd > p.TypeStart)
                {
                    var i = p.TypeStart;
                    p.Declared = ReadType(sc, t, ref i, p.TypeEnd, true);
                    // int counts[10], or words the type reader does not know
                    if (p.Declared != null && (i < p.TypeEnd || p.NameAt >= p.TypeEnd && p.NameAt + 1 < t.Length && t[p.NameAt + 1].Is("["))) p.Declared = p.Declared.Vague;
                }
                if (p.Rest && p.Declared != null && p.Declared.Name != "[]") p.Declared = Ty.Named("[]", p.Declared);
                if (r.Receiver.Contains("this") && s.Role == Role.Callable && p == s.Parameters[0] && p.TypeStart > 0 && t[p.TypeStart].Is("this"))
                {
                    var i = p.TypeStart + 1;
                    p.Declared = ReadType(sc, t, ref i, p.TypeEnd, true);
                    s.ExtensionOf = p.Declared ?? Ty.Outside;
                    Put(FamilyOf(f).Extensions, s.Name, s);
                }
                if (r.Declare.Count > 0 && p.Declared is { Name: { } pn } && r.Declare.Contains(pn.TrimStart('?'))) p.Declared = null;
            }
        if (s.IsUnit) ReadDocTypes(s, sc);
        if (s.IsUnit && r.DocTypes && s.Role == Role.Callable) BindDoc(s, sc);
        else if (s.DocType != null) s.Declared ??= ReadTypeText(sc, s.DocType, s.Line) is { } dt && (dt.Useful || dt.Name != "object") ? dt : null;
        else if (s.Role == Role.Value && s.Declared == null && r.Typed == TypePlace.None) { if (DocAbove(f, s.Line) is { Type: { } said } && ReadTypeText(sc, said, s.Line) is { Useful: true } st) s.Declared = st; }
        else if (s.Role == Role.Callable && r.Typed == TypePlace.None) BindDoc(s, sc);
        if (s.Role == Role.Value && r.Embeds.Contains(s.Kind) && s.Owner != null)
        {
            var found = Lookup(f, s.Unit, null, s.Name, true);
            if (found?.Symbols.Count > 0) { s.Declared = Ty.Is(found.Symbols[0]); s.Owner.Bases.Add(s.Declared); }
        }
        if (s is { Role: Role.Type, IsUnit: false, DocType: not null }) { s.AliasOf = s.Declared; s.Declared = null; if (s.AliasOf?.Of.Contains(s) == true) s.AliasOf = null; }
        if (s.Role != Role.Type || !s.IsUnit) return;
        BindBases(s, sc);
        if (r.Family == "javascript")
            foreach (var b in s.Bases.ToList())
                if (b is { Of.Length: 0, Args.Length: > 0, Name: { } from } && from[(from.LastIndexOf('.') + 1)..] is "Component" or "PureComponent")
                    // class Card extends React.Component<Props, State>
                    for (var n = 0; n < Math.Min(2, b.Args.Length); n++)
                    {
                        var held = n == 0 ? "props" : "state";
                        if (b.Args[n] is not { } holds) continue;
                        if (s.Members?.GetValueOrDefault(held)?[0] is { } own) own.Declared ??= holds;
                        else s.AddMember(new Symbol { Name = held, Kind = "outside", Role = Role.Value, Unit = s.Unit, Code = f, Line = s.Line, Declared = holds });
                    }
        if (!r.Aliases.Contains(s.Kind) || s.NameAt < 0) return;
        var j = s.NameAt + 1;
        while (j < s.RangeEnd && !t[j].Is("=")) j = t[j].Match > j ? t[j].Match + 1 : j + 1;
        if (j + 1 < s.RangeEnd)
        {
            // type NonDeleted<T> = T & { isDeleted: false }
            if (s.TypeParameters != null && r.Declare.Contains("const") && r.Typed == TypePlace.After)
                for (var k = j + 1; k < s.RangeEnd && t[k].Kind != TokKind.End; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
                    if (s.TypeParameters.IndexOf(t[k].Text) is >= 0 and var at && (t[k - 1].Text is "=" or "&" or "|" || t[k - 1].Is("<") && r.Wrappers.Contains(t[k - 2].Text)) && !(k + 1 < t.Length && t[k + 1].Is("["))) (s.Offers ??= new List<int>()).Add(at);
            j++;
            s.AliasOf = ReadType(sc, t, ref j, s.RangeEnd, true);
        }
        else if (r.Typed == TypePlace.Before)
        {
            // typedef struct order Order;
            var k = f.Ranges[s.Unit][0].Start;
            while (k < s.NameAt && !t[k].Is("typedef")) k++;
            k++;
            if (k < s.NameAt) s.AliasOf = ReadType(sc, t, ref k, IsPointerName(r, t, s.NameAt) ? s.RangeEnd : s.NameAt, true);
        }
        else if (r.Typed == TypePlace.Space) { j = s.NameAt + 1; s.AliasOf = ReadType(sc, t, ref j, s.RangeEnd, true); }
        if (s.AliasOf is { } alias && (alias.Of.Contains(s) || alias.Of.Length == 0) && !(r.Include.Count > 0 && alias is { Name: "()", Result: not null }))
        {
            // typedef struct order order; the struct itself may be in another file.
            var tag = s.AliasOf!.Of.Length > 0 ? s.Name : alias.Name;
            var real = tag != null && FamilyOf(f).Types.TryGetValue(tag, out var types) ? types.Where(x => x != s && !r.Aliases.Contains(x.Kind)).ToList() : None;
            if (real.Count > 0 && r.Typed == TypePlace.Before) s.AliasOf = Ty.Is(real.FirstOrDefault(x => x.Members != null) ?? real[0]);
            else if (alias.Of.Contains(s)) s.AliasOf = null;
        }
    }

    private void BindBases(Symbol s, Scope sc)
    {
        foreach (var unit in s.Units)
        {
            var f = s.Code.Ranges.ContainsKey(unit) ? s.Code : _files.First(x => x.Ranges.ContainsKey(unit) || x.SymbolOf.ContainsKey(unit));
            if (!f.Ranges.TryGetValue(unit, out var ranges)) continue;
            var r = f.Rules;
            var t = f.T;
            var scope = f == s.Code ? sc : new Scope(this, f, unit) { Self = s };
            var (i, end) = ranges[0];
            var anywhere = r.Inherit.Contains("inherit"); // named arguments of a class-making call
            if (s.Unit == unit && s.NameAt >= 0) i = s.NameAt + 1;
            else { while (i < end && !r.Types.Contains(t[i].Text) && !r.Opens.Contains(t[i].Text)) i++; i += 2; }
            if (i < end && t[i].Is(r.GenericOpen) && !r.Inherit.Contains(r.GenericOpen)) { var c = t[i].Match > 0 ? t[i].Match : AngleEnd(t, i, end); if (c > 0) i = c + 1; }
            for (; i < end; i++)
            {
                if (!anywhere && (t[i].Is("{") || t[i].Is("where") || t[i].Kind == TokKind.End || t[i].NewLine && r.Words.Contains("end") && !r.Inherit.Contains(t[i].Text))) break;
                if (!r.Inherit.Contains(t[i].Text) || t[i].Kind == TokKind.String)
                {
                    if (t[i].Kind == TokKind.Open && t[i].Match > i && !anywhere) i = t[i].Match;
                    continue;
                }
                var stop = t[i].Is("(") && t[i].Match > 0 ? t[i].Match : end;
                i++;
                if (i < stop && t[i].Is("=")) i++;
                while (i < stop)
                {
                    if (t[i].Is("{") || t[i].Kind == TokKind.End || t[i].Is("where")) break;
                    if (i + 1 < stop && t[i].Kind == TokKind.Word && t[i + 1].Is("=")) { while (i < stop && !t[i].Is(",")) i = t[i].Match > i ? t[i].Match + 1 : i + 1; i++; continue; }
                    var before = i;
                    var type = ReadType(scope, t, ref i, stop);
                    if (type is { Of.Length: 0, Name: { Length: > 0 } n } && !BuiltIn.Contains(n)) s.OutsideBase = true;
                    if (type != null && !type.Of.Contains(s) && (type.Of.Length > 0 || type.Args.Length > 0)) s.Bases.Add(type);
                    // Python's class Repository(Generic[T])
                    if (r.Inherit.Contains("(") && type != null)
                        foreach (var a in type.Args)
                            if (a is { Of.Length: 0, Args.Length: 0, Name: { } p } && char.IsUpper(p.TrimStart('_')[..1].FirstOrDefault('a')) && !(s.TypeParameters ??= new List<string>()).Contains(p)) s.TypeParameters.Add(p);
                    if (i == before) i++;
                    // class Clock extends Timed(Base): it has what Timed adds, and all of Base
                    if (r.Family == "javascript" && i < stop && t[i].Is("(") && t[i].Match > i)
                        for (var k = i + 1; k < t[i].Match; k++)
                            if (t[k].Name && !r.Member.Contains(t[k - 1].Text))
                            {
                                var at = k;
                                if (ReadType(scope, t, ref at, t[i].Match) is { Of: [{ Role: Role.Type }, ..] } given && !given.Of.Contains(s)) s.Bases.Add(given);
                                k = Math.Max(k, at - 1);
                            }
                    // Base(arguments), then the next one
                    while (i < stop && !t[i].Is("{") && t[i].Kind != TokKind.End && !t[i].Is(",") && !t[i].Is("+") && !r.Inherit.Contains(t[i].Text)) { if (t[i].Is("where") || t[i].NewLine && r.Words.Contains("end")) break; i = t[i].Match > i ? t[i].Match + 1 : i + 1; }
                    if (i < stop && (t[i].Is(",") || t[i].Is("+"))) { i++; continue; }
                    break;
                }
                if (anywhere) continue;
                i--;
            }
            if (r.Mixin.Count == 0) continue;
            foreach (var (a, b) in ranges)
                for (var k = a; k + 1 < b; k++)
                {
                    if (t[k].Kind != TokKind.Word || !r.Mixin.Contains(t[k].Text) || t[k + 1].Kind != TokKind.Word || !(t[k].NewLine || k > 0 && t[k - 1].Kind is TokKind.End or TokKind.Open)) continue;
                    var m = k + 1;
                    while (m < b)
                    {
                        var before = m;
                        var type = ReadType(scope, t, ref m, b);
                        if (type?.Of.Length > 0 && !type.Of.Contains(s)) s.Bases.Add(type);
                        if (m == before || m >= b || !t[m].Is(",")) break;
                        m++;
                    }
                }
        }
    }

    /// <summary>Types written in doc comments: @param {Order} order, @param Order $order, ---@param order Order, @param order [Order].</summary>
    private void ReadDocTypes(Symbol s, Scope sc)
    {
        if (s.Code.Parsed.SaysTypes == false) return;
        var lines = s.Code.Parsed.Lines;
        for (var l = s.Unit.StartLine; l <= s.Unit.EndLine && l < lines.Count; l++)
        {
            var at = s.NameAt >= 0 ? s.Code.T[s.NameAt].Line : s.Unit.StartLine;
            if (l >= at) break;
            if (!lines[l].Contains('@')) continue;
            var m = DocTag().Match(lines[l]);
            if (!m.Success) continue;
            var tag = m.Groups[1].Value;
            var type = m.Groups[2].Value.Trim('{', '}', '[', ']').TrimEnd('=');
            var rest = m.Groups[3].Value;
            if (type.Length == 0 && s.Code.Rules.Sigil != null && TypeLength(rest) is > 0 and var length) (type, rest) = (rest[..length], rest[length..]); // @param array<string, Order> $orders
            var words = rest.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToList();
            string? name = null;
            if (tag is "param" or "parameter" or "arg" or "field")
            {
                if (type.Length > 0) name = words.FirstOrDefault();
                else if (words.Count > 1 && words[1].StartsWith('$')) { type = words[0]; name = words[1]; }
                else if (words.Count > 1 && words[1].StartsWith('[')) { name = words[0]; type = words[1].Trim('[', ']', ','); }
                else if (words.Count > 1 && !words[0].StartsWith('$') && s.Code.Rules.Typed == TypePlace.None) { name = words[0]; type = words[1]; }
                if (name == null || type.Length == 0) continue;
                name = name.Trim('$', '[', ']', '?', ',', ':');
                var eq = name.IndexOf('=');
                if (eq > 0) name = name[..eq];
            }
            else if (type.Length == 0) type = words.FirstOrDefault() ?? "";
            if (type.Length == 0) continue;
            var ty = ReadTypeText(sc, type, l);
            if (ty is not { Useful: true }) continue;
            if (tag is "return" or "returns") { if (s.Role == Role.Callable && s.Declared is not { Useful: true } && !Plainly(sc, s.Declared)) s.Declared = ty; }
            else if (tag is "type" or "var") { if (s.Role == Role.Value && s.Declared is not { Useful: true } && !Plainly(sc, s.Declared)) s.Declared = ty; }
            else if (tag == "field") { if (s.Members != null && s.Members.TryGetValue(name!, out var fs)) fs[0].Declared ??= ty; }
            else if (s.Parameters?.FirstOrDefault(p => p.Name == name) is { } p && p.Declared is not { Useful: true } && !Plainly(sc, p.Declared)) p.Declared = ty;
        }
    }

    /// <summary>How much of a comment's line is a type: array&lt;string, Order&gt;, array{Order, int}, callable(): Order; 0 when a name comes first.</summary>
    internal static int TypeLength(string text)
    {
        if (text.StartsWith('$')) return 0;
        var depth = 0;
        var k = 0;
        for (; k < text.Length; k++)
        {
            if (text[k] is '<' or '{' or '(' or '[') depth++;
            else if (text[k] is '>' or '}' or ')' or ']') depth--;
            else if (char.IsWhiteSpace(text[k]) && depth == 0)
            {
                var next = text[k..].TrimStart();
                if (!(k > 0 && text[k - 1] is ':' or '|' or '&') && !(next.Length > 0 && next[0] is '|' or '&')) break;
            }
        }
        return depth == 0 ? k : 0;
    }

    /// <summary>What a doc comment says: types by parameter name, the result's type, and a value's type.</summary>
    internal sealed record Doc(Dictionary<string, string> Params, string? Returns, string? Type);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(CodeFile, int), Doc?> _docs = new();

    [GeneratedRegex(@"@(param|arg|argument|returns?|type|this)\s*\{((?:[^{}]|\{[^{}]*\})*)\}\s*(\[?[\w$.]*)")]
    private static partial Regex JsDocTag();

    /// <summary>The doc comment that ends right above a line (or stands at its start).</summary>
    internal Doc? DocAbove(CodeFile f, int line)
    {
        if (!f.Rules.DocTypes) return null;
        if (_docs.TryGetValue((f, line), out var known)) return known;
        var lines = f.Parsed.Lines;
        var l = line - 1;
        var text = "";
        if (line < lines.Count && lines[line].Contains("/**", StringComparison.Ordinal)) text = lines[line];
        for (var blank = 0; l > 0 && blank < 2 && string.IsNullOrWhiteSpace(lines[l]); blank++) l--;
        if (text.Length == 0 && l >= 0 && lines[l].TrimEnd().EndsWith("*/", StringComparison.Ordinal))
        {
            var last = l;
            while (l > 0 && !lines[l].Contains("/*", StringComparison.Ordinal) && last - l < 80) l--;
            if (lines[l].Contains("/**", StringComparison.Ordinal)) text = string.Concat(lines.Skip(l).Take(last - l + 1));
        }
        Doc? doc = null;
        if (text.Contains('@'))
        {
            var ps = new Dictionary<string, string>();
            string? returns = null, type = null;
            foreach (Match m in JsDocTag().Matches(text))
            {
                var name = m.Groups[3].Value.Trim('[', ']');
                if (m.Groups[1].Value.StartsWith("ret", StringComparison.Ordinal)) returns ??= m.Groups[2].Value;
                else if (m.Groups[1].Value == "type") type ??= m.Groups[2].Value;
                else if (m.Groups[1].Value != "this" && name.Length > 0 && !name.Contains('.')) ps.TryAdd(name, m.Groups[2].Value.TrimEnd('='));
            }
            doc = new Doc(ps, returns, type);
        }
        return _docs[(f, line)] = doc;
    }

    private void BindDoc(Symbol s, Scope sc)
    {
        if (DocAbove(s.Code, s.Line) is not { } doc) return;
        if (s.Parameters != null)
            foreach (var p in s.Parameters)
                if (p.Name != null && p.Declared is not { Useful: true } && !Plainly(sc, p.Declared) && doc.Params.TryGetValue(p.Name, out var text) && ReadTypeText(sc, text, s.Line) is { Useful: true } ty) p.Declared = ty;
                else if (p.Name == null && p.PatternStart < p.PatternEnd && p.Declared == null && doc.Params.ElementAtOrDefault(s.Parameters.IndexOf(p)) is { Key: { } said, Value: { } whole }
                    && s.Parameters.All(x => x.Name != said) && ReadTypeText(sc, whole, s.Line) is { Useful: true } parts) p.Declared = parts; // @param {Options} options, for { cwd, fix }
        if (doc.Returns != null && s.Declared == null && ReadTypeText(sc, doc.Returns, s.Line) is { Useful: true } r) s.Declared = r;
    }

    [GeneratedRegex(@"@(typedef|callback|property|prop)\s*(?:\{((?:[^{}]|\{[^{}]*\})*)\})?\s*(\[?[\w$.]*)")]
    private static partial Regex TypedefTag();

    /// <summary>@typedef {Object} Options with its @property lines declares a type in a comment.</summary>
    private void FindDocTypes(CodeFile f)
    {
        var lines = f.Parsed.Lines;
        Symbol? open = null;
        for (var l = 0; l < lines.Count; l++)
        {
            if (open != null && lines[l].Contains("/**", StringComparison.Ordinal)) open = null;
            if (!lines[l].Contains('@')) continue;
            foreach (Match m in TypedefTag().Matches(lines[l]))
            {
                var tag = m.Groups[1].Value;
                var type = m.Groups[2].Success ? m.Groups[2].Value.Trim() : null;
                var name = m.Groups[3].Value.Trim('[', ']');
                if (name.Length == 0 || name.Contains('.')) continue;
                if (tag is "typedef" or "callback")
                {
                    if (f.Top.TryGetValue(name, out var same) && same.Any(x => x.Role == Role.Type)) { open = null; continue; }
                    open = Comment(name, null, Role.Type, "type");
                    open.Members ??= new Dictionary<string, List<Symbol>>(f.Rules.Comparer);
                    if (type != null && !type.Equals("object", StringComparison.OrdinalIgnoreCase)) open.DocType = type;
                }
                else if (open != null && !open.Members!.ContainsKey(name)) Comment(name, open, Role.Value, "property").DocType = type;

                Symbol Comment(string n, Symbol? owner, Role role, string kind)
                {
                    var s = new Symbol { Name = n, Kind = kind, Role = role, Unit = f.Parsed.Root, Code = f, Line = l, Namespace = f.Namespace };
                    s.Units.Add(f.Parsed.Root);
                    Register(s, owner);
                    return s;
                }
            }
            if (lines[l].Contains("*/", StringComparison.Ordinal)) open = null;
        }
    }

    internal Ty? ReadTypeText(Scope sc, string text, int line)
    {
        Tok[] sub;
        try { sub = sc.File.Reader.Read(text, line); }
        catch (Exception) { return null; }
        var k = 0;
        return ReadType(sc, sub, ref k, sub.Length, true);
    }
}

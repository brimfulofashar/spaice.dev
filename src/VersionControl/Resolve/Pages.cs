using VersionControl.Syntax;
using VersionControl.Syntax.Grammar;
using VersionControl.Syntax.Markup;

namespace VersionControl.Resolve;

/// <summary>An HTML or Razor file: its elements, and a CodeFile for each language of the code in it.</summary>
internal sealed class Page(CodeFile file, MarkupFile markup)
{
    public readonly CodeFile File = file;
    public readonly MarkupFile Markup = markup;
    public string Path => File.Path;

    /// <summary>The template of an Angular component: Script is its code.</summary>
    public bool IsAngular;

    /// <summary>The tags in that code by the number of their element.</summary>
    public readonly Dictionary<int, Tag> TagOf = new();

    /// <summary>Classes that code gives to elements.</summary>
    public readonly List<MarkupElement> More = new();

    /// <summary>The style sheets its component names.</summary>
    public readonly List<string> StylesAt = new();

    /// <summary>With C# in it.</summary>
    public CodeFile? Code;
    public CodeFile? Script;
    public Sheet? Style;

    /// <summary>A .razor file: other files use it by its name.</summary>
    public bool IsComponent;

    /// <summary>A .vue file: its script holds the code of its template too.</summary>
    public bool IsVue;

    /// <summary>The page or component itself, as a type of which its code is a part.</summary>
    public Symbol? Symbol;

    /// <summary>Where the pieces of its C# start and end among the tokens.</summary>
    public readonly List<(Piece Piece, int Start, int End)> Pieces = new();

    /// <summary>The style sheets and scripts it names itself.</summary>
    public readonly List<Sheet> Sheets = new();
    public readonly List<CodeFile> Scripts = new();

    /// <summary>What is put around it: a layout, the page a Blazor app runs in.</summary>
    public readonly List<Page> Frames = new();

    /// <summary>Those and the ones of its frames.</summary>
    public List<Sheet> AllSheets = new();
    public List<CodeFile> AllScripts = new();

    private Dictionary<string, (int Line, int Count)>? _hooks;

    /// <summary>The ids and classes of its elements: "#menu", ".card".</summary>
    public Dictionary<string, (int Line, int Count)> Hooks
    {
        get
        {
            if (_hooks != null) return _hooks;
            _hooks = new(StringComparer.Ordinal);
            foreach (var e in Markup.Elements)
            foreach (var a in e.Attributes)
            {
                var id = a.Name.Equals("id", StringComparison.OrdinalIgnoreCase);
                if (!id && !a.Name.Equals("class", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var (word, at) in Words(a))
                {
                    var key = (id ? "#" : ".") + word;
                    _hooks[key] = _hooks.TryGetValue(key, out var known) ? (known.Line, known.Count + 1) : (Markup.LineOf(at), 1);
                }
            }
            return _hooks;
        }
    }

    /// <summary>The words of an attribute, and those in the strings of code in it: class="card @(paid ? "paid" : "")".</summary>
    public static IEnumerable<(string Word, int At)> Words(MarkupAttribute a)
    {
        var v = a.Value;
        for (var i = 0; i < v.Length; )
        {
            if (char.IsWhiteSpace(v[i])) { i++; continue; }
            var start = i;
            var code = false;
            while (i < v.Length && !char.IsWhiteSpace(v[i]))
            {
                if (v[i] == '@' && a.HasCode && i + 1 < v.Length && v[i + 1] != '@')
                {
                    code = true;
                    var depth = 0;
                    for (i++; i < v.Length && (depth > 0 || !char.IsWhiteSpace(v[i])); i++)
                    {
                        if (v[i] is '(' or '[') depth++;
                        else if (v[i] is ')' or ']') depth--;
                        else if (v[i] == '"' && v.IndexOf('"', i + 1) is > 0 and var end)
                        {
                            foreach (var (word, at) in Split(v, i + 1, end)) yield return (word, a.Start + at);
                            i = end;
                        }
                    }
                    break;
                }
                i++;
            }
            if (!code && !v.AsSpan(start, i - start).Contains('{')) yield return (v[start..i], a.Start + start);
        }
    }

    internal static IEnumerable<(string Word, int At)> Split(string s, int from, int to)
    {
        for (var i = from; i < to; )
        {
            if (char.IsWhiteSpace(s[i])) { i++; continue; }
            var start = i;
            while (i < to && !char.IsWhiteSpace(s[i])) i++;
            yield return (s[start..i], start);
        }
    }
}

/// <summary>A style sheet, or the &lt;style&gt; blocks of a page.</summary>
internal sealed class Sheet(CodeFile file)
{
    public readonly CodeFile File = file;

    /// <param name="Exact">The class is all the selector says.</param>
    /// <param name="Subject">It is what gets the style, not what that stands in.</param>
    /// <param name="With">The classes it must have as well: .btn.active. One list for each selector of the rule.</param>
    public readonly record struct Rule(ParsedUnit Unit, bool Exact, bool Subject, IReadOnlyList<string[]> With)
    {
        public bool Fits(HashSet<string>? has) => has == null || With.Count == 0 || With.Any(w => w.All(has.Contains));
    }

    /// <summary>The rules that name a class or an id: ".card", "#menu".</summary>
    public readonly Dictionary<string, List<Rule>> Rules = new(StringComparer.Ordinal);

    /// <summary>--accent: #369, and @property --accent.</summary>
    public readonly Dictionary<string, List<(ParsedUnit Unit, int Line)>> Variables = new(StringComparer.Ordinal);
    public readonly Dictionary<string, List<ParsedUnit>> Animations = new(StringComparer.Ordinal);
    public readonly List<(string Name, int Line)> UsesVariables = new(), UsesAnimations = new();
    public readonly List<(string Url, int Line, bool Import)> Urls = new();

    private readonly Dictionary<ParsedUnit, int> _firstIn = new();

    /// <summary>The sheets it imports, and theirs.</summary>
    public readonly List<Sheet> Imports = new();

    public void Read(string text, int firstLine, OutlineGrammar grammar)
    {
        var lex = grammar.Lexer.Lex(text);
        ulong Kind(string name) { var i = grammar.Lexer.KindNames.ToList().IndexOf(name); return i < 0 ? 0 : 1UL << i; }
        var (classes, hashes, words, strings, urls, ats) = (Kind("ClassName"), Kind("Hash"), Kind("Identifier"), Kind("String"), Kind("Url"), Kind("AtKeyword"));
        var t = lex.Tokens;
        string Text(int i) => i < t.Count ? lex.TextOf(t[i]) : "";
        int LineOf(int i) => firstLine + lex.LineOf(t[i].Start);
        ParsedUnit UnitOf(int i) => File.UnitAt[Math.Min(LineOf(i), File.UnitAt.Length - 1)];
        var start = 0; // of the selector or declaration at hand
        var depth = 0;
        for (var i = 0; i < t.Count; i++)
        {
            var s = Text(i);
            if (s is ";" or "}") { if (s == "}") depth--; Declaration(start, i); start = i + 1; }
            else if (s == "{")
            {
                depth++;
                if (start < i && (t[start].Kinds & ats) != 0) AtRule(start, i);
                else Selector(start, i);
                start = i + 1;
            }
        }
        Declaration(start, t.Count);

        // Several rules in one line are one unit, which has the name of the first.
        ParsedUnit OwnerOf(int from, int k)
        {
            var unit = UnitOf(k);
            if (unit.Parent == null || depth > 1 + Nested(k)) return unit;
            if (!_firstIn.TryGetValue(unit, out var first)) _firstIn[unit] = first = lex.Text.Length == 0 ? 0 : t[from].Start;
            return first == t[from].Start ? unit : File.Parsed.Root;
        }

        void Selector(int from, int to)
        {
            var open = 0;
            for (var part = from; part < to; part++)
            {
                // One of a list: ".card > .title:hover"
                var end = part;
                for (; end < to && (open > 0 || Text(end) != ","); end++) open += Text(end) switch { "(" or "[" => 1, ")" or "]" => -1, _ => 0 };
                open = 0;
                var last = part;
                var level = 0;
                for (var k = part; k < end; k++)
                {
                    if (level == 0 && k > part && (Text(k) is ">" or "+" or "~" || t[k].Start > t[k - 1].End)) last = k;
                    level += Text(k) switch { "(" or "[" => 1, ")" or "]" => -1, _ => 0 };
                }
                for (var k = part; k < end; k++)
                {
                    if (Text(k) is "(" or "[") level++;
                    else if (Text(k) is ")" or "]") level--;
                    if ((t[k].Kinds & (classes | hashes)) == 0) continue;
                    var name = Plain(Text(k));
                    var subject = k >= last && level == 0;
                    var with = new List<string[]>();
                    if (subject) with.Add(Enumerable.Range(last, end - last).Where(x => x != k && (t[x].Kinds & classes) != 0 && !Inside(last, x)).Select(x => Plain(Text(x))).ToArray());
                    var rule = new Rule(OwnerOf(from, k), end - part == 1 && depth <= 1 + Nested(k), subject, with);
                    if (!Rules.TryGetValue(name, out var list)) Rules[name] = list = new List<Rule>();
                    var known = list.FindIndex(r => r.Unit == rule.Unit);
                    if (known < 0) list.Add(rule);
                    else list[known] = new Rule(rule.Unit, list[known].Exact || rule.Exact, list[known].Subject || rule.Subject, list[known].With.Concat(rule.With).ToList());
                }
                part = end;
            }
        }
        // :not(.active)
        bool Inside(int from, int k) { var n = 0; for (var x = from; x < k; x++) n += Text(x) switch { "(" => 1, ")" => -1, _ => 0 }; return n > 0; }

        // Rules inside @media stand by themselves; those inside a rule do not.
        int Nested(int k) { var n = 0; for (var u = UnitOf(k); u.Parent != null; u = u.Parent) if (u.Kind == "block") n++; return n; }

        void AtRule(int from, int to)
        {
            var name = Text(from);
            if (name.EndsWith("keyframes", StringComparison.OrdinalIgnoreCase) && from + 1 < to)
            {
                var called = Text(from + 1).Trim('"', '\'');
                (Animations.TryGetValue(called, out var list) ? list : Animations[called] = new List<ParsedUnit>()).Add(UnitOf(from));
            }
            else if (name.Equals("@property", StringComparison.OrdinalIgnoreCase) && from + 1 < to) Variable(from + 1);
        }

        void Variable(int k)
        {
            if (!Variables.TryGetValue(Text(k), out var list)) Variables[Text(k)] = list = new List<(ParsedUnit, int)>();
            list.Add((UnitOf(k), LineOf(k)));
        }

        void Declaration(int from, int to)
        {
            if (from >= to) return;
            var import = Text(from).Equals("@import", StringComparison.OrdinalIgnoreCase);
            if (!import && Text(from).StartsWith("--", StringComparison.Ordinal) && Text(from + 1) == ":") Variable(from);
            var animation = Text(from).EndsWith("animation", StringComparison.OrdinalIgnoreCase) || Text(from).EndsWith("animation-name", StringComparison.OrdinalIgnoreCase);
            for (var k = from; k < to; k++)
            {
                if ((t[k].Kinds & urls) != 0) Urls.Add((Text(k)[4..^1].Trim(), LineOf(k), import));
                else if ((t[k].Kinds & strings) != 0 && (import && k == from + 1 || k >= 2 && Text(k - 1) == "(" && Text(k - 2).Equals("url", StringComparison.OrdinalIgnoreCase))) Urls.Add((Text(k)[1..^1], LineOf(k), import));
                else if ((t[k].Kinds & words) != 0 && k > from)
                {
                    if (Text(k).StartsWith("--", StringComparison.Ordinal) && k >= 2 && Text(k - 1) == "(" && Text(k - 2).Equals("var", StringComparison.OrdinalIgnoreCase)) UsesVariables.Add((Text(k), LineOf(k)));
                    else if (animation && k > from + 1 && Text(k - 1) != "(") UsesAnimations.Add((Text(k), LineOf(k)));
                }
                // @apply and composes: name classes of other rules.
            }
        }
    }

    /// <summary>Without escapes: ".sm\:flex" is the class sm:flex.</summary>
    private static string Plain(string name)
    {
        if (!name.Contains('\\')) return name;
        var s = new System.Text.StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (name[i] != '\\' || i + 1 >= name.Length) { s.Append(name[i]); continue; }
            var hex = i + 1;
            while (hex < name.Length && hex < i + 7 && Uri.IsHexDigit(name[hex])) hex++;
            if (hex == i + 1) { s.Append(name[++i]); continue; }
            s.Append((char)Convert.ToInt32(name[(i + 1)..hex], 16));
            i = hex < name.Length && name[hex] == ' ' ? hex : hex - 1;
        }
        return s.ToString();
    }
}

using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>A function or class of a file, and where a call that tells what it is given goes into its code.</summary>
/// <param name="Key">Its name with those around it: Npm.exec. Without a name it is known by its text, and a second one alike by its number.</param>
/// <param name="Takes">The names its parameters bind, with the tokens they stand at.</param>
/// <param name="Start">The token its parameters start at, as the walker knows it; for a class, its name or the word class.</param>
internal sealed record Probe(string Key, bool IsClass, List<(string Name, int At)> Takes, int Start)
{
    /// <summary>Where the call goes, and what is written before and after it; -1 when there is no place for one.</summary>
    public int Offset { get; init; } = -1;
    public string Before { get; init; } = "";
    public string After { get; init; } = ";";

    /// <summary>Written with the word function: it may be called with new.</summary>
    public bool MayMake { get; init; }
}

/// <summary>Finds the functions and classes of a JavaScript file in its tokens. The code and its recording are matched by what this calls them.</summary>
internal static class Probes
{
    private static readonly HashSet<string> NoMethods = new("if for while switch catch with function await return super import typeof new do else in of".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> BeforeMethods = new("async get set static public private protected override readonly abstract".Split(' '), StringComparer.Ordinal);

    public static List<Probe> In(string path, Tok[] t)
    {
        var typed = Path.GetExtension(path).EndsWith("ts", StringComparison.OrdinalIgnoreCase);
        var found = new List<Probe>();
        var times = new Dictionary<string, int>(StringComparer.Ordinal);
        var around = new Stack<(int End, string? Name, bool Keys)>(); // Keys: the braces of a class or an object
        var named = new Dictionary<int, string?>(); // the brace a function's or class's body starts with, and its name
        var classes = new HashSet<int>();

        string Key(string? name, int from, int to)
        {
            var key = string.Join(".", around.Reverse().Where(a => a.Name != null).Select(a => a.Name).Append(name ?? "~" + TextId(t, from, to)));
            var n = times[key] = times.GetValueOrDefault(key) + 1;
            return n == 1 ? key : key + "#" + n;
        }

        for (var i = 0; i < t.Length; i++)
        {
            while (around.Count > 0 && i >= around.Peek().End) around.Pop();
            var x = t[i];
            if (x.Is("{") && x.Match > i)
            {
                var isKnown = named.TryGetValue(i, out var name);
                var keys = classes.Contains(i) || !isKnown && IsObject(t, i) && !IsType(i);
                around.Push((x.Match, isKnown ? name : keys ? GivenTo(t, i) : null, keys));
                continue;
            }
            if (x.Is("class") && !(i > 0 && t[i - 1].Text is "." or "?.") && i + 1 < t.Length && (t[i + 1].Is("{") || t[i + 1].Name || t[i + 1].Is("extends")))
            {
                var own = t[i + 1].Name ? i + 1 : -1;
                var open = BodyOf(t, i + 1);
                if (open < 0) continue;
                var name = own > 0 ? t[own].Text : GivenTo(t, i);
                named[open] = name ?? "class";
                classes.Add(open);
                found.Add(new Probe(Key(name ?? "class", i, t[open].Match), true, [], own > 0 ? own : i) { Offset = After(t, open) });
                continue;
            }
            if (x.Is("function") && !(i > 0 && t[i - 1].Text is "." or "?."))
            {
                var at = i + 1;
                if (at < t.Length && t[at].Is("*")) at++;
                var own = at < t.Length && t[at].Kind == TokKind.Word ? t[at].Text : null;
                if (own != null) at++;
                if (at < t.Length && t[at].Is("(") && t[at].Match > at) Function(own ?? GivenTo(t, i), i, at + 1, t[at].Match, Body(t[at].Match + 1), true);
                continue;
            }
            if (x.Is("=>") && i > 0)
            {
                var (from, a, b) = typed && Given(i) is > 0 and var close ? (t[close].Match, t[close].Match + 1, close) : t[i - 1].Is(")") && t[i - 1].Match >= 0 ? (t[i - 1].Match, t[i - 1].Match + 1, i - 1) : t[i - 1].Kind == TokKind.Word ? (i - 1, i - 1, i) : (-1, 0, 0);
                if (from < 0 || i + 1 >= t.Length) continue;
                if (IsType(from)) continue;
                if (from > 0 && t[from - 1].Is("async")) from--;
                Function(GivenTo(t, from), from, a, b, i + 1, false);
                continue;
            }
            if (!x.Is("(") || x.Match <= i || i == 0 || around.Count == 0 || !around.Peek().Keys) continue;
            // pay (order) { … } in a class or an object
            var key = i - 1;
            if (t[key].Is("]") && t[key].Match > 0) key = t[key].Match;
            else if (t[key].Kind is not (TokKind.Word or TokKind.String or TokKind.Number) || NoMethods.Contains(t[key].Text)) continue;
            var before = key > 0 ? t[key - 1] : default;
            if (!(before.Text is "{" or "}" or "," or ";" or "*" || BeforeMethods.Contains(before.Text ?? "") || t[key].NewLine && !before.Is("extends") && !before.Is("."))) continue;
            if (Body(x.Match + 1) is > 0 and var body && t[body].Is("{"))
                Function((before.Text is "get" or "set" ? before.Text + " " : "") + (key == i - 1 ? Project.Unquote(t[key].Text) : "[" + string.Concat(t[(key + 1)..(i - 2)].Select(w => w.Text)) + "]"), key, i + 1, x.Match, body, false);
        }
        return found;

        // told: (bill: Bill) => void, type Told = (bill: Bill) => void: a type, and no code.
        bool IsType(int i)
        {
            if (!typed || i < 2) return false;
            if (t[i - 1].Is(":")) return around.Count == 0 || !around.Peek().Keys || classes.Contains(t[around.Peek().End].Match);
            if (t[i - 1].Text is "|" or "&" or "<" or "as" or "satisfies" or "extends" or "keyof" or "new") return true;
            if (!t[i - 1].Is("=")) return false;
            var k = i - 2;
            if (t[k].Is(">")) while (k > 0 && !t[k].Is("<")) k--;
            while (k > 0 && !t[k].NewLine && !t[k].Is("type") && t[k].Kind != TokKind.End) k--;
            return t[k].Is("type") || k > 0 && t[k - 1].Is("type");
        }

        // The bracket before a written type of what it gives: (order): Bill =>
        int Given(int i)
        {
            for (var k = i - 1; k > 1 && i - k < 30 && t[k].Kind is not TokKind.End && !t[k].Is(",") && !t[k].Is("=") && !t[k].Is("=>"); k--)
            {
                if (t[k].Is(":") && t[k - 1].Is(")") && t[k - 1].Match >= 0) return k - 1;
                if (t[k].Kind == TokKind.Open) break;
                if (t[k].Kind == TokKind.Close && t[k].Match >= 0) k = t[k].Match;
            }
            return -1;
        }

        // Past a written type of what it gives: (order): Bill {
        int Body(int i)
        {
            if (i < t.Length && t[i].Is(":")) for (i++; i < t.Length && !t[i].Is("{") && t[i].Kind != TokKind.End; i++) if (t[i].Kind == TokKind.Open && t[i].Match > i) i = t[i].Match;
            return i < t.Length && t[i].Is("{") && t[i].Match > i ? i : -1;
        }

        // Where an expression ends, or its line.
        int End(int i)
        {
            var end = i;
            while (end < t.Length && t[end].Kind is not (TokKind.Close or TokKind.End) && !t[end].Is(",") && (end == i || !t[end].NewLine)) end = t[end].Match > end ? t[end].Match + 1 : end + 1;
            return end;
        }

        void Function(string? name, int from, int a, int b, int body, bool mayMake)
        {
            if (body < 0) return;
            var takes = new List<(string, int)>();
            foreach (var (p, q) in Project.SplitCommas(t, a, b)) Names(t, p, q, takes, 0);
            var block = t[body].Is("{") && t[body].Match > body;
            var key = Key(name, from, block ? t[body].Match : End(body));
            if (block) named[body] = name;
            var probe = new Probe(key, false, takes, a) { MayMake = mayMake };
            if (block)
            {
                // 'use strict' counts only as the first thing there.
                var strict = body + 1 < t.Length && t[body + 1].Kind == TokKind.String && (t[body + 2].Kind == TokKind.End || t[body + 2].NewLine || t[body + 2].Is("}"));
                probe = strict && t[body + 1].Start >= 0 ? probe with { Offset = t[body + 1].Start + t[body + 1].Text.Length, Before = ";" } : strict ? probe : probe with { Offset = After(t, body) };
            }
            else if (t[body].Start > 0) probe = probe with { Offset = t[body].Start, After = "?0:" };
            found.Add(probe);
        }
    }

    private static int After(Tok[] t, int brace) => t[brace].Start > 0 ? t[brace].Start + 1 : -1;

    /// <summary>The names that a parameter binds: { a, b: c = 1, ...rest }, [x, y] = [], order.</summary>
    private static void Names(Tok[] t, int a, int b, List<(string, int)> into, int depth)
    {
        while (a < b && (t[a].Text is "..." or "public" or "private" or "protected" or "readonly" or "override") && (t[a].Is("...") || a + 1 < b && t[a + 1].Kind is TokKind.Word or TokKind.Open)) a++;
        if (a >= b || depth > 6) return;
        if (t[a].Kind == TokKind.Word) { if (t[a].Text != "this" && t[a].Start >= 0) into.Add((t[a].Text, a)); return; }
        if (t[a].Kind != TokKind.Open || t[a].Match <= a || t[a].Match >= b) return;
        foreach (var (p, q) in Project.SplitCommas(t, a + 1, t[a].Match))
        {
            var from = p;
            if (t[a].Is("{"))
            {
                var key = t[p].Is("[") && t[p].Match > p ? t[p].Match : p;
                if (key + 1 < q && t[key + 1].Is(":")) from = key + 2;
            }
            Names(t, from, q, into, depth + 1);
        }
    }

    /// <summary>The name a function, class or object is given: const pay = …, exports.pay = …, { pay: … }, export default …; null for none.</summary>
    private static string? GivenTo(Tok[] t, int i)
    {
        var k = i - 1;
        if (k > 0 && t[k].Is("async")) k--;
        if (k >= 0 && t[k].Is("default")) return "default";
        if (k < 1 || t[k].Text is not ("=" or ":")) return null;
        if (t[k].Is(":")) return t[k - 1].Kind is TokKind.Word or TokKind.String && k > 1 && t[k - 2].Text is "{" or "," ? Project.Unquote(t[k - 1].Text) : null;
        var from = k - 1;
        if (t[from].Kind != TokKind.Word) return null;
        while (from > 1 && t[from - 1].Is(".") && t[from - 2].Kind == TokKind.Word) from -= 2;
        return string.Concat(t[from..k].Select(x => x.Text));
    }

    /// <summary>Whether a brace opens an object, and not a block of statements.</summary>
    private static bool IsObject(Tok[] t, int i)
        => i > 0 && t[i - 1].Text is "=" or "(" or "," or ":" or "[" or "?" or "&&" or "||" or "??" or "return" or "default" or "..." or "yield" or "await";

    /// <summary>The brace that a class's body starts with.</summary>
    private static int BodyOf(Tok[] t, int i)
    {
        for (; i < t.Length && t[i].Kind != TokKind.End; i++)
        {
            if (t[i].Is("{")) return t[i].Match > i ? i : -1;
            if (t[i].Is("class")) { i = BodyOf(t, i + 1); if (i < 0) return -1; i = t[i].Match; }
            else if (t[i].Kind == TokKind.Open && t[i].Match > i) i = t[i].Match;
        }
        return -1;
    }

    private static string TextId(Tok[] t, int from, int to)
    {
        var hash = 2166136261u;
        for (var i = from; i < to && i < t.Length; i++)
        {
            foreach (var c in t[i].Text) hash = (hash ^ c) * 16777619u;
            hash = (hash ^ 32) * 16777619u;
        }
        return hash.ToString("x8");
    }
}

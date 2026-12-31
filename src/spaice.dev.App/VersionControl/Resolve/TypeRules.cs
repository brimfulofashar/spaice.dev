namespace VersionControl.Resolve;

/// <summary>
/// Whether a parameter takes a value, by the rules of the language: the same type, one that builds on it or carries it
/// out, what converts by itself, and anything where the parameter takes anything. The answer is null when it is not
/// certain: a type that is not of the project and not in the language's lists, a type parameter, a union.
/// </summary>
internal static class TypeRules
{
    // What a literal is; '#' keeps them apart from names in the code.
    public static readonly Ty Whole = new() { Name = "#whole", Exact = true }, Real = new() { Name = "#real", Exact = true }, Number = new() { Name = "#number", Exact = true },
        Text = new() { Name = "#text", Exact = true }, Letter = new() { Name = "#char", Exact = true }, Bool = new() { Name = "#bool", Exact = true };

    public static bool? Takes(ResolveRules r, Ty? want, Ty? has, int depth = 0)
    {
        if (!r.ChecksTypes || want == null || has == null || depth > 6) return null;
        want = Meaning(want);
        has = Meaning(has);
        if (want.Of.Length == 0 && NameOf(r, want) is { } any && r.AnyType.Contains(any)) return true;
        if (!want.Exact || !has.Exact || want.Soft || has.Soft || want.Static || has.Static) return null;
        if (want.Pointer != has.Pointer && want.Of.Length == 0 && has.Of.Length == 0) return null;
        if (want.Of.Length > 1 || has.Of.Length > 1) return null;
        return (want.Of.Length, has.Of.Length) switch
        {
            (1, 1) => Own(r, want, has, depth),
            // A library's own type, named in an import: it is none of the project's, and no string or number.
            (1, 0) when r.SealsBasics && NameOf(r, has) is { } lib && lib[0] != '#' && !r.Closed.Contains(lib) && !r.AnyType.Contains(lib) && lib is not ("string" or "number") => Plain(want.Of[0]) && !r.Structural.Contains(want.Of[0].Kind) ? false : null,
            (0, 0) when r.SealsBasics && NameOf(r, want) is { } basic && Single(r, basic) && NameOf(r, has) is { } lib && lib[0] != '#' && !r.Named.Contains(lib) && !r.AnyType.Contains(lib) && lib is not ("string" or "number") => false,
            (0, 0) => Plain(r, want, has, depth),
            (1, 0) => PlainToOwn(r, want.Of[0], NameOf(r, has)),
            // It names no base type from outside, so it is nothing of the library's.
            (0, 1) when r.SealsBasics && NameOf(r, want) is { } lib && !r.Named.Contains(lib) => Plain(has.Of[0]) && Known(has.Of[0], 0) && !Extra(has.Of[0]) && r.Structural.Count == 0 ? false : null,
            _ => OwnToPlain(r, NameOf(r, want), has.Of[0]),
        };
    }

    /// <summary>Enums and records build on something of the library without saying so.</summary>
    private static bool Extra(Symbol s) => s.IsEnum || s.Kind is "enum" or "record";

    /// <summary>A number, a text, a character or a bool.</summary>
    private static bool Single(ResolveRules r, string name) => r.Numbers.Contains(name) || r.Texts.Contains(name) || r.Chars.Contains(name) || r.Bools.Contains(name);

    /// <summary>What an alias stands for.</summary>
    private static Ty Meaning(Ty t)
    {
        for (var k = 0; k < 8 && t is { Of: [{ AliasOf: { } real } named], Args.Length: 0 } && named.Code.Rules.Typed != TypePlace.Space && !real.Of.Contains(t.Of[0]); k++) t = real with { Static = t.Static, Soft = t.Soft, Exact = real.Exact && t.Exact, Pointer = real.Pointer || t.Pointer };
        return t;
    }

    /// <summary>The name a library type goes by, without what it stands in: System.String and String are string.</summary>
    private static string? NameOf(ResolveRules r, Ty t)
    {
        if (t.Of.Length > 0 || t.Name is not { Length: > 0 } name) return null;
        name = name.TrimStart('?');
        return name.Length == 0 ? null : r.SameType.GetValueOrDefault(name, name);
    }

    /// <summary>What + - * / % give: "a" + x is a string, and numbers of one type stay that.</summary>
    public static Ty? Sum(ResolveRules r, List<Ty?> parts, bool plus)
    {
        var names = parts.Select(p => p is { Exact: true, Soft: false, Static: false } ? NameOf(r, p) : null).ToList();
        if (plus && r.Joins && names.Any(n => n == "string" || n != null && r.Texts.Contains(n))) return new Ty { Name = r.Texts[0], Foreign = true, Exact = true };
        if (names.Any(n => n == null || n != "number" && !r.Numbers.Contains(n))) return null;
        var typed = names.Where(n => n != "number").Distinct().ToList();
        // byte + byte is an int in some languages; 1 + 1.5 can be either.
        return typed.Count == 1 && r.Numbers.Take(4).Contains(typed[0]!) == false | typed[0] is "int" or "Int" ? new Ty { Name = typed[0], Foreign = true, Exact = true } : null;
    }

    // ---- types of the project ----------------------------------------------------------------------------------

    private static bool? Own(ResolveRules r, Ty want, Ty has, int depth)
    {
        Symbol w = want.Of[0], h = has.Of[0];
        if (w == h)
        {
            // Box<Order> for a Box<Ticket>
            if (want.Args.Length == has.Args.Length)
                for (var k = 0; k < want.Args.Length; k++) if (Takes(r, want.Args[k], has.Args[k], depth + 1) == false && Takes(r, has.Args[k], want.Args[k], depth + 1) == false) return false;
            return true;
        }
        if (w.Name == h.Name) return null; // one of several builds, or half of a partial type
        // Go: a struct that embeds another is none of it.
        if (r.Typed == TypePlace.Space && !r.Structural.Contains(w.Kind)) return Plain(w) && Plain(h) ? false : null;
        if (BuildsOn(h, w, 0)) return true;
        // Go: a type made from another has its own methods only; a struct also those of what it embeds.
        if (r.Structural.Contains(w.Kind) && h.Role == Role.Type && h.AliasOf is not { Of.Length: > 0 }) return Known(h, 0) ? HasMembersOf(w, h) : null;
        // What it builds on outside the project knows nothing of the project's types.
        if (!Plain(w) || !Plain(h) || !h.IsUnit && h.Bases.Count == 0 && !r.Structural.Contains("all") || r.Structural.Contains("all") && !Known(h, 0)) return null;
        if (r.Structural.Contains("all")) return HasMembersOf(w, h);
        // if (x is Order) pay(x): x is an order there, whatever it was declared as.
        if (r.Narrows && BuildsOn(w, h, 0)) return null;
        if (r.OpenTypes.Contains(w.Kind)) return CarriesOut(w, h) ? true : false;
        return Converts(w, h) ? null : false;
    }

    /// <summary>A class, an interface, a struct: something a value has as its type, with nothing that makes it special.</summary>
    private static bool Plain(Symbol s) => s.Role == Role.Type && s.AliasOf == null && s.Kind is not ("delegate" or "namespace" or "module" or "object" or "extension" or "mixin" or "type" or "typealias" or "union" or "newtype" or "impl" or "outside");

    private static bool BuildsOn(Symbol s, Symbol on, int depth)
        => depth < 20 && s.Bases.SelectMany(b => b.AliasOfAll()).Any(b => b == on || b != s && (b.Name == on.Name && b.Label == on.Label || BuildsOn(b, on, depth + 1)));

    /// <summary>Everything it builds on is in the project, or at least named there and found.</summary>
    private static bool Known(Symbol s, int depth)
        => depth < 20 && !s.OutsideBase && s.Bases.All(b => b.Of.Length > 0 && b.AliasOfAll().All(o => o == s || Known(o, depth + 1)));

    /// <summary>Go's interfaces and all of TypeScript: what has the members is one.</summary>
    private static bool? HasMembersOf(Symbol want, Symbol has)
    {
        if (!Known(want, 0)) return null;
        var given = Everything(has).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var m in Everything(want))
        {
            if (m.IsConstructor || given.Contains(m.Name) || m.Role == Role.Type || m.Code.Rules.Embeds.Contains(m.Kind)) continue;
            if (At(m) < 0 || m.Kind is "indexer" or "call" or "construct") return null;
            if (CanBeLeftOut(m)) continue;
            return false;
        }
        return true;
    }

    private static int At(Symbol m) => m.NameAt >= 0 ? m.NameAt : m.StandsAt;

    /// <summary>note?: string</summary>
    private static bool CanBeLeftOut(Symbol m) => At(m) + 1 < m.Code.T.Length && m.Code.T[At(m) + 1].Text is "?" or "?:";

    private static IEnumerable<Symbol> Everything(Symbol s, int depth = 0)
        => (s.Members?.Values.SelectMany(m => m) ?? Enumerable.Empty<Symbol>()).Concat(depth > 12 ? Enumerable.Empty<Symbol>() : s.Bases.SelectMany(b => b.AliasOfAll()).Where(b => b != s).SelectMany(b => Everything(b, depth + 1)));

    private static bool CarriesOut(Symbol want, Symbol has) => BuildsOn(has, want, 0);

    /// <summary>One of the two says how the other becomes one: implicit operator, a constructor with one parameter in C++.</summary>
    private static bool Converts(Symbol want, Symbol? has, string? plain = null)
    {
        var c = want.Code.Rules.Include.Count > 0;
        // public static implicit operator Money(Ticket t): it names both.
        bool Says(Symbol s, Symbol? other, string? name) => s.Members != null && s.Members.Values.SelectMany(m => m).Any(m =>
            (Project.Says(m, "implicit") || m.Kind == "operator" && m.IsUnit && Project.Mentions(m, "implicit"))
                && (other == null ? name == null || name[0] == '#' || Project.Mentions(m, name) : !m.IsUnit || Lineage(other).Any(o => Project.Mentions(m, o.Name)))
            || c && m.Name.StartsWith("operator", StringComparison.Ordinal));
        bool Made(Symbol s) => c && s.Members != null && s.Members.Values.SelectMany(m => m).Any(m => m.IsConstructor && m.Parameters is { Count: > 0 } ps && ps.Count(p => !p.Optional && !p.Rest) <= 1 && !Project.Says(m, "explicit"));
        return Lineage(want).Any(s => Says(s, has, plain) || Made(s)) || has != null && Lineage(has).Any(s => Says(s, want == has ? null : want, plain)) || want.Code.Rules.HasImplicits;
    }

    private static IEnumerable<Symbol> Lineage(Symbol s, int depth = 0)
        => new[] { s }.Concat(depth > 12 ? Enumerable.Empty<Symbol>() : s.Bases.SelectMany(b => b.Of).Where(b => b != s).SelectMany(b => Lineage(b, depth + 1)));

    // ---- the language's own types --------------------------------------------------------------------------------

    private static bool? Plain(ResolveRules r, Ty want, Ty has, int depth)
    {
        if (NameOf(r, want) is not { } w || NameOf(r, has) is not { } h) return null;
        if (w == h)
        {
            if (want.Args.Length == has.Args.Length)
                for (var k = 0; k < want.Args.Length; k++) if (Takes(r, want.Args[k], has.Args[k], depth + 1) == false && Takes(r, has.Args[k], want.Args[k], depth + 1) == false) return false;
            return true;
        }
        if (h[0] == '#' || h == "number" && !r.Numbers.Contains(h))
        {
            if (!r.Closed.Contains(w)) return r.Collections.Contains(w) && h != "#text" ? false : null;
            return h switch
            {
                "#whole" or "#number" or "number" => r.Numbers.Contains(w) || r.Chars.Contains(w) && h == "#whole",
                "#real" => r.Reals.Contains(w),
                "#char" => r.Chars.Contains(w) || r.Numbers.Contains(w) || r.Texts.Contains(w) && r.Chars.Count == 0,
                "#text" => r.Texts.Contains(w) || r.Texts.Any(t => Fits(r, t, w)),
                _ => r.Bools.Contains(w) || r.Bools.Any(t => Fits(r, t, w)),
            };
        }
        // What a literal gave a local variable its type: "a" is the first of the language's text types.
        if (h == "string" && !r.Closed.Contains(h) && r.Texts.Count > 0) h = r.Texts[0];
        if (h == w) return true;
        if (Fits(r, h, w))
        {
            // List<Order> for an IEnumerable<Ticket>
            if (want.Args.Length == 1 && has.Args.Length == 1 && Takes(r, want.Args[0], has.Args[0], depth + 1) == false && Takes(r, has.Args[0], want.Args[0], depth + 1) == false) return false;
            return true;
        }
        // An object, or something seen as one of the general kinds, has to be cast to be more; some languages do it after a test.
        if (r.AnyType.Contains(h)) return !r.Narrows && h != "dynamic" && r.Closed.Contains(w) ? false : null;
        if (r.Collections.Contains(h) && !r.Closed.Contains(h)) return !r.Narrows && r.Closed.Contains(w) ? false : null;
        return (r.Closed.Contains(w) || r.Collections.Contains(w)) && r.Closed.Contains(h) ? false : null;
    }

    private static bool Fits(ResolveRules r, string has, string want)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { has };
        var next = new Stack<string>();
        next.Push(has);
        while (next.Count > 0)
            foreach (var to in r.Fits.GetValueOrDefault(next.Pop()) ?? Array.Empty<string>())
            {
                if (to == want) return true;
                if (seen.Add(to)) next.Push(to);
            }
        return false;
    }

    /// <summary>pay("a") for an Order.</summary>
    private static bool? PlainToOwn(ResolveRules r, Symbol want, string? has)
    {
        if (has != null && r.AnyType.Contains(has)) return !r.Narrows && has != "dynamic" && Plain(want) && !Converts(want, null) ? false : null;
        if (has == null || !(has[0] == '#' || r.Closed.Contains(has) || has is "string" or "number")) return null;
        if (!Plain(want) || want.IsEnum || want.Kind == "enum" || r.OpenTypes.Contains(want.Kind) || Converts(want, null, has)) return null;
        if (r.Structural.Contains(want.Kind) || r.Structural.Contains("all"))
        {
            // Every value is one without members; a string has a length.
            return Known(want, 0) && Everything(want).Any(m => !m.IsConstructor && At(m) >= 0 && !m.Code.Rules.Embeds.Contains(m.Kind) && m.Name is not ("length" or "toString" or "valueOf" or "name" or "size" or "at" or "slice" or "concat" or "indexOf")
                && !CanBeLeftOut(m)) ? false : null;
        }
        // struct Help: ExpressibleByStringLiteral
        return Known(want, 0) || r.OpenTypes.Count == 0 && want.Kind is "class" or "struct" or "record" ? false : null;
    }

    /// <summary>pay(order) for a string.</summary>
    private static bool? OwnToPlain(ResolveRules r, string? want, Symbol has)
    {
        if (want == null || !(r.Closed.Contains(want) || r.Named.Contains(want) && !r.Structural.Contains("all") && !r.AssignDeclares) || !Plain(has) || Converts(has, has, want)) return null;
        // class Orders: List<Order>; nothing builds on int or string in a language that seals them.
        if ((!Known(has, 0) || Extra(has)) && !((r.SealsBasics || Known(has, 0)) && Single(r, want))) return null;
        if ((has.IsEnum || has.Kind == "enum") && r.OpenEnumTypes) return null;
        if (r.Bools.Contains(want) && r.Include.Count > 0) return null; // C++: any pointer is a bool
        if (has.Members?.ContainsKey("__toString") == true) return null;
        return false;
    }

    /// <summary>All the types a base type can stand for, through its aliases.</summary>
    private static IEnumerable<Symbol> AliasOfAll(this Ty b) => b.Of.SelectMany(o => o.AliasOf is { Of.Length: > 0 } real && !real.Of.Contains(o) ? real.Of : new[] { o });
}

namespace VersionControl.Resolve;

/// <summary>What a type promises by the types it builds on, and does not have.</summary>
internal sealed partial class Project
{
    private static readonly HashSet<string> Contracts = new(StringComparer.Ordinal) { "interface", "trait", "protocol" };

    /// <summary>Members without a body in an interface or abstract class of the project that a type building on it lacks.</summary>
    public List<Unfulfilled> Unfulfilled()
    {
        var found = new List<Unfulfilled>();
        foreach (var type in Symbols)
        {
            if (type.Role != Role.Type || type.IsEnum || !type.IsUnit || type.Bases.Count == 0 || type.OutsideBase || Contracts.Contains(type.Kind) || Mentions(type, "abstract", type.NameAt) || Mentions(type, "sealed", type.NameAt) && type.Code.Rules.GenericOpen == "[") continue;
            // Order(repo: Repo) : Repo by repo has every member of repo.
            if (type.Code.Rules.Declare.Contains("val") && Header(type).Any(t => t.Is("by"))) continue;
            var line = Lineage(type, new HashSet<Symbol>());
            if (line == null) continue;
            foreach (var b in line)
            {
                if (b == type || b.Members == null) continue;
                foreach (var m in b.Members.Values.SelectMany(x => x))
                {
                    if (m.Role != Role.Callable || m.Parameters == null || m.IsConstructor || !Bodyless(m, b)) continue;
                    var same = line.Where(x => x.Members != null).SelectMany(x => x.Members!.TryGetValue(m.Name, out var own) ? own : Enumerable.Empty<Symbol>()).Where(x => x != m && !Bodyless(x, x.Owner!)).ToList();
                    if (same.Any(x => x.Role != Role.Callable || x.Parameters == null || x.Parameters.Count == m.Parameters.Count && !OtherTypes(m, x))) continue;
                    found.Add(new Unfulfilled(type, m, same.FirstOrDefault()));
                }
            }
        }
        return found;
    }

    /// <summary>It cannot be called with what the interface says it is called with.</summary>
    private static bool OtherTypes(Symbol asked, Symbol has)
        => asked.Parameters!.Zip(has.Parameters!).Any(p => TypeRules.Takes(has.Code.Rules, p.Second.Declared, p.First.Declared) == false);

    /// <summary>The type and all it builds on, or null when part of that is not in the project.</summary>
    private static List<Symbol>? Lineage(Symbol type, HashSet<Symbol> seen)
    {
        if (!seen.Add(type)) return new List<Symbol>();
        if (type.OutsideBase || type.AliasOf != null) return null;
        var list = new List<Symbol> { type };
        foreach (var b in type.Bases)
        {
            if (b.Of.Length != 1) return null;
            if (Lineage(b.Of[0], seen) is not { } more) return null;
            list.AddRange(more);
        }
        return list;
    }

    private static IEnumerable<Tok> Header(Symbol s)
    {
        for (var i = s.NameAt; i >= 0 && i < s.Code.T.Length && !s.Code.T[i].Is("{"); i++) yield return s.Code.T[i];
    }

    private static bool Mentions(Symbol s, string word, int before)
    {
        for (var i = before - 1; i >= 0 && i > before - 12 && s.Code.T[i].Kind == TokKind.Word; i--) if (s.Code.T[i].Is(word)) return true;
        return false;
    }

    private static bool Bodyless(Symbol m, Symbol owner)
    {
        var contract = Contracts.Contains(owner.Kind);
        if (!contract && !Says(m, "abstract")) return false;
        if (m.Kind.Contains("static", StringComparison.Ordinal) || Says(m, "static")) return false;
        var t = m.Code.T;
        var i = m.NameAt + 1;
        while (i > 0 && i < t.Length && !t[i].Is("(")) { if (t[i].Kind == TokKind.End || t[i].Is("{")) return false; i = t[i].Match > i ? t[i].Match + 1 : i + 1; }
        if (i <= 0 || i >= t.Length || t[i].Match < i) return false;
        for (i = t[i].Match + 1; i < t.Length; i = t[i].Match > i ? t[i].Match + 1 : i + 1)
        {
            if (t[i].Is("{") || t[i].Is("=>") || t[i].Is("=")) return false;
            if (t[i].Kind is TokKind.End or TokKind.Close) return true;
            if (t[i].NewLine && m.Code.Rules.LineEnds && !t[i].Is(":") && !t[i - 1].Is(":")) return true;
        }
        return true;
    }
}

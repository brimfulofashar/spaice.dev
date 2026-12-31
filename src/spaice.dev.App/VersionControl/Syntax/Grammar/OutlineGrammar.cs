using System.Text;

namespace VersionControl.Syntax.Grammar;

/// <summary>
/// A compiled outline grammar: the syntax productions as a context-free grammar over tokens, plus the
/// lexer for the token productions.
///
/// Annotations live in doc comments, which rr shows but does not interpret:
///   /** @unit kind */            the production is a unit (namespace, class, method, ...)
///   /** @name Rule */            ... named by the text of the first Rule (or token) inside it
///   /** @name "text" */          ... or by fixed text
///   /** @container */            ... whose members are units of their own
///   /** @unquote */              ... with the quotes around a string name removed
///   /** @trim $ */               ... with these leading characters removed from the name ($count → count)
///   /** @strip-qualifier : */    ... without its qualifier: everything up to the last ':' ($env:PATH → PATH)
///   /** @until = */              ... cut at the first '=' (a shell word VERSION="1.0" → VERSION)
///   /** @kind-if-named-like-parent constructor */   another kind when its name equals its parent's
///   /** @water */                skipped text, never a unit: it matches as much as it can, and --trace shows it
///   /** @builtin group */        any token, or a whole bracketed group (brackets from &lt;?brackets?&gt;)
///   /** @builtin any */          any single token
///   /** @builtin closer */       a closing bracket (for skipping stray ones at the top level)
///   /** @identifier */           (token production) its tokens are identifiers, for references and renames
/// Grammar-level instructions, before the first production:
///   &lt;?brackets ( ) [ ] { }?&gt;   token pairs that group; a token name (INDENT) pairs by kind
///   &lt;?layout …?&gt;                Python/Scala indentation, Go semicolons
///   &lt;?case-insensitive?&gt;       literals match regardless of case (SQL, PowerShell)
/// Syntax-level instructions: &lt;?eol?&gt; (a line break comes next), &lt;?sameline?&gt; (none does) and
/// &lt;?adjacent?&gt; (no white space at all before the next token).
/// </summary>
public sealed class OutlineGrammar
{
    internal readonly List<Node> Nodes = new();
    internal readonly Dictionary<string, RuleNode> Rules = new();
    internal RuleNode Start = null!;
    public Lexer Lexer { get; private set; } = null!;
    public EbnfGrammar Source { get; }
    public IReadOnlyList<string> Warnings => _warnings;
    private readonly List<string> _warnings = new();
    internal ulong IdentifierKinds;
    internal readonly List<(string Open, string Close, bool ByKind)> Brackets = new();
    public HashSet<string> ContainerKinds { get; } = new(StringComparer.Ordinal);
    public HashSet<string> UnitKinds { get; } = new(StringComparer.Ordinal);

    private OutlineGrammar(EbnfGrammar g) => Source = g;

    public static OutlineGrammar Load(string path) => Compile(EbnfGrammar.Parse(File.ReadAllText(path), Path.GetFileName(path)));

    public static OutlineGrammar Compile(EbnfGrammar g)
    {
        var og = new OutlineGrammar(g);
        og.Build();
        return og;
    }

    private bool IsEnd(string tokenName)
        => Source.Tokens.FirstOrDefault(t => t.Name == tokenName)?.Body is EndOfInput;

    private void Build()
    {
        var g = Source;
        Add(_eps);
        var tokenNames = new HashSet<string>(g.Tokens.Select(p => p.Name), StringComparer.Ordinal);
        foreach (var p in g.Syntax)
        {
            if (Rules.ContainsKey(p.Name)) throw new EbnfException($"production '{p.Name}' is defined twice");
            if (tokenNames.Contains(p.Name)) throw new EbnfException($"'{p.Name}' is defined both before and after <?TOKENS?>");
            var r = new RuleNode { Production = p, Name = p.Name };
            Add(r);
            Rules[p.Name] = r;
        }
        Start = Rules[g.Syntax.First().Name];

        // Literals and token names used by the syntax.
        var literals = new List<string>();
        var literalIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var usedTokens = new List<string>();
        void Scan(Expr e)
        {
            switch (e)
            {
                case Literal l when !literalIndex.ContainsKey(l.Value): literalIndex[l.Value] = literals.Count; literals.Add(l.Value); break;
                case NameRef n when !Rules.ContainsKey(n.Name):
                    if (!tokenNames.Contains(n.Name)) throw new EbnfException($"'{n.Name}' is used but not defined");
                    if (IsEnd(n.Name)) break;
                    if (!usedTokens.Contains(n.Name)) usedTokens.Add(n.Name);
                    break;
                case Seq s: foreach (var i in s.Items) Scan(i); break;
                case Choice c: foreach (var a in c.Alternatives) Scan(a); break;
                case Repeat rp: Scan(rp.Item); break;
                case Difference d: Scan(d.Left); Scan(d.Right); break;
                case SeparatedList sl: Scan(sl.Item); Scan(sl.Separator); break;
                case LookAhead la: Scan(la.Main); Scan(la.Ahead); break;
            }
        }
        foreach (var p in g.Syntax.Where(p => !p.Tags.ContainsKey("builtin"))) Scan(p.Body);
        var namedBySyntax = usedTokens.ToList();
        foreach (var p in g.Syntax.Where(p => p.Tags.ContainsKey("builtin"))) Scan(p.Body);
        // Literals a layout inserts (Go's ';') must be known even if unused elsewhere.
        foreach (var l in g.Settings("layout"))
            if (l.StartsWith("semicolons", StringComparison.Ordinal) && !literalIndex.ContainsKey(";")) { literalIndex[";"] = literals.Count; literals.Add(";"); }

        // Token productions tagged @identifier count even if only units name them.
        foreach (var p in g.Tokens.Where(p => p.Tags.ContainsKey("identifier") && !usedTokens.Contains(p.Name))) usedTokens.Add(p.Name);
        var layoutTokens = new[] { "INDENT", "DEDENT", "NEWLINE" };
        foreach (var t in layoutTokens) if (tokenNames.Contains(t) && !usedTokens.Contains(t)) usedTokens.Add(t);

        Lexer = new Lexer(g, usedTokens, literals, g.Setting("case-insensitive") != null, namedBySyntax);
        foreach (var p in g.Tokens.Where(p => p.Tags.ContainsKey("identifier")))
        {
            var k = Lexer.KindIndex(p.Name);
            if (k >= 0) IdentifierKinds |= 1UL << k;
        }

        var brackets = (g.Setting("brackets") ?? "( ) [ ] { }").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (brackets.Length % 2 != 0) throw new EbnfException("<?brackets?> needs pairs of opener and closer");
        for (var i = 0; i < brackets.Length; i += 2)
            Brackets.Add((brackets[i], brackets[i + 1], Lexer.KindIndex(brackets[i]) >= 0));

        foreach (var r in Rules.Values)
        {
            var p = r.Production;
            if (p.Tags.TryGetValue("builtin", out var b))
            {
                r.Body = b switch
                {
                    "group" => Add(new GroupNode()),
                    "any" => Add(new AnyNode()),
                    "closer" => Add(new CloserNode()),
                    _ => throw new EbnfException($"'{p.Name}': unknown @builtin '{b}' (known: group, any, closer)"),
                };
                continue;
            }
            r.Body = Compile(p.Body, literalIndex, p.Name);
            r.Water = p.Tags.ContainsKey("water");
            if (p.Tags.TryGetValue("unit", out var kind))
            {
                kind = kind.Trim('"');
                if (kind.Length == 0) throw new EbnfException($"'{p.Name}': @unit needs a kind, e.g. @unit class");
                r.UnitKind = kind;
                UnitKinds.Add(kind);
                if (p.Tags.ContainsKey("container")) ContainerKinds.Add(kind);
                if (p.Tags.TryGetValue("name", out var name))
                {
                    if (name.Length > 1 && name[0] == '"' && name[^1] == '"') r.FixedName = name[1..^1];
                    else
                    {
                        if (!Rules.ContainsKey(name) && Lexer.KindIndex(name) < 0)
                            throw new EbnfException($"'{p.Name}': @name {name} is neither a production nor a token used by the syntax");
                        r.NameRule = name;
                    }
                }
                else throw new EbnfException($"'{p.Name}': a @unit needs a @name");
                if (p.Tags.TryGetValue("kind-if-named-like-parent", out var alt) && alt.Length > 0) r.KindIfNamedLikeParent = alt;
                r.Unquote = p.Tags.ContainsKey("unquote");
                if (p.Tags.TryGetValue("trim", out var trim) && trim.Length > 0) r.Trim = trim.Trim('"');
                if (p.Tags.TryGetValue("strip-qualifier", out var qual) && qual.Length > 0) r.Qualifier = qual.Trim('"');
                if (p.Tags.TryGetValue("until", out var until) && until.Length > 0) r.Until = until.Trim('"');
            }
        }

        CheckLeftRecursion();
        ComputeFirstSets(literals.Count);
        foreach (var r in Rules.Values.Where(r => r != Start && !Referenced(r)))
            _warnings.Add($"'{r.Name}' is never used");
        _warnings.AddRange(g.Warnings);
    }

    private bool Referenced(RuleNode r) => Nodes.Any(n => n switch
    {
        SeqNode s => s.A == r || s.B == r,
        AltNode a => a.Items.Contains(r),
        OptNode o => o.Item == r,
        StarNode st => st.Item == r,
        DiffNode d => d.A == r || d.B == r,
        LookNode l => l.A == r || l.B == r,
        RuleNode other => other.Body == r,
        _ => false,
    });

    private T Add<T>(T n) where T : Node
    {
        n.Id = Nodes.Count;
        Nodes.Add(n);
        return n;
    }

    private readonly EpsNode _eps = new();
    private readonly Dictionary<int, LitNode> _lits = new();
    private readonly Dictionary<int, TokNode> _toks = new();

    private Node Compile(Expr e, Dictionary<string, int> literals, string where)
    {
        switch (e)
        {
            case Literal l:
            {
                var id = literals[l.Value];
                return _lits.TryGetValue(id, out var ln) ? ln : _lits[id] = Add(new LitNode { Literal = id, Text = l.Value });
            }
            case NameRef n:
            {
                if (Rules.TryGetValue(n.Name, out var r)) return r;
                if (IsEnd(n.Name)) return Add(new EndNode());
                var k = Lexer.KindIndex(n.Name);
                if (k < 0) throw new EbnfException($"'{where}': token '{n.Name}' is not available");
                return _toks.TryGetValue(k, out var tn) ? tn : _toks[k] = Add(new TokNode { Kind = k, Name = n.Name });
            }
            case Seq s:
            {
                if (s.Items.Count == 0) return _eps;
                Node acc = Compile(s.Items[^1], literals, where);
                for (var i = s.Items.Count - 2; i >= 0; i--)
                    acc = Add(new SeqNode { A = Compile(s.Items[i], literals, where), B = acc });
                return acc;
            }
            case Choice c:
                return Add(new AltNode { Items = c.Alternatives.Select(a => Compile(a, literals, where)).ToArray(), Ordered = c.Ordered });
            case Repeat rp:
            {
                var item = Compile(rp.Item, literals, where);
                return rp.Op switch
                {
                    '?' => Add(new OptNode { Item = item }),
                    '*' => Add(new StarNode { Item = item }),
                    _ => Add(new SeqNode { A = item, B = Add(new StarNode { Item = item }) }),
                };
            }
            case SeparatedList sl:
            {
                var item = Compile(sl.Item, literals, where);
                var sep = Compile(sl.Separator, literals, where);
                var list = Add(new SeqNode { A = item, B = Add(new StarNode { Item = Add(new SeqNode { A = sep, B = item }) }) });
                return sl.AtLeastOne ? list : Add(new OptNode { Item = list });
            }
            case Difference d:
                return Add(new DiffNode { A = Compile(d.Left, literals, where), B = Compile(d.Right, literals, where) });
            case LookAhead la:
                return Add(new LookNode { A = Compile(la.Main, literals, where), B = Compile(la.Ahead, literals, where) });
            case EndOfInput:
                return Add(new EndNode());
            case Instruction { Target: "eol" }:
                return Add(new EolNode { SameLine = false });
            case Instruction { Target: "sameline" }:
                return Add(new EolNode { SameLine = true });
            case Instruction { Target: "adjacent" }:
                return Add(new EolNode { Adjacent = true });
            case Instruction pi:
                throw new EbnfException($"'{where}': <?{pi.Target}?> is not understood in syntax rules (use <?eol?>, <?sameline?> or <?adjacent?>)");
            case CharSet:
                throw new EbnfException($"'{where}': character classes belong after <?TOKENS?>");
            default:
                throw new EbnfException($"'{where}': unsupported construct {e.GetType().Name}");
        }
    }

    /// <summary>Rejects left recursion: a rule reachable from itself without consuming a token.</summary>
    private void CheckLeftRecursion()
    {
        var nullable = new Dictionary<Node, bool>();
        foreach (var n in Nodes) nullable[n] = false;
        bool Get(Node n) => nullable.TryGetValue(n, out var v) && v;
        bool Compute(Node n) => n switch
        {
            EpsNode or OptNode or StarNode or EolNode or EndNode => true,
            SeqNode s => Get(s.A) && Get(s.B),
            AltNode a => a.Items.Any(Get),
            RuleNode r => r.Body != null && Get(r.Body),
            DiffNode d => Get(d.A),
            LookNode l => Get(l.A),
            _ => false,
        };
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var n in Nodes)
                if (!nullable[n] && Compute(n)) { nullable[n] = true; changed = true; }
        }
        bool Nullable(Node n) => Get(n);

        IEnumerable<Node> First(Node n) => n switch
        {
            SeqNode s => Nullable(s.A) ? new[] { s.A, s.B } : new[] { s.A },
            AltNode a => a.Items,
            OptNode o => new[] { o.Item },
            StarNode st => new[] { st.Item },
            RuleNode r => r.Body != null ? new[] { r.Body } : Array.Empty<Node>(),
            DiffNode d => new[] { d.A },
            LookNode l => new[] { l.A },
            _ => Array.Empty<Node>(),
        };
        foreach (var rule in Rules.Values)
        {
            var seen = new HashSet<Node>();
            var stack = new Stack<Node>(First(rule));
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (n == rule) throw new EbnfException($"'{rule.Name}' is left-recursive; rewrite it with repetition (A ::= B C*)");
                if (!seen.Add(n)) continue;
                foreach (var f in First(n)) stack.Push(f);
            }
        }
    }

    public bool IsContainer(string kind) => ContainerKinds.Contains(kind);

    /// <summary>FIRST sets and nullability, to a fixed point.</summary>
    private void ComputeFirstSets(int literalCount)
    {
        var words = (literalCount + 63) / 64;
        foreach (var n in Nodes) n.FirstLiterals = new ulong[words];
        for (var changed = true; changed;)
        {
            changed = false;
            foreach (var n in Nodes)
            {
                var nullable = n.Nullable;
                var all = n.FirstAll;
                var kinds = n.FirstKinds;
                var lits = (ulong[])n.FirstLiterals.Clone();
                void From(Node m)
                {
                    all |= m.FirstAll;
                    kinds |= m.FirstKinds;
                    for (var i = 0; i < words; i++) lits[i] |= m.FirstLiterals[i];
                }
                switch (n)
                {
                    case LitNode l: lits[l.Literal >> 6] |= 1UL << (l.Literal & 63); break;
                    case TokNode t: kinds |= 1UL << t.Kind; break;
                    case GroupNode or AnyNode or CloserNode: all = true; break;
                    case EpsNode or EndNode or EolNode: nullable = true; break;
                    case SeqNode q:
                        From(q.A);
                        if (q.A.Nullable) From(q.B);
                        nullable = q.A.Nullable && q.B.Nullable;
                        break;
                    case AltNode a:
                        foreach (var i in a.Items) From(i);
                        nullable = a.Items.Any(i => i.Nullable);
                        break;
                    case OptNode o: From(o.Item); nullable = true; break;
                    case StarNode st: From(st.Item); nullable = true; break;
                    case RuleNode r when r.Body != null: From(r.Body); nullable = r.Body.Nullable; break;
                    case DiffNode d: From(d.A); nullable = d.A.Nullable; break;
                    case LookNode lk: From(lk.A); nullable = lk.A.Nullable; break;
                }
                if (nullable != n.Nullable || all != n.FirstAll || kinds != n.FirstKinds || !lits.AsSpan().SequenceEqual(n.FirstLiterals))
                {
                    n.Nullable = nullable;
                    n.FirstAll = all;
                    n.FirstKinds = kinds;
                    n.FirstLiterals = lits;
                    changed = true;
                }
            }
        }
    }
}

// ---- grammar nodes ------------------------------------------------------------------------------

internal abstract class Node
{
    public int Id;

    /// <summary>Can match without consuming a token (possibly conditionally, like &lt;?eol?&gt;).</summary>
    public bool Nullable;

    /// <summary>The tokens a non-empty match can start with.</summary>
    public bool FirstAll;
    public ulong FirstKinds;
    public ulong[] FirstLiterals = Array.Empty<ulong>();

    public bool CanStartWith(in Token t)
    {
        if (FirstAll || (t.Kinds & FirstKinds) != 0) return true;
        var l = t.Literal;
        return l >= 0 && (l >> 6) < FirstLiterals.Length && (FirstLiterals[l >> 6] & (1UL << (l & 63))) != 0;
    }
}

internal sealed class RuleNode : Node
{
    public string Name = "";
    public Production Production = null!;
    public Node? Body;
    public string? UnitKind;
    public string? NameRule;
    public string? FixedName;
    public string? KindIfNamedLikeParent;
    public bool Unquote;
    public string? Trim;
    public string? Until;
    public string? Qualifier;
    /// <summary>@water: skipped text matches as much as it can (only its longest end counts).</summary>
    public bool Water;
}

internal sealed class EpsNode : Node;
internal sealed class EndNode : Node;
internal sealed class GroupNode : Node;
internal sealed class AnyNode : Node;
internal sealed class CloserNode : Node;
internal sealed class EolNode : Node { public bool SameLine; public bool Adjacent; }
internal sealed class LitNode : Node { public int Literal; public string Text = ""; }
internal sealed class TokNode : Node { public int Kind; public string Name = ""; }
internal sealed class SeqNode : Node { public Node A = null!; public Node B = null!; }
internal sealed class AltNode : Node { public Node[] Items = Array.Empty<Node>(); public bool Ordered; }
internal sealed class OptNode : Node { public Node Item = null!; }
internal sealed class StarNode : Node { public Node Item = null!; }
internal sealed class DiffNode : Node { public Node A = null!; public Node B = null!; }
internal sealed class LookNode : Node { public Node A = null!; public Node B = null!; }

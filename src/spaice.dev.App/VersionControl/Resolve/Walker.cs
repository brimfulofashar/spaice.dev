using System.Text.RegularExpressions;
using VersionControl.Syntax;

namespace VersionControl.Resolve;

/// <summary>
/// Goes over one unit's own code from left to right, keeping the type of every local variable, and follows
/// each expression from its first name: a.b(c).d. Nothing here parses a whole language: declarations,
/// loops, lambdas and calls are recognised by the shapes the language's rules describe, and anything else
/// is stepped over a token at a time, so code the rules do not cover costs only the links in it.
/// </summary>
internal sealed partial class Walker : Scope
{
    private readonly ResolveRules _r;
    private readonly Tok[] _t;
    private readonly bool _emit;
    private readonly Findings _found;
    private readonly Dictionary<string, Local> _vars;
    private int _lambda;
    private int _depth;
    private Ty? _last;

    /// <summary>What Scala's _ stands for in the argument being read.</summary>
    private Ty? _it;

    private struct Local
    {
        public Ty? Type;

        /// <summary>The declaration names the type, so assignments do not change it.</summary>
        public bool Fixed;

        /// <summary>The number of lambdas around its declaration, and whether one of them gave it a value.</summary>
        public int Depth;
        public bool Assigned;
    }

    /// <summary>What the expression just read refers to, so an assignment can teach it a type.</summary>
    private struct Target
    {
        public string? Local;
        public List<Symbol>? Symbols;

        /// <summary>One item of it is given a value: orders[0] = …, orders.push(…).</summary>
        public bool Item;
    }

    private Target _target;

    /// <summary>The type expected of the expression about to be read, for .paid; and the one the function gives back.</summary>
    private Ty? _want, _result;

    /// <summary>The switch blocks around the current statement: where each ends, and the type of what it looks at.</summary>
    private readonly Stack<(int End, Ty? Of)> _switches = new();

    public Walker(Project project, CodeFile file, ParsedUnit unit, bool emit, Findings found) : base(project, file, unit)
    {
        _found = found;
        _r = file.Rules;
        _t = file.T;
        _emit = emit;
        _vars = new Dictionary<string, Local>(_r.Comparer);
    }

    public void Run()
    {
        File.SymbolOf.TryGetValue(Unit, out var own);
        if (own is { Role: Role.Type }) Self = own;
        else if (own != null)
        {
            Self = own.Owner ?? (own.Members != null && own.Role == Role.Callable ? own : null);
            if (own.Role == Role.Callable) Function = own;
        }
        if (Self == null)
            for (var p = Unit.Parent; p != null; p = p.Parent)
                if (File.SymbolOf.TryGetValue(p, out var s) && s.Role == Role.Type) { Self = s; break; }

        if (File.Component is { } component) Self = component;
        if (Self?.Parameters != null && own != Self && !_r.ImplicitSelf)
            foreach (var p in Self.Parameters) BindParameter(p);
        if (_r.Matches && File.ImportSpans.Count > 0) OuterImports();
        for (var p = Unit; p != null; p = p.Parent)
            if (_r.Opens.Contains(p.Kind) && File.Ranges.TryGetValue(p, out var header)) BindReceiver(header[0].Start, header[0].End);
        if (Function?.ReceiverName != null && Self != null) Set(Function.ReceiverName, Ty.Is(Self), true);
        if (own?.Parameters != null && !(_r.Tables && own.Role == Role.Type)) foreach (var p in own.Parameters) BindParameter(p);
        // Go: func f() (out []int, err error) names its results.
        if (own is { Role: Role.Callable } && _r.Typed == TypePlace.Space && own.TypeEnd > own.TypeStart && _t[own.TypeStart].Is("(") && _t[own.TypeStart].Match > 0)
            foreach (var p in Project.ReadParameters(File, _t, own.TypeStart + 1, _t[own.TypeStart].Match))
                if (p.Name != null && p.TypeEnd > p.TypeStart) { var k = p.TypeStart; Set(p.Name, Project.ReadType(this, _t, ref k, p.TypeEnd, true), true); }

        if ((_r.LeadingDot || _r.NamesParts) && own is { IsConstructor: false, Role: not Role.Type }) _result = own.Declared?.Instance;
        if (_r.NamesParts)
        {
            foreach (var (start, end) in File.Ranges[Unit]) KnowLocalFunctions(start, end);
            if (_emit && own?.Parameters != null) foreach (var p in own.Parameters) if (p.NameAt >= 0 && own.Code == File) File.Settled[p.NameAt] = true;
        }
        foreach (var (start, end) in File.Ranges[Unit]) if (_r.Tables) SqlBlock(start, end); else Block(start, end);
        if (_r.ImplicitReturn && !_r.LeadingDot && Function is { Declared: null, IsConstructor: false }) Observe(Function, _last);
    }

    /// <summary>extension (o: Order), extension(Order o): members see o.</summary>
    private void BindReceiver(int i, int end)
    {
        for (; i < end && !_t[i].Is("{"); i++)
        {
            if (!_r.Opens.Contains(_t[i].Text)) continue;
            i++;
            if (i < end && _t[i].Match > 0 && _t[i].Is(_r.GenericOpen)) i = _t[i].Match + 1;
            if (i < end && _t[i].Is("(") && _t[i].Match > 0 && Self != null)
                foreach (var p in Project.ReadParameters(File, _t, i + 1, _t[i].Match)) if (p.Name != null) Set(p.Name, Ty.Is(Self), true);
            return;
        }
    }

    private void BindParameter(Parameter p)
    {
        if (p.Name != null)
        {
            var seen = p.Observed is { } o ? o with { Soft = true } : null;
            Set(p.Name, p.Declared ?? seen, p.Declared != null);
        }
        else if (p.PatternStart < p.PatternEnd) Destructure(p.PatternStart, p.Declared ?? (p.Observed is { } o ? o with { Soft = true } : null));
    }

    private void Set(string name, Ty? type, bool isFixed = false)
    {
        if (name is "_" or "") return;
        if (_emit) (File.Locals.TryGetValue(Unit, out var locals) ? locals : File.Locals[Unit] = new HashSet<string>(_r.Comparer)).Add(name);
        if (_nest == 0 && Function == null && _r.Exports.Count > 0 && Unit == File.Parsed.Root && File.Imports.ContainsKey(name)) return; // const pay = require('./pay')
        _vars[name] = new Local { Type = type?.Instance is { } i && type.Static && isFixed ? i : type, Fixed = isFixed, Depth = _nest };
    }

    /// <summary>Types of the project this unit tests a value for: after that, a value of an outside type may well be one of them.</summary>
    private readonly List<Ty> _tested = new();

    public override void Settle(Tok[] t, int at)
    {
        if (_emit && ReferenceEquals(t, _t)) File.Settled[at] = true;
    }

    private void Observe(Symbol? s, Ty? type)
    {
        if (s == null || type == null || s.Declared != null) return;
        if (type.Foreign) type = type with { Foreign = false }; // seen here, but it may be given something else where that is not known
        _found.Learned.Add((s, null, type));
    }

    public override void Use(Symbol s, int line, bool sure, string why, int at = -1)
    {
        if (_emit && sure && at >= 0 && (Project.Settles(s) || IsMemberOf(s, at))) File.Settled[at] = true;
        if (!_emit || _quiet || s.Unit == Unit || s.Units.Contains(Unit) && !_r.Opens.Contains(Unit.Kind) || s.Kind == "outside") return;
        _found.Uses.Add(new CodeLink { From = Unit, FromFile = File.Path, To = s, Line = line, Sure = sure, Why = why });
        // #if … #define SEND … #else … #define SEND …: which one counts is up to the build, so it is all of them.
        if (_r.Include.Count > 0 && s.Owner == null && s.Code.Top.TryGetValue(s.Name, out var others) && others.Count > 1)
            foreach (var o in others)
                if (o != s && (s.Kind == "macro" || o.Kind == "macro" || !_r.ImplicitSelf) && o.Unit != Unit)
                    _found.Uses.Add(new CodeLink { From = Unit, FromFile = File.Path, To = o, Line = line, Sure = sure, Why = why });
    }

    /// <summary>"task.Project" is the member, and so is "Project" where a type can't stand, also when there is a type Project: "public Project Project".</summary>
    private bool IsMemberOf(Symbol s, int at)
    {
        if (s.Role == Role.Type || at >= _t.Length) return false;
        if (at > 0 && _r.Member.Contains(_t[at - 1].Text)) return true;
        if (_r.Typed != TypePlace.Before || s.Owner == null) return false;
        if (_r.NamesParts) return true; // C# looks for a member first
        // Project.Name: one of the type's own would be linked to that; otherwise its type is what it was declared with.
        return at + 1 >= _t.Length || !_r.Member.Contains(_t[at + 1].Text) || s.Declared is { Of: var of } && of.Any(o => o.Name == s.Name);
    }

    // ---- statements ------------------------------------------------------------------------------------

    private void Block(int i, int end)
    {
        if (++_depth > 200) { _depth--; return; }
        while (i < end)
        {
            while (_hidden.Count > 0 && _hidden.Peek().End <= i) Unhide();
            var next = Statement(i, end);
            i = next > i ? next : i + 1;
        }
        _depth--;
    }

    /// <summary>Variables hidden by one of the same name declared in an inner block, until that block ends.</summary>
    private readonly Stack<(int End, string Name, Local Was)> _hidden = new();

    private void Unhide()
    {
        var (_, name, was) = _hidden.Pop();
        _vars[name] = was;
    }

    /// <summary>The '{' of the block a token stands in, or -1.</summary>
    private int Around(int at)
    {
        for (var k = at - 1; k >= 0; k--)
        {
            if (_t[k].Kind == TokKind.Close && _t[k].Match >= 0) k = _t[k].Match;
            else if (_t[k].Is("{")) return k;
        }
        return -1;
    }

    /// <summary>if s := size(o); s > 0 { … }: this s is gone after the block, and the one before is back.</summary>
    private void Hide(int at, string name)
    {
        if (!_vars.TryGetValue(name, out var was)) return;
        var from = at;
        while (from > 0 && !_t[from].NewLine && _t[from - 1].Kind is not (TokKind.End or TokKind.Open)) from = _t[from - 1].Kind == TokKind.Close && _t[from - 1].Match >= 0 ? _t[from - 1].Match : from - 1;
        var close = -1;
        if (_t[from].Text is "if" or "for" or "switch" or "select" || from > 0 && _t[from].Is("else") || from < at && _t[from].Is("}"))
        {
            // The header's variables live through the block and every else after it.
            for (var k = at; k < _t.Length && k < at + 400; k++)
            {
                if (_t[k].Is("{") && _t[k].Match > k)
                {
                    close = k = _t[k].Match;
                    if (k + 1 < _t.Length && _t[k + 1].Is("else")) continue;
                    if (k + 1 < _t.Length && !_t[k + 1].NewLine && _t[k + 1].Kind is not (TokKind.End or TokKind.Close)) continue; // []int{1}, more of the header
                    break;
                }
                if (_t[k].Kind == TokKind.Open && _t[k].Match > k) k = _t[k].Match;
            }
        }
        else if (Around(at) is >= 0 and var open) close = _t[open].Match;
        // The function's own block needs no undoing.
        if (close < 0 || Function != null && Function.BodyAt >= 0 && _t[Function.BodyAt].Match == close) return;
        if (_hidden.Count > 0 && _hidden.Peek().End < close) return;
        _hidden.Push((close, name, was));
    }

    private bool At(int i, int end, string s) => i < end && _t[i].Is(s);
    private int Close(int i, int end) => _t[i].Match > i && _t[i].Match < end ? _t[i].Match : -1;

    /// <summary>Order order, Order? order, a.Order order, List&lt;Order&gt; order</summary>
    private bool NamesAfterType(int i, int end)
    {
        if (i >= end || !_t[i].Name || _t[i].NewLine) return false;
        for (i++; i + 1 < end && _t[i].Is(".") && _t[i + 1].Name; i += 2) { }
        if (i < end && _t[i].Is("<")) { var c = Project.AngleEnd(_t, i, end); if (c < 0) return false; i = c + 1; }
        while (i < end && (_t[i].Is("?") || _t[i].Is("[") && _t[i].Match == i + 1)) i = _t[i].Match > i ? _t[i].Match + 1 : i + 1;
        return i < end && _t[i].Name && !_t[i].NewLine && !_t[i].Is("get") && !_t[i].Is("in");
    }

    /// <summary>Reads one statement or a piece of one; returns where to go on.</summary>
    private int Statement(int i, int end)
    {
        var t = _t[i];
        if (File.ImportSpans.TryGetValue(i, out var importEnd))
        {
            ImportLinks(i, importEnd);
            if (_r.Matches) OpenValue(i, importEnd);
            return importEnd;
        }
        if (t.Kind != TokKind.Word)
        {
            if (t.Kind == TokKind.Open && t.Text == "{") return i + 1;
            if (_r.LeadingDot && (t.Is(".") || t.Is("[")) && i + 1 < end) { _want = _lambda == 0 ? _result : null; return Expression(i, end, out _last); }
            if (t.Kind is TokKind.String or TokKind.Number || t.Kind == TokKind.Open || t.Is("|") && _r.Lambda.Contains("pipes") || t.Is("::") || t.Is("\\")) return Expression(i, end, out _last);
            return i + 1;
        }
        if (File.Keys.Contains(i)) return i + 1;
        if (File.Declares.Contains(i)) return AfterName(i, end);
        if (t.Is("default") && i + 1 < end && _t[i + 1].Is("{") && File.Page is { IsVue: true }) return Expression(i + 1, end, out _);
        var word = t.Text;
        if (t.Reserved && word == "namespace" && _r.Scopes.Contains(word) && Unit.Kind == word)
        {
            // namespace App.Data: App is no class here.
            var k = i + 1;
            while (k < end && (_t[k].Kind == TokKind.Word || _t[k].Text is "." or "\\" or "::")) { Settle(_t, k); k++; }
            return k;
        }
        if (_r.Labels && File.Labels.Contains(i)) return i + 1;
        if (_r.NamesParts && t.Reserved && At(i + 1, end, "(") && _t[i + 1].Match > 0 && !At(_t[i + 1].Match + 1, end, "=>") && Project.IsTupleType(_t, i + 1)) return i + 1; // private static (Order One, int Count) Best()
        if (_r.NamesParts && t.Reserved && word is "switch" or "case" && SwitchStatement(i, end) is > 0 and var arm) return arm;
        if (_r.LeadingDot && word is "set" or "willSet" or "didSet" && At(i + 1, end, "{") && _result != null) { Set("newValue", _result, true); Set("oldValue", _result, true); }
        if (_r.Matches && t.Reserved && word == "case" && MatchCase(i, end) is > 0 and var matched) return matched;
        if (_r.LeadingDot && t.Reserved && word == "catch") { Set("error", Ty.Named("Error")); if (!At(i + 1, end, "{")) return Switch(i, end); }
        if (_r.LeadingDot && t.Reserved && word is "switch" or "case" && Switch(i, end) is > 0 and var past) return past;
        if (t.Reserved && word is "goto" or "break" or "continue" && i + 1 < end && _t[i + 1].Name && !_t[i + 1].NewLine) return i + 2; // a label
        if (t.Reserved && word == "catch" && _r.Typed is TypePlace.None or TypePlace.After && At(i + 1, end, "(") && i + 3 < end && _t[i + 2].Name && _t[i + 3].Is(")")) { Set(_t[i + 2].Text, null); return i + 4; }
        if (t.Reserved && Heading.Contains(word) && At(i + 1, end, "(") && !(_r.For.Contains(word) && ForLoop(i, end) is > 0)) return i + 2; // read inside the brackets as statements
        if (_r.For.Contains(word) && ForLoop(i, end) is > 0 and var loop) return loop;
        // final Order order = …: a type after the word, so it reads as any typed declaration.
        if (_r.Typed == TypePlace.Before && word is "final" or "late" or "const" or "static" && _r.Declare.Contains(word) && NamesAfterType(i + 1, end)) return i + 1;
        if (_r.Declare.Contains(word) && i + 1 < end && !t.Var && (_t[i + 1].Kind == TokKind.Word || _t[i + 1].Text is "{" or "[" or "(" or "&" or "*") && !_t[i + 1].NewLine) return Declaration(i + 1, end);
        if (_r.Mixin.Contains(word) && i + 1 < end && _t[i + 1].Kind == TokKind.Word && Function == null)
        {
            var m = i + 1;
            Project.ReadType(this, _t, ref m, end);
            return m;
        }
        if (_r.Commands && word == "param" && At(i + 1, end, "(") && Close(i + 1, end) is > 0 and var ps)
        {
            BindLambda(i + 2, ps, null);
            Block(i + 2, ps);
            return ps + 1;
        }
        if (_r.Functions.Contains(word)) return FunctionLiteral(i, end, null, out _);
        if (word == "return" && t.Reserved || word == "return" && _r.Commands || word == "return")
        {
            if (i + 1 >= end || _t[i + 1].NewLine && _r.LineEnds || _t[i + 1].Kind is TokKind.End or TokKind.Close) return i + 1;
            if (_lambda == 0) _want = _result;
            var next = Expression(i + 1, end, out var type, _lambda == 0 && _r.NamesParts ? GivenTo(_result) : null);
            if (next < end && _t[next].Is(",") && _r.Typed != TypePlace.Before)
            {
                // return a, b
                var all = new List<Ty?> { type };
                while (next < end && _t[next].Is(",")) { next = Math.Max(next + 1, Expression(next + 1, end, out var more)); all.Add(more); }
                type = Ty.Named("()", all.ToArray());
            }
            if (_lambda > 0 && _r.Family == "javascript") _given = Ty.Merge(_given, type);
            if (_lambda == 0 && Function is { IsConstructor: false }) Observe(Function, type?.Instance is { } inst && type.Static && type.Of.Length > 0 ? type : type);
            _last = type;
            return next;
        }
        if (word == "case" && t.Reserved && i + 2 < end && _t[i + 1].Name && _t[i + 2].Is(":") && _r.Typed == TypePlace.After && i + 3 < end && _t[i + 3].Kind == TokKind.Word && _r.Lambda.Contains("=>"))
        {
            // Scala: case order: Order =>
            var k = i + 3;
            Set(_t[i + 1].Text, Project.ReadType(this, _t, ref k, end), true);
            return k;
        }
        if (_r.Typed == TypePlace.Before && !_r.TypeBrackets && TypedDeclaration(i, end) is > 0 and var declared) return declared;
        while (_typeSwitches.Count > 0 && _t[_typeSwitches.Peek().Open].Match <= i) _typeSwitches.Pop();
        if (word == "case" && _typeSwitches.Count > 0 && _r.Typed == TypePlace.Space && Around(i) == _typeSwitches.Peek().Open)
        {
            var k = i + 1;
            var of = Project.ReadType(this, _t, ref k, end);
            if (_typeSwitches.Peek().Name is { } switched) Set(switched, At(k, end, ":") ? of?.Instance : null);
            return k;
        }
        if (t.Reserved && (_r.Tables || !Operand(i))) return i + 1;

        // a, b = …
        if ((_r.AssignDeclares || _r.Assign.Contains(":=")) && !t.Reserved && i + 1 < end && _t[i + 1].Is(",") && (t.NewLine || i > 0 && _t[i - 1].Kind is TokKind.End or TokKind.Open || i > 0 && _r.Typed == TypePlace.Space && _t[i - 1].Reserved && _t[i - 1].Text is "if" or "switch"))
        {
            var names = new List<int> { i };
            var k = i + 1;
            while (k + 1 < end && _t[k].Is(",") && _t[k + 1].Kind == TokKind.Word && !_t[k + 1].Reserved) { names.Add(k + 1); k += 2; }
            if (k < end && _r.Assign.Contains(_t[k].Text)) return Assign(names, k + 1, end, _t[k].Text == ":=" || _r.AssignDeclares);
        }
        // x = … where that declares x
        if (i + 1 < end && !t.Reserved && _r.Assign.Contains(_t[i + 1].Text) && (_t[i + 1].Is(":=") || _r.AssignDeclares && !_vars.ContainsKey(word) && !KnownHere(word, t.Var)))
            return Assign(new List<int> { i }, i + 2, end, true);
        // x: Order = …  (Python)
        if (_r.AssignDeclares && _r.Typed == TypePlace.After && t.Name && At(i + 1, end, ":") && i + 2 < end && !_t[i + 2].NewLine && (t.NewLine || i > 0 && _t[i - 1].Kind is TokKind.End or TokKind.Open) && !(i > 0 && _t[i - 1].Is("(")))
        {
            var k = i + 2;
            var type = Project.ReadType(this, _t, ref k, end);
            if (k < end && (_t[k].Is("=") || _t[k].Kind == TokKind.End))
            {
                Set(word, type, true);
                return k < end && _t[k].Is("=") ? Expression(k + 1, end, out _) : k;
            }
        }
        if (_r.In.Contains("<-") && At(i + 1, end, "<-") && t.Name)
        {
            var next = Expression(i + 2, end, out var from);
            Set(word, from?.Element ?? from);
            return next;
        }
        return Expression(i, end, out _last);
    }

    private static readonly HashSet<string> Heading = new("for foreach catch using while if switch lock try fixed synchronized".Split(' '), StringComparer.Ordinal);

    /// <summary>A global the assignment changes rather than declares (shells write to script variables).</summary>
    private bool KnownHere(string name, bool sigil)
    {
        if (Unit == File.Parsed.Root) return false;
        return _r.Commands && sigil && File.Top.TryGetValue(name, out var l) && l.Any(s => s.Role == Role.Value);
    }

    private void ImportLinks(int from, int to)
    {
        foreach (var (at, import) in File.ImportUses)
        {
            if (at < from || at >= to) continue;
            var found = Project.Resolve(File, import);
            if (found.Outside) continue;
            foreach (var s in found.Symbols) Use(s, _t[at].Line, true, "imported", at);
        }
    }

    /// <summary>The unit's own name (or a small member's): what follows gives it its type.</summary>
    private int AfterName(int i, int end)
    {
        Symbol? s = null;
        if (File.SymbolOf.TryGetValue(Unit, out var own))
        {
            if (own.NameAt == i) s = own;
            else if (own.Members != null && own.Members.TryGetValue(_t[i].Text, out var m)) s = m.FirstOrDefault(x => x.Line == _t[i].Line);
        }
        if (s == null && File.Small.TryGetValue(i, out var small))
        {
            s = small;
            if (s.Role == Role.Callable && s.BodyAt > i && s.BodyAt < _t.Length)
            {
                // A method written inside its type's own text: its body has its own names.
                var saved = Save();
                if (s.Parameters != null) foreach (var p in s.Parameters) BindParameter(p);
                var next = s.BodyAt + 1;
                Block(i + 1, Math.Min(s.BodyAt, end));
                Inside(s, s.Owner != null && Project.ThisIn.TryGetValue(s.Owner, out var self) ? self : s.Owner ?? Self, () =>
                {
                    _last = null;
                    if (_t[s.BodyAt].Text is "=>" or "=" && !At(s.BodyAt + 1, end, "{")) { next = Expression(s.BodyAt + 1, end, out var result); Observe(s, result?.Instance); return; }
                    var open = _t[s.BodyAt].Is("{") ? s.BodyAt : At(s.BodyAt + 1, end, "{") ? s.BodyAt + 1 : -1;
                    if (open < 0) { next = Math.Max(i + 1, s.BodyAt); return; }
                    var close = _t[open].Match > open ? Math.Min(_t[open].Match, end) : end;
                    Block(open + 1, close);
                    if (_r.ImplicitReturn) Observe(s, _last);
                    next = close + 1;
                });
                Restore(saved);
                return next;
            }
        }
        s ??= File.Top.TryGetValue(_t[i].Text, out var top) ? top.FirstOrDefault(x => x.Line == _t[i].Line) : null;
        if (s == null || s.Role == Role.Type) return i + 1;
        if (s.Role == Role.Callable)
        {
            if (s.BodyAt > i && s.BodyAt < end && _t[s.BodyAt].Text is "=>" or "=" && s.BodyAt + 1 < end)
            {
                Block(i + 1, s.BodyAt);
                if (_t[s.BodyAt + 1].Is("{")) return s.BodyAt + 1;
                if (Wants(s.BodyAt + 1, end)) _want = s.Declared?.Instance;
                var after = Expression(s.BodyAt + 1, end, out var result, _r.NamesParts ? GivenTo(s.Declared) : null);
                _want = null;
                Observe(s, result?.Instance);
                return after;
            }
            if (s.BodyAt > i && s.BodyAt < end && _t[s.BodyAt].Is("{")) { Block(i + 1, s.BodyAt); return s.BodyAt + 1; }
            return i + 1;
        }
        var j = i + 1;
        if (At(j, end, ",") && _r.Typed is TypePlace.None or TypePlace.Space)
        {
            // local join, split = path.join, utils.split
            var all = new List<Symbol?> { s };
            while (j + 1 < end && _t[j].Is(",") && _t[j + 1].Kind == TokKind.Word) { all.Add(File.Small.GetValueOrDefault(j + 1)); j += 2; }
            if (j < end && _r.Assign.Contains(_t[j].Text))
            {
                var types = new List<Ty?>();
                do { j = Math.Max(j + 1, Expression(j + 1, end, out var one)); types.Add(one); } while (At(j, end, ",") && types.Count < all.Count);
                if (types.Count == 1 && types[0] is { Name: "()", Result: null } tuple) types = tuple.Args.ToList();
                for (var k = 0; k < all.Count && k < types.Count; k++) Observe(all[k]!, types[k]);
                return j;
            }
        }
        if (_r.Typed == TypePlace.After && j < end && _t[j].Is(_r.Annotation) && s.TypeEnd > s.TypeStart)
        {
            j++;
            if (At(j, end, "{") && s.Members != null) return j + 1; // its members come next
            Project.ReadType(this, _t, ref j, end);
        }
        else if (_r.Typed == TypePlace.Space && s.TypeEnd > s.TypeStart && s.TypeStart < end) { j = s.TypeStart; Project.ReadType(this, _t, ref j, end); j = Math.Max(j, s.TypeEnd); }
        while (j < end && _t[j].Text is "?" or "!") j++;
        if (j < end && (_r.Assign.Contains(_t[j].Text) || _t[j].Is(":") && s.Owner != null) && j + 1 < end)
        {
            if (_t[j + 1].Is("{") && s.Members != null && Close(j + 1, end) is > 0 and var c) { ObjectBody(j + 2, c, s); return c + 1; }
            if (_r.LeadingDot || Wants(j + 1, end)) _want = s.Declared?.Instance;
            var next = Expression(j + 1, end, out var type, _r.NamesParts ? GivenTo(s.Declared) : null);
            _want = null;
            Observe(s, type);
            return next;
        }
        if (_r.LeadingDot && s.Declared != null && At(j, end, "{") && Close(j, end) is > 0 and var got)
        {
            var outer = _result;
            _result = s.Declared.Instance;
            Block(j + 1, got);
            _result = outer;
            return got + 1;
        }
        return Math.Max(j, i + 1);
    }

    /// <summary>Order order = …; (Order o : orders); Order order(1);</summary>
    private int TypedDeclaration(int i, int end)
    {
        var t = _t[i];
        if (t.Reserved && NotTypes.Contains(t.Text) || t.Var || _vars.ContainsKey(t.Text) && !(i + 1 < end && _t[i + 1].Name || _r.NamesParts && At(i + 1, end, "?") && i + 2 < end && _t[i + 2].Name && (i + 3 >= end || _t[i + 3].Text is "," or ")" or "=") && Project.NamesType(File, t.Text))) return -1;
        if (i > 0 && _r.Member.Contains(_t[i - 1].Text)) return -1;
        var j = i + 1;
        while (j + 1 < end && _t[j].Text is "." or "::" or "\\" && _t[j + 1].Kind == TokKind.Word) j += 2;
        var plain = true;
        if (At(j, end, "<")) { var close = Project.AngleEnd(_t, j, end); if (close < 0) return -1; j = close + 1; while (j + 1 < end && _t[j].Text is "." or "::" && _t[j + 1].Kind == TokKind.Word) j += 2; }
        var refs = _r.Include.Count > 0; // order.Paid && Ship(…) declares nothing outside C++
        while (j < end && (_t[j].Kind == TokKind.Punct && (_t[j].Text is "?" or "*" || refs && _t[j].Text is "&" or "&&") || _t[j].Is("[") && _t[j].Match == j + 1 || _t[j].Is("[") && At(j + 1, end, ",") || _t[j].Is("const")))
        {
            if (_t[j].Text is "*" or "&" or "&&") plain = false;
            j = _t[j].Kind == TokKind.Open ? _t[j].Match + 1 : j + 1;
        }
        if (j >= end || !_t[j].Name) return -1;
        if (File.Declares.Contains(j))
        {
            // private List<Log> _logs; in a class with a method Log: these words are a type. The name itself is known.
            if (j + 1 < end && _t[j + 1].Kind != TokKind.End && _t[j + 1].Text is not ("=" or "{" or "(" or "=>" or "," or "[")) return -1;
            var read = i;
            Project.ReadType(this, _t, ref read, j);
            return read == j ? j : -1;
        }
        var follow = j + 1 < end ? _t[j + 1].Text : ";";
        var isLoop = _r.In.Contains(follow);
        if (!(follow is "=" or ";" or "," or ")" or "[" or "{" or "(" or "=>" or "&&" or "||" or "?" || isLoop || j + 1 >= end || j + 1 < end && _t[j + 1].Text is "when" or "implements")) return -1;
        if (follow is "?" or "&&" or "||" or "=>" && t.Reserved) return -1;
        if (!plain && !t.Reserved && Project.Lookup(File, Unit, Self, t.Text, true) == null && !char.IsUpper(t.Text[0]) && !t.Text.EndsWith("_t", StringComparison.Ordinal) && j - i < 3 && !(i > 0 && _t[i - 1].Is("const"))) return -1;
        if (follow is "?" && !char.IsUpper(t.Text[0])) return -1;
        var k = i;
        var type = Project.ReadType(this, _t, ref k, j)?.Instance;
        var name = _t[j].Text;
        if (_r.NamesParts) Settle(_t, j);
        if (follow == "(")
        {
            if (_r.ConstructLiteral && Close(j + 1, end) is > 0 and var args)
            {
                // C++: Order order(1);
                Set(name, type, true);
                if (type?.Of.Length > 0) { var given = Arguments(j + 2, args, null, null); Construct(type.Of.ToList(), given, t.Line, shape: With(Shape(j + 2, args, false), given)); }
                else Block(j + 2, args);
                return args + 1;
            }
            Set(name, new Ty { Name = "()", Result = type }, true); // a local function, or a method of an anonymous class
            if (Close(j + 1, end) is > 0 and var ps) { Block(j + 2, ps); return ps + 1; }
            return j + 1;
        }
        // "array $orders" says less than the doc comment's Order[], which the parameter already has.
        if (!(Function != null && j < Function.BodyAt && type is not { Useful: true } && _vars.TryGetValue(name, out var noted) && noted.Type is { Useful: true })) Set(name, type, true);
        if (isLoop)
        {
            var next = Expression(j + 2, end, out _);
            return next;
        }
        if (follow == "{" && _r.ConstructLiteral && Close(j + 1, end) is > 0 and var body) { Block(j + 2, body); return body + 1; }
        if (follow != "=") 
        {
            // Order a, b;
            var c = j + 1;
            while (c + 1 < end && _t[c].Is(",") && _t[c + 1].Name && c + 2 < end && _t[c + 2].Text is "," or ";" or "=") { Set(_t[c + 1].Text, type, true); c += 2; if (At(c, end, "=")) break; }
            if (c > j + 1 && At(c, end, "=")) return Expression(c + 1, end, out _);
            return c > j + 1 ? c : j + 1;
        }
        if (Wants(j + 2, end)) _want = type;
        var after = Expression(j + 2, end, out _, _r.NamesParts ? GivenTo(type) : type?.Name == "()" || type?.Name is { } fn && FunctionTypes.Contains(fn) ? type!.Args.FirstOrDefault() : null);
        while (after + 2 < end && _t[after].Is(",") && _t[after + 1].Name && _t[after + 2].Text is "=" or "," or ";")
        {
            Set(_t[after + 1].Text, type, true);
            after = _t[after + 2].Is("=") ? Expression(after + 3, end, out _) : after + 2;
        }
        return after;
    }

    internal static readonly HashSet<string> NotTypes = new((
        "return new throw await yield else case goto in is as typeof delete not and or when if while do break continue using namespace package import extends implements instanceof throws class struct enum interface record union operator " +
        "default get set where select from template typename public private protected internal static readonly sealed abstract virtual override extern async partial required final native synchronized transient volatile inline constexpr explicit friend mutable " +
        "typedef try catch finally switch for foreach this base super null true false sizeof lock fixed checked unchecked unsafe out ref params const register auto echo print function fn use global clone include include_once require require_once assert with late covariant external factory library part export on show hide sync mixin extension event delegate stackalloc nameof").Split(' '), StringComparer.Ordinal);

    private static readonly HashSet<string> FunctionTypes = new("Func Action Predicate Function BiFunction Consumer BiConsumer Supplier UnaryOperator BinaryOperator Callable callable Comparison Comparator Expression EventHandler std::function function Fn FnMut FnOnce Converter Callback".Split(' '), StringComparer.Ordinal);

    /// <summary>After let, const, var…: names or a pattern, an optional type, and what they are given.</summary>
    private int Declaration(int i, int end)
    {
        while (i + 1 < end && _t[i].Kind == TokKind.Word && _t[i].Text is "mut" or "ref" or "const" or "lazy" or "case" or "rec" or "implicit" && (_t[i + 1].Kind == TokKind.Word || _t[i + 1].Is("("))) i++;
        while (i < end && _t[i].Text is "&" or "*" or "&&" && _t[i].Kind == TokKind.Punct) i++;
        if (i >= end) return i;
        if (File.Declares.Contains(i)) return i;
        if (_t[i].Kind == TokKind.Open)
        {
            var close = Close(i, end);
            if (close < 0) return i + 1;
            // Go: var ( a = 1 ... ) is a group of declarations.
            if (_t[i].Is("(") && _r.Typed == TypePlace.Space) return i + 1;
            var k = close + 1;
            Ty? type = null;
            if (At(k, end, ":") && _r.Typed == TypePlace.After && !_r.In.Contains(":")) { k++; type = Project.ReadType(this, _t, ref k, end); }
            if (k < end && _r.Assign.Contains(_t[k].Text))
            {
                var rhs = Expression(k + 1, end, out var value);
                Destructure(i, type ?? value);
                return rhs;
            }
            if (k < end && _r.In.Contains(_t[k].Text))
            {
                var rhs = Expression(k + 1, end, out var value);
                Destructure(i, value?.Element ?? value?.Vague);
                return rhs;
            }
            Destructure(i, type);
            return k;
        }
        // final Order order = …, const Order& order = …
        if (_r.Typed == TypePlace.Before && !_r.TypeBrackets && TypedDeclaration(i, end) is > 0 and var typed) return typed;
        // let Some(order) = …
        if (i + 1 < end && _t[i].Kind == TokKind.Word && _t[i + 1].Is("(") && _t[i + 1].Adjacent && Close(i + 1, end) is > 0 and var inner && _r.Deref)
        {
            Name(i, end);
            var k = inner + 1;
            if (At(k, end, "="))
            {
                var rhs = Expression(k + 1, end, out var value);
                Destructure(i + 1, value?.Element ?? value, single: true);
                return rhs;
            }
            Destructure(i + 1, null);
            return k;
        }
        if (_t[i].Kind != TokKind.Word) return i;
        var names = new List<int> { i };
        var j = i + 1;
        while (j + 1 < end && _t[j].Is(",") && _t[j + 1].Name && (_r.Typed is TypePlace.None or TypePlace.Space || j + 2 < end && _t[j + 2].Is(","))) { names.Add(j + 1); j += 2; }
        if (j < end && _t[j].Is("<") && _r.Typed == TypePlace.None && _t[j].Match < 0 && j + 2 < end && _t[j + 2].Is(">")) j += 3; // Lua: local x <const>
        Ty? declared = null;
        if (_r.Typed == TypePlace.After && At(j, end, "!")) j++;
        if (_r.Typed == TypePlace.After && At(j, end, ":")) { j++; declared = Project.ReadType(this, _t, ref j, end, true); }
        else if (_r.Typed == TypePlace.Space && j < end && !_t[j].NewLine && (_t[j].Kind == TokKind.Word || _t[j].Text is "*" or "[")) declared = Project.ReadType(this, _t, ref j, end);
        declared ??= CommentType(_t[i].Line);
        if (j < end && _r.Assign.Contains(_t[j].Text)) return Assign(names, j + 1, end, true, declared);
        if (j < end && (_r.In.Contains(_t[j].Text) || _t[j].Is("of") && _r.In.Contains("of")))
        {
            var rhs = Expression(j + 1, end, out var value);
            Set(_t[names[^1]].Text, declared ?? (names.Count > 1 ? value?.Each?.Vague : value?.Each));
            return rhs;
        }
        foreach (var n in names)
            if (declared != null || !_vars.ContainsKey(_t[n].Text)) Set(_t[n].Text, declared, declared != null);
        return Math.Max(j, i + 1);
    }

    [GeneratedRegex(@"@(?:type|var)\s*\{?([\w\\.\[\]<>|, ]+)\}?")]
    private static partial Regex InlineType();

    /// <summary>/** @type {Order} */ or /** @var Order $order */ on the line above or the same line.</summary>
    private Ty? CommentType(int line)
    {
        if (_r.Typed is not (TypePlace.None or TypePlace.Before)) return null;
        for (var l = line; l >= Math.Max(0, line - 1); l--)
        {
            if (l >= File.Parsed.Lines.Count || !File.Parsed.Lines[l].Contains('@')) continue;
            var m = InlineType().Match(File.Parsed.Lines[l]);
            if (m.Success) return Project.ReadTypeText(this, m.Groups[1].Value.Trim(), l) is { Useful: true } ty ? ty : null;
        }
        return null;
    }

    /// <summary>Reads the right-hand side and gives each name its type.</summary>
    private int Assign(List<int> names, int i, int end, bool declares, Ty? declared = null)
    {
        // Go: for i, order := range orders
        var range = i < end && _r.In.Contains(_t[i].Text) && _t[i].Kind == TokKind.Word;
        if (range) i++;
        var types = new List<Ty?>();
        if (_r.LeadingDot) _want = declared?.Instance;
        var next = Expression(i, end, out var first, declared is { Name: "()" } ? declared.Args.FirstOrDefault() : null);
        types.Add(first);
        while (names.Count > 1 && !range && next < end && _t[next].Is(",") && next + 1 < end) { next = Math.Max(next + 1, Expression(next + 1, end, out var more)); types.Add(more); }
        for (var k = 0; k < names.Count; k++)
        {
            Ty? type;
            if (range) type = k == names.Count - 1 ? (names.Count > 1 || first?.Name == "chan" ? first?.Element : null) : null;
            else if (types.Count == 1 && names.Count > 1) type = first is { Name: "()" or "tuple" or "Tuple" } ? (k < first.Args.Length ? first.Args[k] : null) : k == 0 ? first?.Vague : first == null ? null : Ty.Outside;
            else type = k < types.Count ? types[k] : null;
            if (names.Count == 1 && first is { Name: "()", Args.Length: > 1, Result: null } && _r.Typed == TypePlace.Space) type = first.Args[0];
            var name = _t[names[k]].Text;
            if (declared != null) { Set(name, declared, true); continue; }
            if (!declares && _vars.TryGetValue(name, out var old) && old.Fixed) continue;
            if (declares && _r.Typed == TypePlace.Space) Hide(names[k], name);
            // Given something else before: which of the two it holds depends on the way taken.
            else if (type is { Exact: true } && _vars.TryGetValue(name, out var had) && had.Type?.Said != type.Said) type = type.Vague;
            Set(name, type);
        }
        if (names.Count == 1) _last = first;
        if (next > 2 && _typeSwitches.Count > 0 && _typeSwitches.Peek() is { Name: null } on && on.Open == next && names.Count == 1) { _typeSwitches.Pop(); _typeSwitches.Push((on.Open, _t[names[0]].Text)); }
        return next;
    }

    /// <summary>{ a, b: c }, [a, b], (a, b): each name takes its part of the value.</summary>
    private void Destructure(int open, Ty? value, bool single = false)
    {
        var close = _t[open].Match;
        if (close < 0) return;
        var parts = Project.SplitCommas(_t, open + 1, close);
        for (var n = 0; n < parts.Count; n++)
        {
            var (a, b) = parts[n];
            while (a < b && (_t[a].Text is "..." or "&" or "*" or ".." || _t[a].Reserved)) a++;
            if (a >= b) continue;
            if (_t[open].Is("{") && a > 0 && _t[a - 1].Is("...") && _t[a].Kind == TokKind.Word && _r.Family == "javascript") { Set(_t[a].Text, value?.Vague); continue; } // { users, ...rest }
            if (_t[a].Kind == TokKind.Open) { Destructure(a, null); continue; }
            if (_t[a].Kind != TokKind.Word) continue;
            Ty? type = null;
            var name = _t[a].Text;
            if (_r.Family == "javascript" && Enumerable.Range(a + 1, b - a - 1).FirstOrDefault(k => _t[k].Is("=")) is > 0 and var preset && !_t[a + 1].Is(":")) Expression(preset + 1, b, out type);
            if (_t[open].Is("{"))
            {
                var found = value?.InProject == true ? Find(value, name) : null;
                if (found != null)
                {
                    foreach (var (s, _) in found) Use(s, _t[a].Line, !value!.Soft, value.Soft ? "worked out from callers" : "taken out of a value of its type", a);
                    if (found.Count > 0) type = TypeOf(found[0].Symbol, found[0].Via);
                }
                if (a + 2 <= b - 1 + 1 && a + 1 < b && _t[a + 1].Is(":") && a + 2 < b)
                {
                    if (_t[a + 2].Kind == TokKind.Open) { Destructure(a + 2, type); continue; }
                    name = _t[a + 2].Text;
                }
            }
            else if (_r.NamesParts && PartsOf(value, parts.Count) is { } each) type = each[n];
            else type = single || parts.Count == 1 ? value?.Vague : value is { Name: "()" or "tuple" or "Tuple" } ? (n < value.Args.Length ? value.Args[n] : null) : value is { Args.Length: 2 } ? value.Args[n < 2 ? n : 1] : value?.Element?.Vague;
            if (a + 1 < b && _t[a + 1].Is(":") && !_t[open].Is("{")) { var k = a + 2; type = Project.ReadType(this, _t, ref k, b); }
            if (Unit == File.Parsed.Root && File.Small.TryGetValue(_t[open].Is("{") && a + 2 < b && _t[a + 1].Is(":") ? a + 2 : a, out var shared) && shared.Owner == null) { Observe(shared, type); continue; }
            if (value?.Module != null && Unit == File.Parsed.Root && File.Imports.ContainsKey(name)) continue; // const { pay } = require(…): an import, not a local
            Set(name, type);
        }
    }

    /// <summary>for x in xs, for (const x of xs), foreach ($xs as $k => $x), for (Order o : orders).</summary>
    private int ForLoop(int i, int end)
    {
        var j = i + 1;
        if (At(j, end, "await")) j++;
        var stop = end;
        if (At(j, end, "(") && Close(j, end) is > 0 and var close) { j++; stop = close; }
        if (j >= stop) return -1;
        if (_r.In.Contains("as"))
        {
            var after = Expression(j, stop, out var value);
            if (!At(after, stop, "as")) { Block(after, stop); return stop < end ? stop + 1 : stop; }
            var names = Enumerable.Range(after + 1, stop - after - 1).Where(k => _t[k].Var).ToList();
            for (var k = 0; k < names.Count; k++) Set(_t[names[k]].Text, k == names.Count - 1 ? value?.Element : null);
            if (CommentType(_t[i].Line) is { } noted && names.Count > 0) Set(_t[names[^1]].Text, noted, true);
            return stop < end ? stop + 1 : stop;
        }
        var k0 = j;
        if (_r.Declare.Contains(_t[k0].Text) || _t[k0].Is("case")) k0++;
        if (k0 >= stop) return -1;
        var bind = new List<int>();
        var pattern = -1;
        if (_t[k0].Kind == TokKind.Open && _t[k0].Match > k0 && _t[k0].Match < stop) { pattern = k0; k0 = _t[k0].Match + 1; }
        else
            while (k0 < stop && _t[k0].Kind == TokKind.Word && !_t[k0].Reserved)
            {
                bind.Add(k0++);
                if (At(k0, stop, ",")) k0++;
                else break;
            }
        if (bind.Count == 0 && pattern < 0) return -1;
        Ty? declared = null;
        if (At(k0, stop, ":") && _r.Typed == TypePlace.After && !_r.In.Contains(":")) { k0++; declared = Project.ReadType(this, _t, ref k0, stop); }
        if (k0 >= stop) return -1;
        if (_t[k0].Is(":=") && k0 + 1 < stop && _r.In.Contains(_t[k0 + 1].Text)) return Assign(bind, k0 + 1, stop, true);
        if (At(k0, stop, "=") && bind.Count == 1 && _r.Words.Contains("end")) { Set(_t[bind[0]].Text, Ty.Named("number")); return k0 + 1; } // for i = 1, 10
        if (!_r.In.Contains(_t[k0].Text)) return -1;
        var next = Expression(k0 + 1, stop, out var from);
        from = Unref(from);
        var item = declared ?? (bind.Count > 1 ? from?.Element : from?.Each);
        if (pattern >= 0) Destructure(pattern, from is { Args.Length: 2 } ? from : item);
        else for (var n = 0; n < bind.Count; n++) Set(_t[bind[n]].Text, bind.Count > 1 && item is { Name: "tuple" or "Tuple" or "()", Of.Length: 0 } ? n < item.Args.Length ? item.Args[n] : null : n == bind.Count - 1 ? item : null);
        return next;
    }

    // ---- expressions -------------------------------------------------------------------------------------

    private static readonly HashSet<string> Prefix = new("! - + ~ * & ++ -- ... && ** not await yield throw typeof void delete move ref out in unsafe async try const sizeof checked unchecked go defer *= - static @ ^ params mut lazy synchronized do then begin".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> SoftOps = new("?? || ?: or and && else ? |> |".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> HardOps = new("+ - * / % == != === !== < > <= >= <=> & ^ << .. ..< ... in is not div mod xor eq ne lt gt le ge until to downTo step =~ -eq -ne -gt -lt -ge -le -and -or -like -match -join -f -split -replace -contains -in ** // ~ =~ !~ % ++ --".Split(' '), StringComparer.Ordinal);

    /// <summary>Could an expression start here?</summary>
    private bool Operand(int i)
    {
        var t = _t[i];
        if (t.Kind is TokKind.String or TokKind.Number or TokKind.Open) return true;
        if (t.Kind == TokKind.Word) return !t.Reserved || t.Text == "typeof" && _r.Typed == TypePlace.Before || _r.Self.Contains(t.Text) || _r.Super.Contains(t.Text) || _r.New.Contains(t.Text) || _r.Functions.Contains(t.Text) || Literals.Contains(t.Text) || _r.Require.Contains(t.Text)
            || i + 1 < _t.Length && (_t[i + 1].Is(".") || _t[i + 1].Is("(")) && !Prefix.Contains(t.Text) && !NotCalls.Contains(t.Text);
        return t.Is("<") && File.Elements.ContainsKey(i) || t.Is("|") && _r.Lambda.Contains("pipes") || t.Is("||") && _r.Lambda.Contains("pipes") || t.Is("::") || t.Is("\\") || t.Is(".") && _r.Lambda.Contains("braces");
    }

    private static readonly HashSet<string> Literals = new("true false null nil None True False undefined NULL nullptr NA Nil".Split(' '), StringComparer.Ordinal);
    private static readonly HashSet<string> NotCalls = new("if while for foreach switch catch return when match elif elseif until unless with using lock and or not in is as assert case guard else do then end import package from select fixed synchronized except raise yield throw await del print".Split(' '), StringComparer.Ordinal);

    private int Expression(int i, int end, out Ty? type, Ty? hint = null)
    {
        type = null;
        if (++_depth > 200) { _depth--; return end; }
        var parts = new List<Ty?>();
        var hard = false;
        var questions = 0;
        bool altered = false, replaced = false, plain = true, plus = true;
        var start = i;
        var want = _want;
        _want = null;
        _target = default;
        while (i < end)
        {
            var awaits = false;
            var range = false;
            while (i < end && (_t[i].Kind is TokKind.Punct or TokKind.Word) && Prefix.Contains(_t[i].Text) && !(_t[i].Is("typeof") && _r.Typed == TypePlace.Before && At(i + 1, end, "(")) && !(_t[i].Kind == TokKind.Word && (!_t[i].Reserved && _t[i].Text is not ("await" or "async" or "yield") || i + 1 < end && _r.Member.Contains(_t[i + 1].Text))) && !(_t[i].Is("|")))
            {
                if (_t[i].Is("await") || _t[i].Is("yield")) awaits |= _t[i].Is("await");
                if (_t[i].Text is not ("-" or "+")) plain = false;
                if (_t[i].Text is "!" or "not") hard = true;
                else if (_t[i].Text is not ("-" or "+" or "await" or "in" or "ref")) { altered = true; replaced |= _t[i].Kind == TokKind.Word; }
                if (i > start && _t[i].NewLine && _r.LineEnds) break;
                i++;
            }
            if (i < end && _t[i].Kind == TokKind.Word && _r.In.Contains(_t[i].Text) && _t[i].Is("range")) { i++; range = true; }
            if (i >= end || !Operand(i) || i > start && _t[i].NewLine && _r.LineEnds && parts.Count > 0 && !Continues(i - 1)) break;
            _want = want;
            var next = Primary(i, end, out var one, hint);
            _want = null;
            if (next <= i) next = i + 1;
            var target = _target;
            if (awaits) one = one is { Args.Length: > 0, Of.Length: 0 } ? one.Element : one?.Vague;
            if (range) one = one?.Element;
            parts.Add(one);
            i = next;
            if (i >= end) break;
            while (_r.Infix && InfixCall(i, end, one, out var joined) is > 0 and var past)
            {
                one = joined;
                parts[^1] = one;
                i = past;
                if (i >= end) break;
                i = Postfix(i, end, ref one, null, one != null);
                parts[^1] = one;
                if (i >= end) break;
            }
            if (i >= end) break;
            if (_r.Matches && _t[i].Is("match") && _t[i].Reserved && At(i + 1, end, "{") && _t[i + 1].Match > 0) { _switches.Push((_t[i + 1].Match, one?.Instance)); break; }
            var op = _t[i];
            if (op.Kind is TokKind.End or TokKind.Close or TokKind.Open or TokKind.String or TokKind.Number) break;
            if (op.NewLine && _r.LineEnds && !(op.Kind == TokKind.Punct && op.Text is "&&" or "||" or "??" or "?:" or "?" or ":" or "+" or "|>" or "==")) break;
            if (op.Kind == TokKind.Punct && (_r.Assign.Contains(op.Text) || op.Text is "??=" or "||=" or "&&="))
            {
                if (File.Small.TryGetValue(i - 1, out var made) && made.Role == Role.Callable && made.BodyAt > i)
                {
                    // Order.prototype.pay = function (…) { … }
                    i = AfterName(i - 1, end);
                    type = null;
                    _depth--;
                    return i;
                }
                if (_r.LeadingDot || Wants(i + 1, end)) _want = one?.Instance ?? (target.Local != null && _vars.TryGetValue(target.Local, out var into) ? into.Type : target.Symbols?.FirstOrDefault()?.Type)?.Instance;
                i = Expression(i + 1, end, out var value, _r.NamesParts ? GivenTo(one ?? (target.Local != null && _vars.TryGetValue(target.Local, out var fn) ? fn.Type : target.Symbols?.FirstOrDefault()?.Type)) : null);
                _want = null;
                Teach(target, value);
                type = value;
                _depth--;
                return i;
            }
            if (op.Kind == TokKind.Punct && op.Text is "+=" or "-=" or "*=" or "/=" or "|=" or "&=" or "%=") { i++; hard = true; continue; }
            if (op.Is("?") && _r.Lambda.Count > 0 || op.Is("?") && !_r.LineEnds)
            {
                questions++;
                i++;
                if (_r.NamesParts) { parts.Clear(); (hard, plain) = (false, false); } // what was asked says nothing about the two answers
                continue;
            }
            if (op.Is(":") && questions > 0) { questions--; i++; continue; }
            if (op.Is("if") && _r.Lambda.Count == 0 && _r.Functions.Contains("lambda") && !op.NewLine)
            {
                // a if test else b
                i = Expression(i + 1, end, out _);
                if (At(i, end, "else")) { i++; continue; }
                break;
            }
            if (op.Kind == TokKind.Punct && one is { Of.Length: > 0, Static: false } && HardOps.Contains(op.Text) | op.Text is "|" or "<<" && Find(one, op.Text) is { Count: > 0 } overloaded)
            {
                // a <=> b, list << order: the left side's own operator
                foreach (var (s, _) in overloaded) Use(s, op.Line, !one.Soft, one.Soft ? "worked out from callers" : "operator of the value's type");
                parts[^1] = TypeOf(overloaded[0].Symbol, overloaded[0].Via);
                i = Expression(i + 1, end, out _);
                if (parts[^1] == null) hard = true;
                break;
            }
            if (_r.LeadingDot && op.Text is "==" or "!=" or "~=" or "??") want = one is { Useful: true } ? one.Instance : want;
            else if (_r.LeadingDot && op.Text is "&&" or "||") want = null;
            if (SoftOps.Contains(op.Text) && !(op.Kind == TokKind.Word && !op.Reserved)) { plain = false; if (op.Text is "&&" or "and") hard = parts.Count > 0 && hard; i++; continue; }
            if (HardOps.Contains(op.Text) && (op.Kind == TokKind.Punct || op.Reserved || op.Text.Length > 1 && op.Text[0] == '-') || op.Kind == TokKind.Punct && op.Text.StartsWith('-') && op.Text.Length > 2)
            {
                if (op.Text is "in" && _r.In.Contains("in")) break;
                hard = true;
                plain &= op.Text is "+" or "-" or "*" or "/" or "%" && op.Kind == TokKind.Punct;
                plus &= op.Is("+");
                i++;
                continue;
            }
            break;
        }
        if (parts.Count == 1 && !hard) type = parts[0];
        else if (hard) type = plain && questions == 0 && _r.ChecksTypes ? TypeRules.Sum(_r, parts, plus) ?? Ty.Outside : Ty.Outside;
        else
        {
            foreach (var p in parts) type = Ty.Merge(type, p);
            if (parts.Contains(null)) type = type?.Vague;
        }
        // *total, &total, typeof total: something else than total
        if (altered && (replaced || type is { Of.Length: 0 })) type = type?.Vague;
        _depth--;
        return i;
    }

    private bool Continues(int i) => _t[i].Kind == TokKind.Punct || _t[i].Kind == TokKind.Open || _t[i].Kind == TokKind.Word && _t[i].Reserved;

    private void Teach(Target target, Ty? value)
    {
        if (target.Item)
        {
            if (value is not { Useful: true }) return;
            value = Ty.Named("[]", value.Instance);
            if (target.Local != null)
            {
                if (_vars.TryGetValue(target.Local, out var held) && !held.Fixed && held.Type is not { Useful: true }) _vars[target.Local] = new Local { Type = value, Depth = held.Depth, Assigned = true };
                return;
            }
        }
        if (target.Local != null)
        {
            if (!_vars.TryGetValue(target.Local, out var old) || !old.Fixed) _vars[target.Local] = new Local { Type = old.Type?.Of.Length > 0 && value?.Of.Length > 0 ? Ty.Merge(old.Type, value) : old.Type != null && (value == null || old.Type.Said != value.Said) ? (value ?? old.Type).Vague : value, Depth = old.Type == null && !_vars.ContainsKey(target.Local) ? _nest : old.Depth, Assigned = true };
            return;
        }
        if (target.Symbols == null) return;
        foreach (var s in target.Symbols) if (s.Role == Role.Value) Observe(s, value);
    }

    /// <summary>Order order = new() { … }: the type is the one expected there.</summary>
    private bool Wants(int i, int end) => MadeOf(i, end) || _r.NamesParts && At(i, end, "[");
    private bool MadeOf(int i, int end) => i + 1 < end && _r.Typed == TypePlace.Before && _t[i + 1].Is("(") && _r.New.Contains(_t[i].Text) && _t[i].Kind == TokKind.Word;

    /// <summary>One operand and everything attached to it: calls, members, indexes, casts.</summary>
    private int Primary(int i, int end, out Ty? type, Ty? hint)
    {
        var t = _t[i];
        type = null;
        _target = default;
        var want = _want;
        _want = null;
        switch (t.Kind)
        {
            case TokKind.String:
            {
                var j = i + 1;
                while (j < end && _t[j].Hole && _t[j].Match > j) { Block(j + 1, _t[j].Match); j = _t[j].Match + 1; }
                type = Ty.Named(_r.Chars.Count > 0 && t.Text.StartsWith('\'') ? _r.Chars.First() : "string") with { Foreign = true, Exact = IsText(t.Text) };
                return Postfix(j, end, ref type, null, true);
            }
            case TokKind.Number:
                type = Ty.Named("number") with { Foreign = true, Exact = true };
                return Postfix(i + 1, end, ref type, null, true);
            case TokKind.Open:
                _want = want;
                return Group(i, end, out type, hint);
            case TokKind.Punct:
                if (t.Text == "<" && File.Elements.TryGetValue(i, out var past) && past <= end)
                {
                    Block(i + 1, past);
                    type = Ty.Named("Element") with { Foreign = true };
                    return past;
                }
                if (t.Text is "|" or "||")
                {
                    if (!_r.Lambda.Contains("pipes")) return i + 1;
                    var j = i + 1;
                    var saved = Save();
                    if (t.Text == "|")
                    {
                        var open = j;
                        while (j < end && !_t[j].Is("|")) j = _t[j].Match > j ? _t[j].Match + 1 : j + 1;
                        BindLambda(open, j, hint);
                        j++;
                    }
                    if (At(j, end, "->")) { j++; Project.ReadType(this, _t, ref j, end); }
                    return LambdaBody(j, end, saved, out type);
                }
                if (t.Text is "::" or "\\") return i + 1 < end && _t[i + 1].Kind == TokKind.Word ? Primary(i + 1, end, out type, hint) : i + 1;
                if (t.Text == "." && i + 1 < end && _t[i + 1].Kind == TokKind.Word)
                {
                    // Swift: .paid
                    if (_r.LeadingDot && want != null)
                    {
                        if (want.Of.Length > 0 && _r.ConstructMethods.Contains(_t[i + 1].Text)) { type = want.Instance; construct = type; if (_emit && !want.Soft) File.Settled[i + 1] = true; return Postfix(i + 2, end, ref type, null, true, why: "constructed"); }
                        var members = want.Of.Length > 0 ? Find(want, _t[i + 1].Text) : new List<(Symbol Symbol, Ty? Via)>();
                        if (members.Count > 0) { type = null; return Postfix(i + 2, end, ref type, members, true, why: "member of the expected type", sure: !want.Soft); }
                        if (want.Of.Length == 0 && want.Name != null && !IsTypeParameter(want.Name)) { type = Ty.Outside; return Postfix(i + 2, end, ref type, null, true); }
                    }
                    var list = Guess(_t[i + 1].Text, _t[i + 1].Line, -1);
                    type = list?.Count == 1 ? TypeOf(list[0].Symbol, null) is { } g ? g with { Soft = true } : null : Ty.Outside;
                    var own = hint is { Of.Length: > 0 } ? Find(hint, _t[i + 1].Text) : new List<(Symbol Symbol, Ty? Via)>();
                    if (own.Count > 0) { type = null; return Postfix(i + 2, end, ref type, own, true, why: "member of the expected type"); }
                    return Postfix(i + 2, end, ref type, list, true, sure: false, why: "the project's only member with this name");
                }
                return i + 1;
        }
        if (t.Kind != TokKind.Word || File.Keys.Contains(i)) return i + 1;
        var word = t.Text;
        if (_r.New.Contains(word) && !t.Var && !(i + 1 < end && _t[i + 1].Text is not ("\\" or "::") && _r.Member.Contains(_t[i + 1].Text))) return New(i, end, out type, want);
        if (word == "typeof" && _r.Typed == TypePlace.Before && At(i + 1, end, "(") && Close(i + 1, end) is > 0 and var named)
        {
            // typeof(Order).Name is the name of a type, not an order's.
            var k = i + 2;
            Project.ReadType(this, _t, ref k, named);
            type = Ty.Named("Type") with { Foreign = true };
            return Postfix(named + 1, end, ref type, null, true);
        }
        if (_r.Functions.Contains(word) && !(i + 1 < end && _r.Member.Contains(_t[i + 1].Text))) return FunctionLiteral(i, end, hint, out type);
        if (_r.Require.Contains(word) && i + 1 < end)
        {
            var s = _t[i + 1].Is("(") ? i + 2 : i + 1;
            if (s < end && _t[s].Kind == TokKind.String)
            {
                type = Project.Required(File, _t[s].Text);
                var j = _t[i + 1].Is("(") && Close(i + 1, end) is > 0 and var c ? c + 1 : s + 1;
                return Postfix(j, end, ref type, null, true);
            }
        }
        if (_r.Self.Contains(word) && !_vars.ContainsKey(word))
        {
            type = Self != null ? Ty.Is(Self) : null;
            if (word is "cls" or "static" or "Self" && type != null) type = type with { Static = true };
            if (Self == null && _r.Exports.Count > 0) type = null;
            if (type != null) type = type with { Own = true, Exact = _nest == 0 && _lambda == 0 && !(Function != null && Dotted(Function)) || _r.Typed == TypePlace.Before };
            return Postfix(i + 1, end, ref type, null, type != null && Self != null);
        }
        if (_r.Super.Contains(word))
        {
            var bases = Self?.Bases.Where(b => b.Of.Length > 0).ToList();
            type = bases is { Count: > 0 } ? bases.Aggregate((Ty?)null, Ty.Merge) : Ty.Outside;
            if (i + 1 < end && _t[i + 1].Is("("))
            {
                var c = Close(i + 1, end);
                if (c > 0)
                {
                    var args = Arguments(i + 2, c, null, null);
                    if (type!.Of.Length > 0 && !At(c + 1, end, ".")) Construct(type.Of.ToList(), args, t.Line, emitType: false, With(Shape(i + 2, c, false), args));
                    return Postfix(c + 1, end, ref type, null, true);
                }
            }
            // super.close(): no base type of the project has it, so it is the outside one's
            if (_emit && Function != null && Self is { OutsideBase: true } && i + 2 < end && _r.Member.Contains(_t[i + 1].Text) && _t[i + 2].Kind == TokKind.Word && (type!.Of.Length == 0 || Find(type, _t[i + 2].Text).Count == 0)) File.Settled[i + 2] = true;
            return Postfix(i + 1, end, ref type, null, true);
        }
        if (t.Reserved)
        {
            if (_r.Tables) { type = Ty.Outside; return i + 1; } // EXISTS (SELECT …) is not a call
            type = word is "null" or "nil" or "None" or "NULL" or "nullptr" or "undefined" or "Nil" ? null : Project.BuiltIn.Contains(word) ? Ty.Named(word) : Ty.Outside;
            return Literals.Contains(word) ? i + 1 : Postfix(i + 1, end, ref type, null, true);
        }
        // x => …, x -> …
        if (i + 1 < end && _t[i + 1].Text is "=>" or "->" && _r.Lambda.Contains(_t[i + 1].Text) && !_r.Member.Contains(_t[i + 1].Text))
        {
            var saved = Save();
            Set(word, hint);
            return LambdaBody(i + 2, end, saved, out type);
        }
        return Name(i, end, out type);
    }

    private int Name(int i, int end) => Name(i, end, out _);

    /// <summary>java.io.Reader, System.IO.File: a name that starts at the top of the library.</summary>
    private bool IsLibrary(Tok[] t, int i, int end) => Project.IsLibrary(_r, t, i, end);

    /// <summary>A plain name: a local variable, something of the enclosing type, or a name of the project.</summary>
    private int Name(int i, int end, out Ty? type)
    {
        var t = _t[i];
        var word = t.Text;
        type = null;
        if (_vars.TryGetValue(word, out var local) && (t.Var || _r.Sigil == null))
        {
            type = local.Type;
            if (_emit && (t.Var || !Project.NamesType(File, word) || _r.NamesParts && !At(i + 1, end, "."))) File.Settled[i] = true;
            var next = Postfix(i + 1, end, ref type, null, local.Type != null, i);
            if (next == i + 1) _target = new Target { Local = word };
            return next;
        }
        if (_r.Commands && !t.Var)
        {
            var bracket = i > 0 && _t[i - 1].Is("[") && _r.TypeBrackets;
            if (!bracket && !CommandPosition(i)) { type = Ty.Outside; return i + 1; }
        }
        if (_r.It.Contains(word)) { type = _it; return Postfix(i + 1, end, ref type, null, false); }

        // import a.b, then a.b.c
        if (i + 2 < end && _t[i + 1].Is(".") && _r.FileModules)
            for (var k = Math.Min(end, i + 9) - 1; k > i + 1; k--)
            {
                if (_t[k].Kind != TokKind.Word || !_t[k - 1].Is(".")) continue;
                var dotted = string.Concat(_t[i..(k + 1)].Select(x => x.Text));
                if (!File.Imports.TryGetValue(dotted, out var import)) continue;
                type = Project.ValueOf(Project.Resolve(File, import)) ?? Ty.Outside;
                return Postfix(k + 1, end, ref type, null, true);
            }

        if (_r.Labels && File.Labels.Contains(i)) { type = Ty.Outside; return i + 1; }
        if (_r.Matches && i + 1 < end && _t[i + 1].Kind == TokKind.String && _t[i + 1].Adjacent) return Primary(i + 1, end, out type, null); // s"…"
        if (!t.Var && _r.Typed == TypePlace.After && !_r.AssignDeclares && IsTypeParameter(word)) { type = Ty.Named(word) with { Static = true }; return Postfix(i + 1, end, ref type, null, true); }
        if (_r.Tables && SqlName(i, end, out type) is { } sql) return sql;
        Found? found;
        if (word[0] == '$' && File.Page is { IsAngular: true } && (word.StartsWith("$pipe$", StringComparison.Ordinal) || word.StartsWith("$ref$", StringComparison.Ordinal))) return AngularName(i, end, out type);
        if (i >= File.TemplateAt && Self != null && (Self.IsFile || File.Home != null))
        {
            // In a template: what the script declares, then the component's own members, then what is there for all.
            if (i > 0 && _t[i - 1].Is("<") && File.Elements.ContainsKey(i - 1)) found = Project.ComponentNamed(File, Unit, word);
            else
            {
                if (!(File.IsSetup && (File.Imports.ContainsKey(word) || File.Top.ContainsKey(word))) && Find(Ty.Is(Self), word) is { Count: > 0 } own) return Postfix(i + 1, end, ref type, own, true, i, true, "member of its own type");
                found = Project.Lookup(File, Unit, Self, word, false);
                if (!File.IsSetup && (File.Imports.ContainsKey(word) || File.Top.ContainsKey(word))) found = null;
            }
        }
        else found = Project.Lookup(File, Unit, Self, word, false);
        if (t.Var && found != null && (!_r.Commands || found.Symbols.All(x => x.Role != Role.Value))) found = null; // $x never means a function or class
        if (_r.AttributeSuffix != null && Project.IsAttributeName(_t, i, end)) found = Project.AttributeNamed(File, Unit, Self, word, found);
        if (found == null && _opened.Count > 0)
            for (var k = _opened.Count - 1; k >= 0; k--)
                if (Find(_opened[k], word) is { Count: > 0 } open) return Postfix(i + 1, end, ref type, open, true, i, !_opened[k].Soft, "imported");
        if (found == null && At(i + 1, end, "!") && _r.Deref && Project.Macros(File, word) is { } macros) found = new Found { Symbols = macros, Why = "a macro of the project" };
        if (found == null)
        {
            if (t.Var) return AfterUnknown(i, end, ref type, word);
            // Not a name of the project: from a library, or a local the walker did not see declared.
            if (_r.Exports.Contains(word) && File.Top.Count > 0 && i + 2 < end && !File.Imports.ContainsKey(_t[i + 2].Text) && _r.Member.Contains(_t[i + 1].Text) && !(i + 3 < end && _r.Assign.Contains(_t[i + 3].Text)))
            {
                // exports.pay(…): what this file gives out
                type = new Ty { Module = new[] { File } };
                return Postfix(i + 1, end, ref type, null, true);
            }
            if (IsLibrary(_t, i, end))
            {
                // System.IO.Path.Combine(…): Path is the library's, and so is everything on the way to it
                var k = i;
                while (IsStep(k, end) && IsStep(k + 2, end)) { k += 2; if (_emit) File.Settled[k] = true; }
                type = new Ty { Name = _t[k].Text, Foreign = true, Static = true };
                return Postfix(k + 1, end, ref type, null, true);

                bool IsStep(int at, int stop) => at + 2 < stop && _r.Member.Contains(_t[at + 1].Text) && _t[at + 2].Kind == TokKind.Word;
            }
            if (_r.NamesParts && char.IsUpper(word[0]) && At(i + 1, end, ".") && Project.IsOutside(File, word))
            {
                // Avalonia.Input.Key.Enter: nothing below a name that isn't the project's is
                var k = i;
                while (k + 2 < end && _t[k + 1].Is(".") && _t[k + 2].Kind == TokKind.Word && char.IsUpper(_t[k + 2].Text[0]) && !(k + 3 < end && _t[k + 3].Text is "(" or "<")) { k += 2; if (_emit) File.Settled[k] = true; }
                if (k > i) { type = Ty.Outside with { Name = _t[k].Text }; return Postfix(k + 1, end, ref type, null, true); }
            }
            if (Project.HasVue && VueCalls.Contains(word) && i + 1 < end && _t[i + 1].Text is "(" or "<" && _r.Family == "javascript") { type = Ty.Named(word) with { Foreign = true, Static = true }; return Postfix(i + 1, end, ref type, null, true); }
            var own = _r.BuiltIns.Contains(word);
            type = own ? new Ty { Name = word, Foreign = true, Static = true } : char.IsUpper(word[0]) || At(i + 1, end, "(") ? Ty.Outside with { Name = word } : null;
            if (At(i + 1, end, "(") && Close(i + 1, end) is > 0 and var close)
            {
                var args = Arguments(i + 2, close, null, null);
                if (_emit && _r.Test.Contains(word) && args.Count > 1) // isinstance(x, (Order, Ticket))
                    foreach (var tested in args[1].Type is { Name: "()" } several ? several.Args : new[] { args[1].Type }) if (tested is { Of.Length: > 0 }) _tested.Add(tested.Instance);
                type = _r.Wraps.Contains(word) && args.Count > 0 ? args[^1].Type?.Instance
                    : own && Project.Given(File, null, word) is { } result ? result
                    : CommonNames.PassesThrough(word) ? args.FirstOrDefault(a => a.Type is { Useful: true }).Type ?? Ty.Outside
                    : word is "defaultdict" or "dict" ? Ty.Outside : Ty.Outside;
                return Postfix(close + 1, end, ref type, null, true);
            }
            return AfterUnknown(i, end, ref type, word);
        }
        if (found.Outside) { type = found.Certain ? found.Value : Ty.Named(word); return Postfix(i + 1, end, ref type, null, true); }
        if (_r.Matches && found.Symbols.Count > 1 && found.Symbols.Any(s => s.Kind == "object") && found.Symbols.Any(s => s.Role == Role.Type && s.Kind != "object"))
        {
            // class Order and object Order: which one a name means depends on where it stands
            var written = i > 0 && _t[i - 1].Text is ":" or "[" or "<:" or ">:" or "with" or "extends" or "new";
            var called = At(i + 1, end, "(") || At(i + 1, end, "{");
            var made = found.Symbols.Where(s => s.Kind != "object").ToList();
            var single = found.Symbols.Where(s => s.Kind == "object").ToList();
            var pick = written ? made : called ? made.Any(s => Project.Says(s, "case")) && !single.Any(s => s.Members?.ContainsKey("apply") == true) ? made : single : At(i + 1, end, ".") ? single : found.Symbols;
            found = new Found { Symbols = pick, Sure = found.Sure, Why = found.Why, Value = found.Value };
        }
        if (_r.NamesParts && At(i + 1, end, "(") && found.Symbols.Count > 0 && found.Symbols.All(s => s.Role == Role.Type) && Project.StaticNamed(File, word) is { } called0) found = called0;
        if (_r.Typed == TypePlace.Before && MeansType(i, end, found) is { } asType) found = asType;
        if (found.Outside) { type = found.Certain ? found.Value : Ty.Named(word); return Postfix(i + 1, end, ref type, null, true); }
        if (_r.Typed == TypePlace.Before && _r.GenericOpen == "<" && At(i + 1, end, "<") && found.Symbols.Count > 0 && found.Symbols.All(s => s.Role == Role.Type) && Project.AngleEnd(_t, i + 1, end) > 0)
        {
            // Option<T> is another type than Option
            var past = i;
            type = Project.ReadType(this, _t, ref past, Math.Min(end, Project.AngleEnd(_t, i + 1, end) + 1), true);
            if (type != null && past > i + 1) { type = type with { Static = true }; return Postfix(past, end, ref type, null, true); }
        }
        if (found.Symbols.Count == 0)
        {
            type = found.Value;
            return Postfix(i + 1, end, ref type, null, true);
        }
        var symbols = found.Symbols.Select(s => (Symbol: s, Via: (Ty?)null)).ToList();
        // class, extension or namespace members seen through the enclosing type keep its arguments.
        if (_target.Symbols == null) _target = new Target { Symbols = found.Symbols };
        var teach = _target;
        var after = Postfix(i + 1, end, ref type, symbols, true, i, found.Sure, found.Why);
        if (after == i + 1) _target = teach;
        return after;
    }

    /// <summary>
    /// public Color Color: the name is a member and also a type. It is the type where a name is declared with it
    /// (Color c, Color? c, Color[] c, List&lt;Color&gt;) and before something only the type itself has (Color.Red).
    /// </summary>
    private Found? MeansType(int i, int end, Found found)
    {
        if (found.Symbols.Count == 0 || !found.Symbols.All(s => (s.Role == Role.Value || _r.NamesParts && s.Role == Role.Callable) && s.Owner != null)) return null;
        var j = i + 1;
        if (j >= end) return null;
        // Action<int> run: a property takes no type arguments
        if (_r.GenericOpen == "<" && _t[j].Is("<") && Project.AngleEnd(_t, j, end) is > 0 and var angle && angle + 1 < end && (_t[angle + 1].Name || _t[angle + 1].Text is "(" or ">" or "," or "?")) { if (found.Symbols.Any(s => s.Role != Role.Value)) return null; if (!Project.NamesType(File, _t[i].Text)) return Found.External; }
        else if (!Project.NamesType(File, _t[i].Text)) return null;
        var type = Project.Lookup(File, Unit, Self, _t[i].Text, true);
        if (type is not { Outside: false, Symbols.Count: > 0 } || type.Symbols.Any(s => s.Role != Role.Type)) return null;
        if (_t[j].Text is "." or "::" && j + 1 < end && _t[j + 1].Kind == TokKind.Word)
        {
            var member = Find(Ty.Is(type.Symbols[0], true), _t[j + 1].Text);
            if (member.Count == 0) return null;
            var value = TypeOf(found.Symbols[0], null);
            if (value is { Of.Length: > 0 } && Find(value, _t[j + 1].Text) is { Count: > 0 } && !value.Of.Contains(type.Symbols[0])) return null;
            return member.All(m => m.Symbol.Role == Role.Type || m.Symbol.Owner is { IsEnum: true } || Project.Says(m.Symbol, "static") || Project.Says(m.Symbol, "const")) ? type : null;
        }
        while (j < end && !_t[j].NewLine && (_t[j].Text is "?" or "*" or "&" || _t[j].Is("[") && _t[j].Match == j + 1)) j = _t[j].Match > j ? _t[j].Match + 1 : j + 1;
        if (j < end && _t[j].Is("<") && Project.AngleEnd(_t, j, end) is > 0 and var close) j = close + 1;
        return j < end && _t[j].Name && !_t[j].NewLine && !_t[j - 1].Is(".") ? type : null;
    }

    private int AfterUnknown(int i, int end, ref Ty? type, string word)
    {
        var next = Postfix(i + 1, end, ref type, null, type != null, i);
        if (next == i + 1 && _t[i].Var) _target = new Target { Local = word };
        return next;
    }

    private bool CommandPosition(int i)
    {
        if (i == 0) return true;
        var t = _t[i];
        var p = _t[i - 1];
        if (t.NewLine && !p.Is("\\")) return true;
        if (p.Kind == TokKind.End || p.Kind == TokKind.Open && (p.Text is "(" or "{")) return true;
        if (p.Text is "|" or "||" or "&&" or "&" or "!" or "=" or "." or "::") return true;
        if (!_r.TypeBrackets && _r.Commands && !t.Adjacent)
        {
            // TIMEOUT="$2" finish_test …: a command after what is set for it
            var k = i - 1;
            while (k > 0 && (_t[k].Hole && _t[k].Kind == TokKind.Close || _t[k].Adjacent && !_t[k].NewLine)) k = _t[k].Kind == TokKind.Close && _t[k].Match > 0 ? _t[k].Match - (_t[k].Hole ? 1 : 0) : k - 1;
            if (k + 1 < i && _t[k].Kind == TokKind.Word && _t[k + 1].Is("=")) return CommandPosition(k);
            if (p.Kind == TokKind.Punct && p.Text.Length > 1 && p.Text[^1] == ')') return true; // prod) release ;;
        }
        if (p.Is("in") && _r.TypeBrackets) return true; // foreach ($x in Get-Orders)
        return p.Kind == TokKind.Word && p.Text is "then" or "do" or "else" or "if" or "while" or "until" or "elif" or "time" or "exec" or "command" or "return" or "trap" or "eval" or "xargs" or "-not";
    }

    /// <summary>pay "$order", Get-Total $order: an argument follows on the same line.</summary>
    private bool BareArguments(int i, int end)
    {
        if (i + 1 >= end || _t[i + 1].NewLine || _t[i + 1].Adjacent) return false;
        var n = _t[i + 1];
        if (n.Kind is TokKind.String or TokKind.Number) return true;
        if (n.Kind == TokKind.Word) return !n.Reserved || _r.Self.Contains(n.Text) || Literals.Contains(n.Text) || _r.New.Contains(n.Text);
        if (n.Kind == TokKind.Open) return n.Text is "[" or "(" && n.Match > 0;
        return n.Text.StartsWith('-') && n.Text.Length > 1;
    }

    private int Group(int i, int end, out Ty? type, Ty? hint)
    {
        var t = _t[i];
        type = null;
        var want = _want;
        _want = null;
        var close = Close(i, end);
        if (close < 0) return i + 1;
        if (t.Is("(") && _r.Tables && i + 1 < close && Queries.Contains(_t[i + 1].Text))
        {
            SqlBlock(i + 1, close);
            type = Ty.Outside;
            return close + 1;
        }
        if (t.Is("("))
        {
            // (a, b) => …
            var k = close + 1;
            if (k < end && At(k, end, ":") && _r.Typed == TypePlace.After && _r.Lambda.Contains("=>")) { var probe = k + 1; while (probe < end && !_t[probe].Is("=>") && _t[probe].Kind != TokKind.End && !_t[probe].Is(",") && !_t[probe].Is("=") && !_t[probe].Is("?")) probe = _t[probe].Match > probe ? _t[probe].Match + 1 : probe + 1; if (At(probe, end, "=>")) k = probe; }
            if (k < end && _r.Lambda.Contains(_t[k].Text) && _t[k].Text is "=>" or "->" && !_r.Member.Contains(_t[k].Text) || _r.Typed == TypePlace.Before && k < end && _r.Lambda.Contains("{") && _t[k].Is("{"))
            {
                var saved = Save();
                BindLambda(i + 1, close, hint);
                if (k > close + 1) { var r = close + 2; Project.ReadType(this, _t, ref r, k); }
                return LambdaBody(_t[k].Is("{") ? k : k + 1, end, saved, out type);
            }
            // (Order)x
            var tuple = _r.NamesParts && Project.IsTupleType(_t, i);
            if (!tuple && _r.Typed == TypePlace.Before && !_r.TypeBrackets && k < end && !_t[k].NewLine && close > i + 1 && _t[i + 1].Kind == TokKind.Word && !_vars.ContainsKey(_t[i + 1].Text)
                && (_t[k].Kind is TokKind.Word && (!_t[k].Reserved || _r.Self.Contains(_t[k].Text) || _r.New.Contains(_t[k].Text)) || _t[k].Kind is TokKind.String or TokKind.Number || _t[k].Is("(") || _t[k].Is("&") && _r.ConstructLiteral)
                && Enumerable.Range(i + 1, close - i - 1).All(x => _t[x].Kind == TokKind.Word || _t[x].Text is "." or "<" or ">" or "," or "?" or "*" or "[" or "]" or "::" or "\\" or "&"))
            {
                var j = i + 1;
                var cast = Project.ReadType(this, _t, ref j, close);
                if (cast != null)
                {
                    while (_t[k].Is("&")) k++;
                    var next = Primary(k, end, out _, null);
                    type = cast.Instance;
                    return next;
                }
            }
            if (tuple)
            {
                // (string Name, Order First) best = …, and (string Name, Order First) Best()
                var past = i;
                type = Project.ReadType(this, _t, ref past, end)?.Instance;
                if (At(past, end, "=")) Destructure(i, type);
                else if (past < end && _t[past].Name && !File.Declares.Contains(past)) Set(_t[past++].Text, type, true);
                return past;
            }
            if (HasFor(i + 1, close) is > 0 and var loop) type = Comprehension(i + 1, close, loop);
            else
            {
                var parts = new List<Ty?>();
                var names = new List<string?>();
                foreach (var (a0, b) in Project.SplitCommas(_t, i + 1, close))
                {
                    var a = a0;
                    if (_r.NamesParts && _t[a].Kind == TokKind.Word && TypedDeclaration(a, b) is > 0 and var typed)
                    {
                        // Pay(List<Order> orders): what a method takes
                        if (typed < b) Block(typed, b);
                        parts.Add(null);
                        names.Add(null);
                        continue;
                    }
                    if (_r.NamesParts) names.Add(PartName(ref a, b));
                    _want = want is { Name: "()", Result: null } ? parts.Count < want.Args.Length ? want.Args[parts.Count]?.Instance : null : close == b ? want : null;
                    var n = Expression(a, b, out var one);
                    if (n < b) { if (parts.Count == 0 && n > a) { _last = one; Block(n, b); one = _last; } else Block(n, b); }
                    parts.Add(one);
                }
                type = parts.Count == 1 ? _t[close - 1].Is(",") ? Ty.Named("()", parts[0]) : parts[0] : parts.Count == 0 ? Ty.Outside : Ty.Tuple(parts.ToArray(), names.Any(n => n != null) ? names.ToArray() : null);
            }
            return Postfix(close + 1, end, ref type, null, type != null);
        }
        if (t.Is("["))
        {
            if (_r.TypeBrackets && i + 1 < close && _t[i + 1].Kind == TokKind.Word)
            {
                // [Order]::new(), [Order]$x
                var j = i;
                var named = Project.ReadType(this, _t, ref j, close + 1);
                if (close + 1 < end && _r.Member.Contains(_t[close + 1].Text)) { type = named == null ? null : named with { Static = true }; return Postfix(close + 1, end, ref type, null, true); }
                if (close + 1 < end && Operand(close + 1) && !_t[close + 1].NewLine)
                {
                    if (_t[close + 1].Var && close + 2 < end && _r.Assign.Contains(_t[close + 2].Text) && !File.Declares.Contains(close + 1))
                    {
                        // [int] $total = 3
                        Set(_t[close + 1].Text, named?.Instance, true);
                        type = named?.Instance;
                        return Expression(close + 3, end, out _);
                    }
                    var next = Primary(close + 1, end, out _, null);
                    type = named?.Instance;
                    if (_target.Local != null) Set(_target.Local, type, true);
                    return next;
                }
                type = named;
                return close + 1;
            }
            // []*Order{…}, [3]int{…}
            if (_r.Typed == TypePlace.Space && close + 1 < end && !_t[close + 1].NewLine && (_t[close + 1].Kind == TokKind.Word || _t[close + 1].Text is "*" or "["))
            {
                var j = i;
                type = Project.ReadType(this, _t, ref j, end);
                if (j > i) return Postfix(j, end, ref type, null, true);
            }
            if (HasFor(i + 1, close) is > 0 and var loop) { type = Ty.Named("[]", Comprehension(i + 1, close, loop)); return Postfix(close + 1, end, ref type, null, true); }
            Ty? item = null;
            var each = _r.LeadingDot || _r.NamesParts ? ItemWanted(want) : null;
            foreach (var (a, b) in Project.SplitCommas(_t, i + 1, close))
            {
                _want = want?.Args.Length == 2 ? want.Args[0]?.Instance : each;
                var n = Expression(a, b, out var one);
                _want = each;
                if (n < b && _t[n].Text is ":" or "=>") n = Expression(n + 1, b, out one);
                _want = null;
                if (n < b) Block(n, b);
                item = Ty.Merge(item, one);
            }
            type = Ty.Named("[]", item?.Instance ?? (_r.NamesParts ? each : null));
            return Postfix(close + 1, end, ref type, null, true);
        }
        if (_r.Lambda.Contains("braces")) { var n = BraceLambda(i, end, hint, out type); return Postfix(n, end, ref type, null, true); }
        if (HasFor(i + 1, close) is > 0 and var inner) type = Ty.Named("{}", Comprehension(i + 1, close, inner));
        else type = ObjectBody(i + 1, close, null) ?? Ty.Outside;
        return Postfix(close + 1, end, ref type, null, true);
    }

    /// <summary>(Name: order.Title, order.Total, count): what a part of a tuple is called, by what is written before it or by its own last name.</summary>
    private string? PartName(ref int a, int b)
    {
        if (a + 2 < b && _t[a].Kind == TokKind.Word && _t[a + 1].Is(":"))
        {
            if (_emit) File.Settled[a] = true;
            a += 2;
            return _t[a - 2].Text;
        }
        for (var k = a; k < b; k++) if (_t[k].Kind != TokKind.Word && !_r.Member.Contains(_t[k].Text)) return null;
        return b > a && _t[b - 1].Kind == TokKind.Word && (b - a == 1 || _r.Member.Contains(_t[b - 2].Text)) ? _t[b - 1].Text : null;
    }

    /// <summary>What the items of a list are expected to be: those of [Order], or what a type made from a list takes.</summary>
    private Ty? ItemWanted(Ty? want)
    {
        if (want == null) return null;
        if (want.Of.Length == 0) return want.Args.LastOrDefault()?.Instance;
        foreach (var (s, via) in Find(want, "init"))
            if (s.Parameters?.FirstOrDefault(p => p.Label is "arrayLiteral" or "dictionaryLiteral")?.Declared is { } one) return Project.Substitute(one.Name == "[]" ? one.Element : one, s.Owner, via)?.Instance;
        return null;
    }

    /// <summary>switch order.state { case .paid(let on): … }, if case .paid = order.state: names in a pattern are those of the type it is held against.</summary>
    private int Switch(int i, int end)
    {
        while (_switches.Count > 0 && _switches.Peek().End < i) _switches.Pop();
        if (_t[i].Is("switch"))
        {
            var open = Expression(i + 1, end, out var on);
            while (open < end && !_t[open].Is("{")) { var next = Statement(open, end); open = next > open ? next : open + 1; }
            if (open >= end || Close(open, end) is not (> 0 and var close)) return open;
            _switches.Push((close, on?.Instance));
            return open + 1;
        }
        if (i + 1 >= end || File.Declares.Contains(i + 1)) return -1;
        if (i > 0 && (_t[i - 1].Text is "if" or "guard" or "while" or "," && !_t[i].NewLine || _t[i - 1].Is(",")) && ToAssign(i + 1, end) is > 0 and var equals)
        {
            var after = Expression(equals + 1, end, out var on);
            CasePattern(i + 1, equals, on?.Instance, false);
            return after;
        }
        var of = _switches.Count > 0 ? _switches.Peek().Of : null;
        var stop = i + 1;
        while (stop < end && !_t[stop].Is(":") && !_t[stop].Is("{")) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
        var at = i + 1;
        while (at < stop)
        {
            if (_t[at].Is(",")) { at++; continue; }
            if (_t[at].Is("where")) { at = Math.Max(at + 1, Expression(at + 1, stop, out _)); continue; }
            var next = CasePattern(at, stop, of, false);
            at = next > at ? next : at + 1;
        }
        return stop + 1;

        int ToAssign(int k, int to)
        {
            for (; k < to; k = _t[k].Match > k ? _t[k].Match + 1 : k + 1)
            {
                if (_t[k].Is("=")) return k;
                if (_t[k].Kind is TokKind.End or TokKind.Close || _t[k].Is("{") || _t[k].Is(":") && _t[k].Kind == TokKind.Punct) return -1;
            }
            return -1;
        }
    }

    private int CasePattern(int i, int end, Ty? of, bool binds)
    {
        if (i >= end) return end;
        var t = _t[i];
        if (t.Text is "let" or "var" && t.Kind == TokKind.Word) return CasePattern(i + 1, end, of, true);
        if (t.Is("_")) return i + 1;
        if (t.Is("is")) { var k = i + 1; Project.ReadType(this, _t, ref k, end); return Math.Max(k, i + 1); }
        if (t.Is("(") && Close(i, end) is > 0 and var close)
        {
            var parts = Project.SplitCommas(_t, i + 1, close);
            for (var n = 0; n < parts.Count; n++)
                CasePattern(Unlabelled(parts[n].Start, parts[n].End, out _), parts[n].End, parts.Count == 1 ? of : of is { Name: "()" } && n < of.Args.Length ? of.Args[n]?.Instance : null, binds);
            return Cast(close + 1);
        }
        // .paid(let on), State.paid(let on)
        var name = -1;
        List<(Symbol Symbol, Ty? Via)>? hits = null;
        var sure = true;
        if (t.Is(".") && i + 1 < end && _t[i + 1].Kind == TokKind.Word)
        {
            name = i + 1;
            if (of is { Of.Length: > 0 }) { hits = Find(of, _t[name].Text); sure = !of.Soft; }
            else if (of == null) { hits = Guess(_t[name].Text, _t[name].Line, -1); sure = false; }
        }
        else if (t.Name && At(i + 1, end, ".") && !_vars.ContainsKey(t.Text))
        {
            var last = i;
            while (last + 2 < end && _t[last + 1].Is(".") && _t[last + 2].Kind == TokKind.Word) last += 2;
            if (last + 1 >= end || _t[last + 1].Text is "(" or "," or "?" or "where")
            {
                var k = i;
                if (Project.ReadType(this, _t, ref k, last - 1) is { Of.Length: > 0 } type) hits = Find(type with { Static = true }, _t[last].Text);
                name = last;
            }
        }
        if (name >= 0)
        {
            foreach (var (s, _) in hits ?? new()) Use(s, _t[name].Line, sure, sure ? "matched on a value of its type" : "the project's only member with this name", name);
            var j = name + 1;
            if (At(j, end, "(") && Close(j, end) is > 0 and var last)
            {
                var ps = hits?.Count > 0 ? hits[0].Symbol.Parameters : null;
                var parts = Project.SplitCommas(_t, j + 1, last);
                for (var n = 0; n < parts.Count; n++)
                {
                    var from = Unlabelled(parts[n].Start, parts[n].End, out var label);
                    var p = ps == null ? null : label != null ? ps.FirstOrDefault(x => x.Label == label) : parts.Count == ps.Count ? ps[n] : null;
                    var held = Project.Substitute(p?.Declared, hits?.FirstOrDefault().Symbol?.Owner, of)?.Instance ?? (ps == null && of != null && _t[name].Is("some") ? of : ps?.Count > 1 && parts.Count == 1 ? Ty.Named("()", ps.Select(x => x.Declared).ToArray()) : null);
                    CasePattern(from, parts[n].End, held, binds);
                }
                j = last + 1;
            }
            return Cast(j);
        }
        if (binds && t.Name && !At(i + 1, end, "(") && !At(i + 1, end, ".")) { Set(t.Text, of); var j = i + 1; if (At(j, end, ":")) { j++; if (Project.ReadType(this, _t, ref j, end) is { } said) Set(t.Text, said, true); } return Cast(j, t.Text); }
        _want = of;
        var next = Expression(i, end, out _);
        _want = null;
        return Math.Max(next, i + 1);

        int Unlabelled(int a, int b, out string? label)
        {
            label = a + 1 < b && _t[a].Kind == TokKind.Word && _t[a + 1].Is(":") ? _t[a].Text : null;
            return label != null ? a + 2 : a;
        }

        int Cast(int j, string? named = null)
        {
            while (At(j, end, "?")) j++;
            if (!At(j, end, "as")) return j;
            j++;
            var to = Project.ReadType(this, _t, ref j, end);
            if (named != null) Set(named, to, true);
            return j;
        }
    }

    private int HasFor(int i, int close)
    {
        if (!_r.AssignDeclares || !_r.Functions.Contains("lambda")) return -1;
        for (var k = i; k < close; k = _t[k].Match > k ? _t[k].Match + 1 : k + 1)
            if (_t[k].Is("for") && _t[k].Kind == TokKind.Word && k > i) return k;
        return -1;
    }

    /// <summary>[f(x) for x in xs if g(x)]: the loops first, then the value they make.</summary>
    private Ty? Comprehension(int i, int close, int loop)
    {
        var k = loop;
        if (k > i && _t[k - 1].Is("async")) loop--;
        while (k < close)
        {
            var next = _t[k].Is("for") ? ForLoop(k, close) : Statement(k, close);
            k = next > k ? next : k + 1;
        }
        var n = Expression(i, loop, out var type);
        if (n < loop && _t[n].Is(":")) n = Expression(n + 1, loop, out type);
        if (n < loop) Block(n, loop);
        return type?.Instance;
    }

    /// <summary>{ key: value, … } or { Key = value }: keys of a known type are uses of its members.</summary>
    private Ty? ObjectBody(int i, int close, Symbol? target, Ty? type = null)
    {
        Ty? item = null;
        Ty? spread = null;
        var made = target == null && type == null && File.Made.TryGetValue(i - 1, out var object1) ? target = object1 : null;
        var self = target != null && Project.ThisIn.TryGetValue(target, out var other) ? other : target;
        var store = File.Stores.TryGetValue(i - 1, out var stored) ? stored : null;
        foreach (var (a0, b) in Project.SplitCommas(_t, i, close))
        {
            var a = a0;
            while (a < b && _t[a].Is("async")) a++;
            if (a >= b) continue;
            if (a + 1 < b && _t[a].Kind is TokKind.Word or TokKind.String && _t[a + 1].Text is ":" or "=" or "=>")
            {
                var key = _t[a].Text;
                Symbol? member = target == null && File.Small.TryGetValue(a, out var exported) ? exported : null;
                if (target?.Members != null && target.Members.TryGetValue(key, out var own)) member = own[0];
                if (type is { Of.Length: > 0 })
                    foreach (var (s, _) in Fitting(Find(type, key), -1)) { Use(s, _t[a].Line, !type.Soft, "set in a new value of its type", a); if (s.Role == Role.Value) member ??= s; }
                else if (_t[a].Kind == TokKind.Word && _t[a + 1].Is("=>")) Expression(a, a + 1, out _);
                var given = key == "next" && target == null ? _next : _r.NamesParts ? GivenTo(member?.Declared) : null; // subscribe({ next: order => … })
                if (Wants(a + 2, b)) _want = member?.Declared?.Instance;
                if (given != null) _next = null;
                var n = _t[a + 2 < b ? a + 2 : a + 1].Is("{") && member?.Members != null && _t[a + 2].Match > 0 ? Nested(a + 2, member) : Expression(a + 2, b, out var value, given) is var x && Seen(member, value) ? x : x;
                _want = null;
                if (n < b) Block(n, b);
                continue;
            }
            if (_t[a].Is("[") && _t[a].Match > a && _t[a].Match + 1 < b && _t[_t[a].Match + 1].Is("(") && _r.Family == "javascript" && Close(_t[a].Match + 1, b) is > 0 and var after && after + 1 < b && _t[after + 1].Is("{"))
            {
                // [SET_USER](state, user) { … }
                Expression(a + 1, _t[a].Match, out _);
                var saved = Save();
                BindLambda(_t[a].Match + 2, after, null);
                Inside(null, self ?? store, () => Block(after + 1, b));
                Restore(saved);
                continue;
            }
            if (a + 1 < b && _t[a].Kind == TokKind.Word && _t[a + 1].Is("(") && Close(a + 1, b) is > 0 and var args && args + 1 < b && (_t[args + 1].Is("{") || _t[args + 1].Is(":")))
            {
                // pay(order) { … } in an object
                var saved = Save();
                var known = target?.Members != null && target.Members.TryGetValue(_t[a].Text, out var ms) ? ms[0] : null;
                if (known?.Parameters != null)
                    foreach (var p in known.Parameters)
                    {
                        BindParameter(p);
                        if (p.TypeEnd > p.TypeStart) { var k = p.TypeStart; Project.ReadType(this, _t, ref k, p.TypeEnd, true); }
                        if (p.DefaultEnd > p.DefaultStart) Expression(p.DefaultStart, p.DefaultEnd, out _);
                    }
                else BindLambda(a + 2, args, _t[a].Is("setup") && Self is { IsFile: true } component && Project.PropsType(component) is { } props ? props : null);
                Inside(known, self ?? store, () => Block(args + 1, b));
                Restore(saved);
                continue;
            }
            if (a + 1 == b && type is { Of.Length: > 0 } && _t[a].Kind == TokKind.Word && _r.Typed != TypePlace.Space && _r.Typed != TypePlace.Before) foreach (var (s, _) in Find(type, _t[a].Text)) Use(s, _t[a].Line, true, "set in a new value of its type", a);
            var next = Expression(a, b, out var one);
            if (next < b) Block(next, b);
            if (_t[a].Is("...") && _r.Family == "javascript") { if (one is { Of.Length: > 0 }) spread = Ty.Merge(spread, one.Instance.Vague); continue; }
            if (target != null && a + 1 == b && target.Members != null && target.Members.TryGetValue(_t[a].Text, out var brief)) Observe(brief[0], one);
            item = Ty.Merge(item, one);
        }
        if (made != null || store != null) return Ty.Merge(Ty.Is(made ?? store!), spread);
        if (spread != null) return spread;
        return item is { Useful: true } ? Ty.Named("[]", item.Instance) : null;

        int Nested(int open, Symbol m) { ObjectBody(open + 1, _t[open].Match, m); return _t[open].Match + 1; }
        bool Seen(Symbol? m, Ty? value) { if (m != null) Observe(m, value); return true; }
    }

    private void Inside(Symbol? function, Symbol? self, Action body)
    {
        var (f, s, l, r) = (Function, Self, _lambda, _result);
        var given = _given;
        if (function != null) _result = function.Declared?.Instance;
        if (function != null) { Function = function; _lambda = 0; }
        else _lambda++;
        if (self != null) Self = self;
        body();
        (Function, Self, _lambda, _result) = (f, s, l, r);
        _given = given;
    }

    // ---- lambdas -----------------------------------------------------------------------------------------------

    /// <summary>Methods that put their last argument into a collection.</summary>
    private static readonly HashSet<string> Adds = new("push add append unshift push_back emplace_back Add Push Enqueue enqueue prepend set put store insert addLast addFirst offer".Split(' '), StringComparer.Ordinal);

    private Dictionary<string, Local> Save()
    {
        _nest++;
        return new(_vars, _vars.Comparer);
    }

    /// <summary>Ends a lambda: its names go, but what it assigned to outer variables stays.</summary>
    private void Restore(Dictionary<string, Local> saved)
    {
        _nest--;
        foreach (var (k, v) in _vars)
            if (v.Assigned && saved.TryGetValue(k, out var outer) && outer.Depth == v.Depth && !outer.Fixed) saved[k] = v;
        _vars.Clear();
        foreach (var (k, v) in saved) _vars[k] = v;
    }

    private void BindLambda(int i, int end, Ty? hint)
    {
        var ps = Project.ReadParameters(File, _t, i, end);
        var doc = ps.Count > 0 && _r.DocTypes ? Project.DocAbove(File, i > 0 ? _t[i - 1].Line : 0) : null;
        for (var n = 0; n < ps.Count; n++)
        {
            var p = ps[n];
            Ty? declared = null;
            if (p.TypeEnd > p.TypeStart) { var k = p.TypeStart; declared = Project.ReadType(this, _t, ref k, p.TypeEnd, true); }
            Ty? given = null;
            if (p.DefaultEnd > p.DefaultStart) Expression(p.DefaultStart, p.DefaultEnd, out given);
            if (declared == null && p.Name != null && doc != null && doc.Params.TryGetValue(p.Name, out var said) && Project.ReadTypeText(this, said, _t[i].Line) is { Useful: true } documented) declared = documented;
            // A tuple-like hint gives each parameter its part; otherwise the first (or both, when comparing) gets it.
            var type = declared ?? (hint is { Name: "()" } && !(_r.NamesParts && hint.Result == null) ? (ps.Count > 1 ? n < hint.Args.Length ? hint.Args[n] : null : hint.Args.FirstOrDefault()) : n == 0 && hint != null || _both ? hint : given is { Useful: true } ? given : null);
            if (p.Name != null) Set(p.Name, type?.Instance, declared != null);
            else if (p.PatternStart < p.PatternEnd) Destructure(p.PatternStart, type);
        }
        _both = false;
    }

    private bool _both, _folds;

    /// <summary>How many lambdas are open, their parameters included.</summary>
    private int _nest;

    /// <summary>What the return statements of the function expression at hand give.</summary>
    private Ty? _given;

    private int LambdaBody(int j, int end, Dictionary<string, Local> saved, out Ty? type)
    {
        type = null;
        _lambda++;
        Ty? result = null;
        if (At(j, end, "{") && Close(j, end) is > 0 and var close)
        {
            _last = null;
            var outer = _given;
            _given = null;
            Block(j + 1, close);
            result = _r.ImplicitReturn || _r.Deref ? _last : _given;
            _given = outer;
            j = close + 1;
        }
        else j = Expression(j, end, out result);
        _lambda--;
        Restore(saved);
        type = new Ty { Name = "()", Result = result };
        return j;
    }

    /// <summary>function (a) { … }, def f(a): …, lambda a: …, func(a T) R { … }</summary>
    private int FunctionLiteral(int i, int end, Ty? hint, out Ty? type)
    {
        type = Ty.Outside;
        var j = i + 1;
        while (j < end && _t[j].Is("*")) j++;
        if (j >= end) return j;
        if (_t[i].Is("lambda") || !_t[i].Is("function") && _t[j].Kind == TokKind.Word && _r.Functions.Contains("lambda") && _t[i].Is("lambda"))
        {
            var colon = j;
            while (colon < end && !_t[colon].Is(":")) colon = _t[colon].Match > colon ? _t[colon].Match + 1 : colon + 1;
            var saved = Save();
            var part = hint;
            foreach (var (a, b) in Project.SplitCommas(_t, j, colon))
                for (var k = a; k < b; k++) if (_t[k].Name) { Set(_t[k].Text, part); part = null; if (k + 2 < b && _t[k + 1].Is("=")) Expression(k + 2, b, out _); break; }
            return LambdaBody(colon + 1, end, saved, out type);
        }
        string? name = null;
        if (_t[j].Kind == TokKind.Word && !File.Declares.Contains(j)) { name = _t[j].Text; j++; }
        else if (File.Declares.Contains(j)) return j; // the unit's own "function pay(…)"
        if (At(j, end, _r.GenericOpen)) { var c = _t[j].Match > 0 ? _t[j].Match : Project.AngleEnd(_t, j, end); if (c > 0) j = c + 1; }
        if (!At(j, end, "(") || Close(j, end) is not (> 0 and var close))
        {
            if (name != null) return i + 1; // a word used as a name after all
            return j;
        }
        if (name != null) Set(name, new Ty { Name = "()" }, true);
        var before = Save();
        BindLambda(j + 1, close, hint);
        j = close + 1;
        if (At(j, end, "(") && _t[i].Is("function") && _r.Typed == TypePlace.Before) j++;
        while (j < end && _t[j].Is("use") && At(j + 1, end, "(") && Close(j + 1, end) is > 0 and var uses) j = uses + 1;
        Ty? declared = null;
        if (j < end && _r.Returns.Contains(_t[j].Text)) { j++; declared = Project.ReadType(this, _t, ref j, end); }
        else if (_r.Typed == TypePlace.Space && j < end && !_t[j].Is("{") && !_t[j].NewLine && _t[j].Kind != TokKind.End && _t[j].Kind != TokKind.Close && !_t[j].Is(",")) declared = Project.ReadType(this, _t, ref j, end);
        if (At(j, end, ":") && At(j + 1, end, "{")) j++;
        int next;
        if (_r.Words.Contains("end") && !At(j, end, "{"))
        {
            // Lua: function (…) … end
            next = EndWord(j, end);
            Inside(null, null, () => Block(j, next));
            Restore(before);
            type = new Ty { Name = "()", Result = declared };
            if (next < end) next++;
        }
        else
        {
            if (j < end && _t[j].Text is "=>" or "=") j++;
            next = LambdaBody(j, end, before, out type);
        }
        if (declared != null) type = new Ty { Name = "()", Result = declared };
        if (name != null) Set(name, type, true);
        else return Postfix(next, end, ref type, null, true);
        return next;
    }

    /// <summary>The "end" that closes the block opened just before i.</summary>
    private int EndWord(int i, int end)
    {
        var depth = 1;
        for (; i < end; i++)
        {
            if (_t[i].Kind != TokKind.Word || !_t[i].Reserved || i > 0 && _t[i - 1].Text is "." or ":") continue;
            if (_t[i].Text is "function" or "do" or "repeat") depth++;
            else if (_t[i].Is("if")) depth++;
            else if (_t[i].Text is "end" or "until" && --depth == 0) return i;
        }
        return end;
    }

    /// <summary>{ a -> … }, { a in … }, { |a| … }, { it.pay() }, do |a| … end</summary>
    private int BraceLambda(int i, int end, Ty? hint, out Ty? type)
    {
        type = Ty.Outside;
        var word = _t[i].Is("do");
        var close = word ? EndWord(i + 1, end) : Close(i, end);
        if (close < 0) return i + 1;
        var saved = Save();
        var j = i + 1;
        if (At(j, close, "|"))
        {
            var open = ++j;
            while (j < close && !_t[j].Is("|")) j++;
            BindLambda(open, j, hint);
            j++;
        }
        else
        {
            // Names (perhaps typed, perhaps in brackets) up to "->", "in" or "=>".
            var k = j;
            while (k < close && k < j + 60 && !(_t[k].Text is "->" or "=>" or "in" && _t[k].Kind is TokKind.Punct or TokKind.Word) && (_t[k].Kind is TokKind.Word && (!_t[k].Reserved || _t[k].Is("case") || _t[k].Is("_")) || _t[k].Text is "," or ":" or "." or "?" or "<" or ">" or "[" or "(" or "@" || _t[k].Is("]"))) k = _t[k].Match > k ? _t[k].Match + 1 : k + 1;
            // (a: T) -> R in
            if (At(k, close, "->") && !_r.Lambda.Contains("->")) { var q = k + 1; Project.ReadType(this, _t, ref q, close); if (At(q, close, "in")) { BindSwift(j, k, hint); j = q + 1; goto body; } }
            if (k < close && (_t[k].Text is "->" or "=>" && _r.Lambda.Contains(_t[k].Text) || _t[k].Is("in") && !_r.Lambda.Contains("->") && !_r.Lambda.Contains("=>")))
            {
                if (_t[j].Is("case")) j++;
                BindSwift(j, k, hint);
                j = k + 1;
            }
            else foreach (var it in _r.It) Set(it, hint);
        }
    body:
        if (_r.Matches && At(j, close, "case")) _switches.Push((close, hint?.Instance));
        var it_ = _it;
        if (_r.It.Contains("_")) _it = hint; // orders.filter { _.paid }
        _lambda++;
        _last = null;
        Block(j, close);
        _lambda--;
        _it = it_;
        type = new Ty { Name = "()", Result = _last };
        Restore(saved);
        return Math.Min(end, close + 1);

        void BindSwift(int a, int b, Ty? h)
        {
            if (_t[a].Is("(") && _t[a].Match > a && _t[a].Match < b + 1 && _t[a].Match >= b - 1) BindLambda(a + 1, _t[a].Match, h);
            else BindLambda(a, b, h);
        }
    }

    // ---- what follows an operand ------------------------------------------------------------------------------

    /// <summary>
    /// Follows calls, members and indexes. <paramref name="pending"/> holds the symbols the last name could
    /// be; they are reported once it is clear whether (and with how many arguments) they are called.
    /// </summary>
    private int Postfix(int j, int end, ref Ty? type, List<(Symbol Symbol, Ty? Via)>? pending, bool known, int localAt = -1, bool sure = true, string why = "")
    {
        var recv = (Ty?)null;     // the value before the last member name
        var holder = default(Target); // what holds it, for orders.push(order)
        string? method = null;    // the last member name, when it is not the project's
        var line = j > 0 ? _t[j - 1].Line : 0;
        var nameAt = localAt >= 0 ? localAt : j - 1;
        Ty? cascade = null;
        var typeArgs = Array.Empty<Ty?>();
        var chain = localAt < 0 || pending != null ? 1 : 0;

        void Settle(int argc, ref Ty? ty)
        {
            if (pending != null)
            {
                var fits = Fitting(Sized(pending, typeArgs.Length), argc);
                foreach (var (s, _) in fits) Use(s, line, sure, why, nameAt);
                if (_emit && !_quiet && sure && argc < 0 && !_r.Commands && !_r.ExtraArguments && fits.Count == 1 && fits[0].Symbol is { Role: Role.Callable, IsConstructor: false, Parameters: not null } passed && passed.Unit != Unit)
                    _found.Passed.Add(new Passed(Unit, File.Path, line, passed));
                Ty? value = null;
                foreach (var (s, via) in fits) value = Ty.Merge(value, s.Getter ? OnReceiver(s, TypeOf(s, via, typeArgs), recv) : s.Setter ? s.Parameters is [var set, ..] ? set.Declared : null : s.Role == Role.Callable && argc < 0 && !_r.Commands && (_r.Typed != TypePlace.Before || _r.NamesParts) ? new Ty { Name = "()", Result = TypeOf(s, via, typeArgs) } : s.Role == Role.Callable && argc < 0 && !_r.Commands ? OnReceiver(s, TypeOf(s, via, typeArgs), recv)?.Vague : OnReceiver(s, TypeOf(s, via, typeArgs), recv));
                ty = value == null ? null : !sure && !value.Soft ? value with { Soft = true } : value;
                _target = new Target { Symbols = fits.Select(f => f.Symbol).ToList() };
                pending = null;
            }
            else if (method != null)
            {
                ty = Outside(recv, method, null);
                // Avalonia.Controls.Dock.Top: what stands below a name of the library is the library's
                if (_r.NamesParts && ReferenceEquals(ty, Ty.Outside) && recv is { Foreign: true, Static: true, Of.Length: 0 }) ty = Ty.Outside with { Name = method, Foreign = true, Static = true };
                method = null;
            }
        }

        while (j < end)
        {
            var t = _t[j];
            if (t.Hole) { Settle(-1, ref type); return j; }
            if (t.NewLine && _r.LineEnds && !_r.Member.Contains(t.Text) && !(t.Is("{") && false)) break;
            // members
            if (_r.Member.Contains(t.Text) && t.Kind == TokKind.Punct && j + 1 < end && (_t[j + 1].Kind == TokKind.Word || _t[j + 1].Is("<") && t.Is("::") || _t[j + 1].Is("{") && t.Is("::") || _t[j + 1].Is("(") && _r.Typed != TypePlace.None))
            {
                if (t.Is(".") && _r.Commands && !_r.TypeBrackets) break;
                if (_t[j + 1].Is("<")) { j++; continue; } // turbofish
                if (_t[j + 1].Is("(")) { Settle(-1, ref type); if (_r.Typed == TypePlace.Space && At(j + 2, end, "type") && _t[j + 1].Match is > 0 and var said && said + 1 < _t.Length && _t[said + 1].Is("{") && _t[said + 1].Match > 0) _typeSwitches.Push((said + 1, null)); if (_r.Typed == TypePlace.Space && Close(j + 1, end) is > 0 and var ac) { var q = j + 2; type = Project.ReadType(this, _t, ref q, ac); j = ac + 1; pending = null; continue; } j++; continue; }
                Settle(-1, ref type);
                if (t.Is("..")) { cascade ??= type; type = cascade; }
                chain++;
                var name = _t[j + 1].Text;
                line = _t[j + 1].Line;
                nameAt = j + 1;
                j += 2;
                typeArgs = Array.Empty<Ty?>();
                Step(name, ref type);
                continue;
            }
            // Rust macros: name!(…)
            if (t.Is("!") && t.Adjacent && j + 1 < end && _t[j + 1].Kind == TokKind.Open && _t[j + 1].Adjacent && _r.Deref && _r.Functions.Contains("fn"))
            {
                Settle(-1, ref type);
                var c = Close(j + 1, end);
                if (c < 0) return j + 1;
                Block(j + 2, c);
                type = Ty.Outside;
                j = c + 1;
                continue;
            }
            if (t.Kind == TokKind.Punct && t.Text is "!" or "?" or "!!" && t.Adjacent && j + 1 <= end && (_r.Typed != TypePlace.Before || t.Text != "?" || j + 1 < end && _t[j + 1].Text is "[" && _t[j + 1].Adjacent))
            {
                // Not a ternary: x?.y is one operator, so this is x! or Rust's x?
                if (t.Is("?") && !(_r.Deref && _r.Functions.Contains("fn")) && !(j + 1 < end && _t[j + 1].Kind == TokKind.Open && _t[j + 1].Adjacent)) break;
                Settle(-1, ref type);
                if (t.Is("?") && type is { Args.Length: > 0, Of.Length: 0 }) type = type.Element;
                j++;
                continue;
            }
            if (t.Is("!") && _r.Typed == TypePlace.Before && t.Adjacent && !(j + 1 < end && _t[j + 1].Is("="))) { j++; continue; }
            // type arguments
            if (t.Is("<") && _r.GenericOpen == "<" && (t.Adjacent || _r.Typed == TypePlace.Before) && (pending != null || method != null || type != null || chain > 0))
            {
                var c = Project.AngleEnd(_t, j, end);
                if (c > 0 && (c + 1 >= end || _t[c + 1].Text is "(" or ")" or "," or ";" or "." or "{" or "::" or "]" or ">" or "?." or "}" or ":" or "=>" || _t[c + 1].Kind == TokKind.End))
                {
                    typeArgs = TypeArguments(j + 1, c);
                    j = c + 1;
                    if (pending == null && method == null && type is { Name: not null, Args.Length: 0 }) type = type with { Args = typeArgs };
                    continue;
                }
                break;
            }
            if (t.Is("("))
            {
                if (pending is { Count: > 0 } && pending.All(p => p.Symbol.Getter || p.Symbol.Setter)) Settle(-1, ref type); // this.total(), where total is get total()
                var c = Close(j, end);
                if (c < 0) break;
                if (_r.Commands && !t.Adjacent && !_r.TypeBrackets) break;
                Call(j + 1, c, ref type, ref j);
                continue;
            }
            if (t.Is("["))
            {
                var c = Close(j, end);
                if (c < 0 || !t.Adjacent && (_r.Commands || _r.Typed == TypePlace.Space)) break;
                if (_r.GenericOpen == "[" && IsTypes(j, c, type))
                {
                    // Order[Int](…), list[Order]
                    var args = TypeArguments(j + 1, c);
                    if (pending != null || method != null) typeArgs = args;
                    else if (type is { Foreign: true, Static: true, Name: { } maker } && args.Length == 1 && _r.Gives.GetValueOrDefault(maker) == "*") type = args[0]?.Instance; // implicitly[Read[Order]]
                    else if (type != null) type = type with { Args = args, Exact = false };
                    j = c + 1;
                    if (pending != null && !(j < end && (_t[j].Is("(") || _t[j].Is("{") || _r.Member.Contains(_t[j].Text)))) { Settle(-1, ref type); if (type != null && args.Length > 0 && type.Args.Length == 0) type = type with { Args = args }; }
                    continue;
                }
                Settle(-1, ref type);
                var whole = _target.Symbols != null ? _target : localAt >= 0 && chain == 0 && _t[localAt].Kind == TokKind.Word ? new Target { Local = _t[localAt].Text } : default;
                Block(j + 1, c);
                var indexed = Unref(type);
                type = indexed?.Element ?? (indexed == null ? null : Ty.Outside);
                // orders[1...]: a part of it is still orders
                if (Project.Top(_t, j + 1, c).Any(k => _t[k].Kind == TokKind.Punct && (_t[k].Text.StartsWith("..", StringComparison.Ordinal) || _t[k].Is(":") && (_r.Typed == TypePlace.Space || _r.AssignDeclares)))) type = indexed;
                else if (indexed is { Of.Length: > 0 } && indexed.Element == null)
                {
                    var by = FindAny(indexed, "indexer", "subscript", "__getitem__", "[]", "operator[]", "get");
                    if (by.Count == 0 && _r.Include.Count > 0) type = indexed; // C: orders[1], where orders points at the first of them
                    foreach (var (s, via) in by) { type = TypeOf(s, via); if (s.Name != "get") Use(s, t.Line, !indexed.Soft, "indexed"); }
                }
                j = c + 1;
                chain++;
                _target = default;
                if (j < end && (_r.Assign.Contains(_t[j].Text) || _t[j].Text is "||=" or "??=") && (whole.Local != null || whole.Symbols != null)) { _target = whole with { Item = true }; return j; }
                continue;
            }
            if (t.Is("{"))
            {
                var c = Close(j, end);
                if (c < 0) break;
                if (_r.ConstructLiteral && !_r.TrailingBlock)
                {
                    var made = pending?.Where(p => p.Symbol.Role == Role.Type || p.Symbol.Owner is { IsEnum: true }).ToList();
                    if (made is { Count: > 0 } && Literal(j, c))
                    {
                        var of = made.Where(m => m.Symbol.Role == Role.Type).Select(m => m.Symbol).ToArray();
                        foreach (var (s, _) in made) Use(s, line, sure, why, nameAt);
                        type = of.Length > 0 ? new Ty { Of = of, Args = typeArgs, Soft = !sure, Exact = sure && of.Length == 1 } : TypeOf(made[0].Symbol, null);
                        ObjectBody(j + 1, c, null, type);
                        pending = null;
                        j = c + 1;
                        continue;
                    }
                    if (pending == null && method == null && type != null && (type.Name is "[]" or "map" || type.Of.Length > 0 && type.Static || known && type.Name is { Length: > 1 } && char.IsUpper(type.Name[0]) && localAt < 0) && Literal(j, c))
                    {
                        // []Order{{…}, {…}}
                        var elem = type.Name is "[]" or "map" ? type.Element : type;
                        foreach (var (a, b) in Project.SplitCommas(_t, j + 1, c))
                        {
                            var v = a;
                            if (type.Name == "map") { v = Expression(a, b, out _); if (At(v, b, ":")) v++; }
                            if (v < b && _t[v].Is("{") && _t[v].Match > v) { ObjectBody(v + 1, _t[v].Match, null, elem); continue; }
                            if (type.Name is not ("[]" or "map")) { ObjectBody(a, b, null, elem); continue; }
                            var n = Expression(v, b, out _);
                            if (n < b) Block(n, b);
                        }
                        type = type.Instance;
                        j = c + 1;
                        continue;
                    }
                }
                if (_r.TrailingBlock && (pending != null || method != null) && !t.NewLine && !Heads(j)) { Trailing(j, ref type, ref j); continue; }
                break;
            }
            if (t.Kind == TokKind.Word && _r.Cast.Contains(t.Text) && j + 1 < end && !t.NewLine)
            {
                Settle(-1, ref type);
                var k = j + 1;
                if (_t[k].Text is "?" or "!") k++;
                if (k < end && _t[k].Is("const")) { j = k + 1; continue; }
                var to = Project.ReadType(this, _t, ref k, end);
                if (to != null) type = to.Instance;
                _target = default;
                j = Math.Max(k, j + 1);
                continue;
            }
            if (_r.Test.Contains(t.Text) && t.Kind == TokKind.Word && j + 1 < end)
            {
                Settle(-1, ref type);
                if (_r.NamesParts)
                {
                    j = TakePattern(j + 1, end, type?.Instance, out var tested);
                    if (tested is { Of.Length: > 0 } && localAt >= 0 && chain == 0 && !(_vars.TryGetValue(_t[localAt].Text, out var was) && was.Type?.Of.Length > 0 && was.Fixed)) Set(_t[localAt].Text, tested.Vague);
                    type = Ty.Outside;
                    break;
                }
                var k = j + 1;
                if (_t[k].Text is "not" or "!") k++;
                if (_r.Typed == TypePlace.Before && _t[k].Is("var") && k + 1 < end && _t[k + 1].Name)
                {
                    // Name() is var name: it is what was tested.
                    Set(_t[k + 1].Text, type?.Instance, true);
                    j = k + 2;
                    type = Ty.Outside;
                    break;
                }
                if (At(k, end, "{") && Close(k, end) is > 0 and var shape)
                {
                    // order is { Total: > 3, Store.Name: "x" } found
                    Pattern(k + 1, shape, type?.Instance);
                    k = shape + 1;
                    if (k < end && _t[k].Name && !_t[k].NewLine && _t[k].Text is not ("and" or "or" or "when")) { Set(_t[k].Text, type?.Instance, true); k++; }
                    type = Ty.Outside;
                    j = k;
                    break;
                }
                if (k < end && (_t[k].Is("null") || _t[k].Kind != TokKind.Word && !_t[k].Is("[") && !_t[k].Is("\\"))) { j = k; type = Ty.Outside; break; }
                var to = Project.ReadType(this, _t, ref k, end)?.Instance;
                if (to is { Of.Length: > 0 })
                {
                    if (_emit) _tested.Add(to);
                    if (localAt >= 0 && chain == 0 && !(_vars.TryGetValue(_t[localAt].Text, out var had) && had.Type?.Of.Length > 0 && had.Fixed && _r.Typed == TypePlace.Before)) Set(_t[localAt].Text, to.Vague);
                }
                if (_r.Typed == TypePlace.Before && At(k, end, "{") && !_t[k].NewLine && Close(k, end) is > 0 and var parts && (_t[parts - 1].Is("}") || parts == k + 1 || parts > k + 2 && Enumerable.Range(k + 1, parts - k - 1).Any(x => _t[x].Is(":")) && !Enumerable.Range(k + 1, parts - k - 1).Any(x => _t[x].Is(";")))) { Pattern(k + 1, parts, to); k = parts + 1; }
                if (k < end && _t[k].Name && _r.Typed == TypePlace.Before && !_t[k].NewLine && !HardOps.Contains(_t[k].Text) && _t[k].Text is not ("and" or "or" or "when")) { Set(_t[k].Text, to, true); k++; }
                type = Ty.Outside;
                j = Math.Max(k, j + 1);
                break;
            }
            if (_r.NamesParts && t.Is("switch") && At(j + 1, end, "{") && Close(j + 1, end) is > 0 and var arms)
            {
                Settle(-1, ref type);
                type = SwitchArms(j + 1, arms, type?.Instance);
                _target = default;
                j = arms + 1;
                continue;
            }
            if (t.Is("with") && t.Kind == TokKind.Word && _r.Typed == TypePlace.Before && At(j + 1, end, "{") && Close(j + 1, end) is > 0 and var changed)
            {
                // order with { Total = 1 }
                Settle(-1, ref type);
                ObjectBody(j + 2, changed, null, type?.Of.Length > 0 ? type : null);
                type = type?.Instance;
                j = changed + 1;
                continue;
            }
            if (t.Is("as") && t.Kind == TokKind.Word && j + 1 < end && _t[j + 1].Name && !_r.In.Contains("as"))
            {
                // with open(x) as f, except OrderError as e
                Settle(-1, ref type);
                Set(_t[j + 1].Text, type?.Instance);
                return j + 2;
            }
            if (_r.Commands && (pending != null && pending.Any(p => p.Symbol.Role == Role.Callable) || method != null) && BareArguments(j - 1, end))
            {
                var stop = j;
                while (stop < end && !(stop > j && _t[stop].NewLine && !_t[stop - 1].Is(",")) && _t[stop].Kind != TokKind.End && !_t[stop].Is("do") && !(_t[stop].Kind == TokKind.Punct && _t[stop].Text is "|" or "||" or "&&" or "&" or "|>") && _t[stop].Kind != TokKind.Close && !(_t[stop].Reserved && _t[stop].Text is "if" or "unless" or "and" or "or" or "then" or "while")) stop = _t[stop].Match > stop ? _t[stop].Match + 1 : stop + 1;
                CommandCall(j, stop, ref type, ref j);
                continue;
            }
            break;
        }
        var kept = pending != null;
        Settle(-1, ref type);
        if (cascade != null) type = cascade; // Order()..pay() is the order
        if (!kept && chain > 0 && _target.Symbols == null) _target = default;
        return j;

        // ---- helpers with access to the state above

        void Step(string name, ref Ty? ty)
        {
            recv = ty;
            holder = _target.Symbols != null ? _target : localAt >= 0 && chain == 1 && _t[localAt].Kind == TokKind.Word ? new Target { Local = _t[localAt].Text } : default;
            method = null;
            pending = null;
            _target = default;
            if (ty != null && _r.Prototype.Contains(name) && ty.Of.Length > 0) { ty = ty.Instance; return; }
            if (name == "required" && Project.HasAngular && ty is { Of.Length: 0, Name: { } maker } && maker[(maker.LastIndexOf('.') + 1)..] is "input" or "model" or "viewChild" or "contentChild") return; // input.required<Order>()
            if (ty != null && _r.Family == "javascript" && Project.HasVue)
            {
                // total.value of a ref; where Vue unwraps refs by itself (templates, stores), total alone.
                if (IsRef(ty)) { ty = ty.Args[0]?.Instance; recv = ty; if (name == "value") { if (_emit) File.Settled[nameAt] = true; return; } }
                else if (name == "value" && ty is { Of.Length: > 0, Static: false } && Find(ty, name).Count == 0) return;
            }
            if (name == "await" && ty is { Args.Length: > 0, Of.Length: 0 }) { ty = ty.Element; return; }
            if (_r.ConstructMethods.Contains(name) && ty is { Of.Length: > 0 } && (Find(ty, name).Count == 0 || _r.Commands || _r.Labels))
            {
                // Order.new(…), [Order]::new(…), Order$new()
                construct = ty.Instance;
                if (_emit && !ty.Soft) File.Settled[nameAt] = true; // Construct links the constructor itself
                ty = ty.Instance;
                if (!(j < end && _t[j].Is("(") && Close(j, end) > 0)) { Construct(construct.Of.ToList(), new List<Argument>(), line, emitType: false); construct = null; }
                return;
            }
            if (ty is { Of.Length: 0, Name: { } parameter, Module: null, Namespace: null } && IsTypeParameter(parameter) && BoundOf(parameter) is { } bound) ty = bound with { Static = ty.Static, Args = Array.Empty<Ty?>() };
            if (ty == null)
            {
                if (known && localAt < 0) { method = name; return; }
                pending = Guess(name, line, At(j, end, "(") ? CountArguments(j) : -1);
                if (pending == null) method = name;
                if (pending != null) { sure = false; why = "the project's only member with this name"; if (pending.Count > 1) why = $"one of {pending.Count} members with this name"; }
                return;
            }
            if (ty.PartCalled(name) is >= 0 and var part)
            {
                if (_emit) File.Settled[nameAt] = true;
                ty = ty.Args[part]?.Instance;
                return;
            }
            if (ty.InProject)
            {
                var hits = Find(ty, name);
                if (hits.Count > 0)
                {
                    pending = hits;
                    sure = !ty.Soft;
                    why = ty.Soft ? "worked out from callers" : ty.Module != null || ty.Namespace != null ? "named in full" : "member of the value's type";
                    return;
                }
                if (ty.Module != null || ty.Namespace != null)
                {
                    var found = Project.InModule(ty, name, File);
                    ty = found?.Value ?? Ty.Outside;
                    return;
                }
            }
            // Extension methods, by the type they extend.
            var ext = Project.Extensions(File, name, ty);
            if (ext != null) { pending = ext.Value.List; sure = ext.Value.Sure && !ty.Soft; why = "extension of the value's type"; return; }
            // Box<Order>, unique_ptr<Order>: the wrapped value's members.
            if (_r.Deref && ty.Element is { Of.Length: > 0 } inner && Find(inner, name) is { Count: > 0 } through)
            {
                pending = through;
                sure = !inner.Soft;
                why = "member of the value it wraps";
                return;
            }
            // A subclass of an outside collection, or an outside type.
            method = name;
            Missing(ty, name, line);
            if (_emit && _r.NamesParts && ty is { Of: [{ OutsideBase: true }], Soft: false }) File.Settled[nameAt] = true; // ex.Message of an exception of the project
            if (_emit && ty.Of.Length == 0 && ty.Name != null && !IsTypeParameter(ty.Name) && !((_r.SeesThrough || !CommonNames.OfCollections(name)) && ty.Args.Any(x => x is { Of.Length: > 0 } && Find(x, name).Count > 0)) && (ty.Foreign || Project.IsOutside(File, ty.Name)) && !_tested.Any(x => Find(x, name).Count > 0)) File.Settled[nameAt] = true;
        }

        void Call(int a, int c, ref Ty? ty, ref int at)
        {
            var made = construct;
            construct = null;
            if (_r.Labels && pending is { Count: > 0 } && Labelled(pending, a, c, At(c + 1, end, "{")) is var named && named.Count < pending.Count)
            {
                if (sure && named.Count == 0 && pending.All(p => p.Symbol.Role == Role.Callable)) Check(pending.Select(p => p.Symbol), Shape(a, c, recv is { Static: true }) with { Types = null }, line);
                pending = named.Count > 0 ? named : null;
                if (pending == null) method = _t[nameAt].Text;
            }
            var hintFor = pending != null ? null : method != null && recv != null ? (CommonNames.GivesItself(method) && recv.Of.Length > 0 ? recv.Instance : recv.Each) : null;
            _folds = _r.NamesParts && method == "Aggregate";
            _both = method != null && (method.Contains("ort", StringComparison.Ordinal) || method is "reduce" or "max" or "min" or "fold");
            var shape = Shape(a, c, recv is { Static: true });
var called = sure && made == null && pending is { Count: > 0 } && pending.All(p => p.Symbol.Role == Role.Callable && !p.Symbol.IsConstructor) ? pending : null;
            if (method == "pipe" && pending == null && Held(recv) is { } flowing && _r.Family == "javascript" && Project.HasRx) { ty = Flow(a, c, flowing); method = null; chain++; at = c + 1; typeArgs = Array.Empty<Ty?>(); _target = default; return; }
            if (method is "asObservable" or "asReadonly" && a == c && recv is { Of.Length: 0, Args.Length: > 0 }) { ty = method == "asReadonly" ? recv : Ty.Named("Observable", recv.Args); method = null; chain++; at = c + 1; _target = default; return; }
            if (method == "subscribe") _next = Held(recv);
            var args = Arguments(a, c, pending ?? (_r.Labels && (made ?? (ty is { Static: true, Of.Length: > 0 } ? ty : null)) is { } maker ? maker.Of.Select(s => (s, (Ty?)null)).ToList() : null), hintFor);
            _both = false;
            if (_emit && method != null && pending == null && made == null && File.Settled[nameAt] && !_r.Labels) foreach (var x in args) if (x.At >= 0) File.Settled[x.At] = true; // the names of a library's parameters
            shape = With(shape, args);
            var elsewhere = false;
            if (called != null)
            {
                // require(x) in a class with a require of its own, bytes.copyInto(…) for an extension: the library may have one that fits.
                elsewhere = recv == null && _r.BuiltIns.Contains(called[0].Symbol.Name) || recv is null or { Of.Length: 0 } && called.Any(p => p.Symbol.ExtensionOf != null || Dotted(p.Symbol));
                Check(called.Select(p => p.Symbol), elsewhere ? shape with { Types = null } : shape, line, called[0].Via);
            }
            if (made != null) { Construct(made.Of.ToList(), args, line, emitType: false, shape); ty = made; }
            else if (pending != null)
            {
                var fits = Fitting(Sized(pending, typeArgs.Length), args.Count);
                var types = fits.Where(f => f.Symbol.Role == Role.Type).ToList();
                if (types.Count > 0 && types.Count == fits.Count)
                {
                    foreach (var (s, _) in fits) Use(s, line, sure, why, nameAt);
                    Construct(types.Select(x => x.Symbol).ToList(), args, line, emitType: false, sure && (_r.New.Count == 0 || _r.ConstructCall) ? shape : null);
                    ty = new Ty { Exact = sure && types.Count == 1, Of = types.Select(x => x.Symbol).ToArray(), Args = typeArgs.Length > 0 ? typeArgs : Infer(types[0].Symbol, args), Soft = !sure };
                }
                else
                {
                    Ty? value = null;
                    foreach (var (s, via) in fits)
                    {
                        Use(s, line, sure, why, nameAt);
                        if (s.Role == Role.Callable) Learn(s, args, via);
                        var own = typeArgs.Length > 0 ? typeArgs : s.TypeParameters != null ? InferOwn(s, args) : typeArgs;
                        var result = s.Role == Role.Callable ? OnReceiver(s, TypeOf(s, via, own), recv) : s.Role == Role.Type ? Ty.Is(s) : s.Parameters != null && s.Owner is { IsEnum: true } ? TypeOf(s, via) : TypeOf(s, via) is { } held ? held is { Of.Length: 0, Args.Length: > 0, Name: { } signal } && SignalTypes.Contains(signal) ? held.Args[0]?.Instance : held.Result ?? (held.Of.Length > 0 && _r.Member.Contains("->") ? null : held.Name != null && FunctionTypes.Contains(held.Name) ? held.Args.LastOrDefault() : null) : null;
                        value = Ty.Merge(value, result);
                    }
                    ty = value == null ? (fits.Any(f => f.Symbol.Declared != null) ? Ty.Outside : null) : !sure && !value.Soft ? value with { Soft = true } : value;
                    if (ty is { Static: true } && fits.Any(f => f.Symbol.Role == Role.Callable && f.Symbol.Declared != null)) ty = ty.Instance;
                    if (elsewhere || !sure) ty = ty?.Vague;
                }
                pending = null;
            }
            else if (method is "OfType" or "Cast" && typeArgs.Length == 1) { ty = Ty.Named("[]", typeArgs[0]?.Instance); method = null; }
            else if (method != null && typeArgs.Any(a => a is { Useful: true }))
            {
                // std::make_unique<Order>(1), provider.GetRequiredService<Order>()
                ty = Ty.Named(method, typeArgs);
                if (_r.Deref && method.StartsWith("make_", StringComparison.Ordinal) && typeArgs[0] is { Of.Length: > 0 } made1) Construct(made1.Of.ToList(), args, line, emitType: false);
                method = null;
            }
            else if (method != null)
            {
                if (Adds.Contains(method) && args.Count > 0 && (holder.Local != null || holder.Symbols != null) && recv is null or { Of.Length: 0, Module: null, Namespace: null })
                    Teach(holder with { Item = true }, args[^1].Type);
                ty = Outside(recv, method, args);
                method = null;
            }
            else if (ty is { Result: not null }) ty = ty.Result;
            else if (_r.NamesParts && ty is { Of.Length: 0, Name: "Func", Args.Length: > 0 }) ty = ty.Args[^1]?.Instance;
            else if (ty is { Of.Length: 0, Module: null, Name: { } angular } && _r.Family == "javascript" && (Project.HasAngular || Project.HasRx) && AngularGives(angular[(angular.LastIndexOf('.') + 1)..], args, typeArgs.Length > 0 ? typeArgs : ty.Args) is { } held1) ty = held1;
            else if (ty is { Of.Length: 0, Module: null, Name: { } vue } && _r.Family == "javascript" && Project.HasVue && VueGives(vue[(vue.LastIndexOf('.') + 1)..], args, typeArgs.Length > 0 ? typeArgs : ty.Args) is { } reactive) ty = reactive;
            else if (ty is { Static: true, Of.Length: > 0 }) { Construct(ty.Of.ToList(), args, line, emitType: false, ty.Soft ? null : shape); ty = ty.Instance; }
            else if (ty is { Foreign: true, Static: true, Name: { } called1 } && Project.Given(File, null, called1) is { } given) ty = given;
            else if (ty is { Foreign: true, Static: true, Args.Length: 0 } && typeArgs.Length == 0 && _r.ConstructCall && char.IsUpper(ty.Name![0]) && args.All(x => x.Type is not { Useful: true })) ty = ty.Instance; // Path("a")
            else if (ty is { Name: not null } && (typeArgs.Length > 0 || ty.Args.Length > 0))
            {
                // List<Order>(), std::make_unique<Order>(1)
                if (typeArgs.Length > 0) ty = ty with { Args = typeArgs };
                if (ty.Args.Length == 1 && ty.Args[0] is { Of.Length: > 0 } inner && _r.Deref && ty.Name!.StartsWith("make_", StringComparison.Ordinal)) Construct(inner.Of.ToList(), args, line, emitType: false);
            }
            else ty = ty == null && localAt >= 0 && chain == 0 ? null : Ty.Outside;
            typeArgs = Array.Empty<Ty?>();
            _target = default;
            chain++;
            at = c + 1;
        }

        // Pay $order -Total 3
        void CommandCall(int a, int c, ref Ty? ty, ref int at)
        {
            var args = new List<Argument>();
            var k = a;
            while (k < c)
            {
                string? name = null;
                if (_t[k].Kind == TokKind.Punct && _t[k].Text.StartsWith('-') && _t[k].Text.Length > 1) { name = _t[k].Text[1..]; k++; if (k >= c || _t[k].Kind == TokKind.Punct) continue; }
                if (_t[k].Kind == TokKind.Word && !_t[k].Var) { k++; args.Add(new Argument(name, Ty.Outside)); continue; }
                var next = Primary(k, c, out var one, null);
                args.Add(new Argument(name, one));
                k = Math.Max(next, k + 1);
            }
            Ty? value = null;
            if (pending != null)
                foreach (var (s, via) in pending) { Use(s, line, sure, why, nameAt); Learn(s, args, via); value = Ty.Merge(value, TypeOf(s, via)); }
            pending = null;
            method = null;
            ty = value ?? Ty.Outside;
            at = c;
        }

        void Trailing(int a, ref Ty? ty, ref int at)
        {
            if (_r.Labels && pending is { Count: > 0 } && Labelled(pending, a, a, true) is var named && named.Count < pending.Count)
            {
                pending = named.Count > 0 ? named : null;
                if (pending == null) method = _t[nameAt].Text;
            }
            var hintFor = method != null && recv != null ? (CommonNames.GivesItself(method) && recv.Of.Length > 0 ? recv.Instance : recv.Each) : null;
            if (pending is { Count: > 0 } && pending[0].Symbol.Parameters is { Count: > 0 } ps && (ps[^1].Declared is { Of: [{ AliasOf: { } meaning }] } ? meaning : ps[^1].Declared) is { Name: "()" } block)
                hintFor = Project.Substitute(block.Args.FirstOrDefault(), pending[0].Symbol.Owner, pending[0].Via);
            _both = false;
            var next = BraceLambda(a, end, hintFor, out var fn);
            if (method != null) { ty = Outside(recv, method, new List<Argument> { new(null, fn) }); method = null; }
            else if (pending != null) Settle(-1, ref ty);
            if (ty is { Name: "()", Result: not null } && ty.Args.Length == 0) ty = ty.Result;
            at = Math.Max(next, a + 1);
        }

        bool IsTypes(int open, int close, Ty? ty)
        {
            if (close == open + 1) return false;
            if (pending != null && pending.Any(p => p.Symbol.Role == Role.Type)) return true;
            if (pending == null && method == null && known && ty is { Of.Length: 0, Args.Length: 0, Name: { Length: > 1 } n } && (char.IsUpper(n[0]) || n is "list" or "dict" or "tuple" or "set" or "type" or "frozenset" || _r.Gives.GetValueOrDefault(n) == "*")) return Enumerable.Range(open + 1, close - open - 1).All(k => _t[k].Kind is TokKind.Word or TokKind.String or TokKind.Open or TokKind.Close || _t[k].Text is "," or "." or "|" or "*" or "=>" or "...");
            return pending != null && pending.All(p => p.Symbol.Role == Role.Callable) && close + 1 < end && _t[close + 1].Is("(");
        }
    }

    /// <summary>{ Total: > 3, Store.Name: { } name }: names before the colon are members of the value.</summary>
    private void Pattern(int i, int close, Ty? of)
    {
        foreach (var (a, b) in Project.SplitCommas(_t, i, close))
        {
            var k = a;
            var at = of;
            while (k + 1 < b && _t[k].Kind == TokKind.Word && _t[k + 1].Text is ":" or ".")
            {
                var hits = at is { Of.Length: > 0 } ? Find(at, _t[k].Text) : new List<(Symbol Symbol, Ty? Via)>();
                foreach (var (s, _) in hits) Use(s, _t[k].Line, !at!.Soft, "matched on a value of its type", k);
                var part = at?.PartCalled(_t[k].Text) ?? -1;
                if (_emit && hits.Count == 0 && (part >= 0 || IsOutside(at))) File.Settled[k] = true;
                at = hits.Count > 0 ? TypeOf(hits[0].Symbol, hits[0].Via)?.Instance : part >= 0 ? at!.Args[part]?.Instance : null;
                k += 2;
                if (_t[k - 1].Is(":")) break;
            }
            if (!_r.NamesParts && At(k, b, "{") && Close(k, b) is > 0 and var inner)
            {
                Pattern(k + 1, inner, at);
                if (inner + 1 < b && _t[inner + 1].Name) Set(_t[inner + 1].Text, at, true);
                continue;
            }
            if (_r.NamesParts && k > a) { k = TakePattern(k, b, at); if (k < b) Block(k, b); continue; }
            if (k + 1 < b && _r.Declare.Contains(_t[k].Text) && _t[k + 1].Name) { Set(_t[k + 1].Text, at); continue; }
            Block(k, b);
        }
    }

    /// <summary>Nothing it has is the project's.</summary>
    private bool IsOutside(Ty? type) => type is { Of.Length: 0, Module: null, Namespace: null, Name: { } name } && !IsTypeParameter(name) && (type.Foreign || Project.IsOutside(File, name));

    private Ty? construct;

    /// <summary>Go: switch x := value.(type) gives x the type of each case.</summary>
    private readonly Stack<(int Open, string? Name)> _typeSwitches = new();

    /// <summary>Order { … } makes an Order; if x == y { … } does not.</summary>
    private bool Literal(int open, int close)
    {
        if (close == open + 1) return !Heads(open);
        var k = open + 1;
        if (_t[k].Is("..") || _t[k].Kind == TokKind.Word && k + 1 < close + 1 && (_t[k + 1].Text is ":" or "," || k + 1 == close)) return !Heads(open) || _t[k + 1].Is(":");
        if (_r.Typed == TypePlace.Space || _r.Typed == TypePlace.Before) return !Heads(open);
        return false;
    }

    /// <summary>Is the '{' at this place the body of an if, for or switch on the same line?</summary>
    private bool Heads(int open)
    {
        for (var k = open - 1; k >= 0 && _t[k].Line == _t[open].Line; k--)
        {
            if (_t[k].Kind == TokKind.Close && _t[k].Match >= 0) { k = _t[k].Match; continue; }
            if (_t[k].Kind == TokKind.Open || _t[k].Kind == TokKind.End) return false;
            if (_t[k].Kind == TokKind.Word && _t[k].Text is "if" or "for" or "while" or "switch" or "match" or "guard" or "when" && !_r.Member.Contains(k > 0 ? _t[k - 1].Text : "")) return true;
        }
        return false;
    }

    private Ty?[] TypeArguments(int i, int end)
    {
        var list = new List<Ty?>();
        foreach (var (a, b) in Project.SplitCommas(_t, i, end)) { var k = a; list.Add(Project.ReadType(this, _t, ref k, b, true)?.Instance); }
        return list.ToArray();
    }

    // ---- calls ---------------------------------------------------------------------------------------------------

    private readonly record struct Argument(string? Name, Ty? Type, int At = -1);

    /// <summary>How the call from token a up to its closing bracket c is written.</summary>
    private CallShape Shape(int a, int c, bool onType)
    {
        var names = new List<string?>();
        var literals = new List<Ty?>();
        // ~Order() is declared, not called. pay(1)(2): the parameters of both are listed together.
        var open = HasFor(a, c) > 0 || a > 2 && _t[a - 3].Is("~") || a > 1 && _t[a - 2].Is(".") || _r.GenericOpen == "[" && c + 1 < _t.Length && _t[c + 1].Is("(");
        var bars = false;
        foreach (var (from, to) in Project.SplitCommas(_t, a, c))
        {
            if (from >= to) continue;
            // |a, b| a + b is one argument.
            if (_r.Lambda.Contains("pipes"))
            {
                var within = bars;
                for (var k = from; k < to; k = _t[k].Match > k ? _t[k].Match + 1 : k + 1)
                    if (_t[k].Is("|") && (bars || k == from || _t[k - 1].Is("move"))) bars = !bars;
                if (within) continue;
            }
            // pay(*args), pay(...all), pay(all...), pay(all: _*)
            if (_t[from].Text is "**" or "..." || _t[from].Is("*") && _r.Typed != TypePlace.Before && !_r.Deref || _t[to - 1].Text is "..." or "*") open = true;
            var named = from + 1 < to && _t[from].Kind == TokKind.Word && !_t[from].Var && !_r.Functions.Contains(_t[from].Text)
                && (_t[from + 1].Is(":") && (_r.Labels || _r.Typed == TypePlace.Before) || _t[from + 1].Is("=") && _r.NamedByEquals);
            names.Add(named ? _t[from].Text : null);
            literals.Add(_r.ChecksTypes ? Written(named ? from + 2 : from, to) : null);
        }
        return new CallShape(names, open, _r.TrailingBlock && c + 1 < _t.Length && (_t[c + 1].Is("{") || _t[c + 1].Is("do")), onType) { Types = literals };
    }

    /// <summary>fun Order.pay(): this is an order, whatever class the function stands in.</summary>
    private bool Dotted(Symbol s) => _r.Receiver.Contains("dot") && s.NameAt > 0 && s.Code.T[s.NameAt - 1].Is(".");

    /// <summary>A string, and not b"bytes", "bytes"u8 or a template.</summary>
    private static bool IsText(string s)
    {
        var letters = 0;
        while (letters < s.Length && char.IsLetter(s[letters])) letters++;
        return letters < s.Length && s[..letters].All(c => c is 'f' or 'F' or 'r' or 'R' or 'u' or 'U' or 's') && !s.EndsWith("8", StringComparison.Ordinal);
    }

    /// <summary>What an argument is by the way it is written: 1, "a", total == 3. Null for all others.</summary>
    private Ty? Written(int a, int b)
    {
        if (a >= b) return null;
        if (_t[a].Text is "-" or "+" && b == a + 2) a++;
        var t = _t[a];
        if (b == a + 1)
            return t.Kind switch
            {
                TokKind.Number => t.Text.Contains('.') && t.Text.All(c => char.IsAsciiDigit(c) || c is '.' or '_') ? TypeRules.Real : t.Text.All(c => char.IsAsciiDigit(c) || c == '_') ? TypeRules.Whole : TypeRules.Number,
                TokKind.String => _r.Chars.Count > 0 && t.Text.StartsWith('\'') ? TypeRules.Letter : IsText(t.Text) ? TypeRules.Text : null,
                TokKind.Word when t.Text is "true" or "false" or "True" or "False" => TypeRules.Bool,
                _ => null,
            };
        // total == 3 is a bool, unless something decides between two values around it.
        var compares = t.Is("!") && _r.Closed.Count > 0;
        for (var i = a; i < b; i = _t[i].Match > i ? _t[i].Match + 1 : i + 1)
        {
            if (_t[i].Kind != TokKind.Punct) { if (_t[i].Reserved && _t[i].Text is "if" or "else" or "match" or "switch" or "and" or "or" or "as" or "with" or "in" or "await" or "throw") return null; continue; }
            if (_t[i].Text is "==" or "!=" or "===" or "!==" or "<=" or ">=") compares = true;
            else if (i > a && t.Is("!") && !_r.Member.Contains(_t[i].Text) && _t[i].Text is not ("&&" or "||" or "!" or "==" or "!=" or "<" or ">") || _t[i].Text is "?" or "??" or "?:" or ":" or "=" or "=>" or "->" or "|>" or "<<" || _t[i].Text is "&&" or "||" && (_r.Narrows || _r.Closed.Count == 0)) return null;
        }
        return compares && _t[a].Kind != TokKind.Open ? TypeRules.Bool : null;
    }

    /// <summary>The call with what is known of its arguments' types.</summary>
    private CallShape With(CallShape shape, List<Argument> args)
    {
        if (!_emit || _quiet || !_r.ChecksTypes || shape.Open || args.Count != shape.Names.Count) return shape with { Types = null };
        return shape with { Types = shape.Types!.Select((t, i) => t ?? (args[i].Type is { Exact: true, Soft: false, Static: false } type ? type : null)).ToList() };
    }

    private void Check(IEnumerable<Symbol> called, CallShape shape, int line, Ty? via = null)
    {
        if (!_emit || _quiet) return;
        var to = called.ToList();
        if (to.Count == 0 || to.Any(s => s.Parameters == null)) return;
        shape = shape with { Via = via };
        var call = new Call(Unit, File.Path, line, to, shape);
        if (shape.Types != null) _found.Calls.Add(call);
        if (to.All(s => !shape.Fits(s))) _found.Misfits.Add(call);
    }

    /// <summary>The type and everything it builds on are the project's, so a member not found in it does not exist.</summary>
    private static bool Closed(Symbol s, int depth = 0)
        => depth < 12 && s.Role == Role.Type && !s.OutsideBase && s.AliasOf == null && s.Bases.All(b => b.Of.Length > 0 && b.Of.All(o => o == s || Closed(o, depth + 1)));

    private void Missing(Ty on, string name, int line)
    {
        if (!_emit || _quiet || on.Soft || on.Of.Length == 0 || !on.Of.All(o => Closed(o))) return;
        _found.Absent.Add(new Absent(Unit, File.Path, line, name, on.Of));
    }

    private List<(Symbol Symbol, Ty? Via)> Sized(List<(Symbol Symbol, Ty? Via)> list, int typeArguments)
    {
        if (list.Count == 0 || list[0].Symbol.Role != Role.Type) return list;
        var found = list.Select(x => x.Symbol).ToList();
        var exact = Project.ByArity(found, typeArguments);
        return ReferenceEquals(exact, found) || exact.Count == 0 ? list : exact.Select(s => (s, (Ty?)null)).ToList();
    }

    private int CountArguments(int open)
    {
        var c = _t[open].Match;
        return c < 0 ? -1 : c == open + 1 ? 0 : Project.SplitCommas(_t, open + 1, c).Count;
    }

    private List<Argument> Arguments(int i, int end, List<(Symbol Symbol, Ty? Via)>? callee, Ty? hint)
    {
        var both = _both;
        // orders.Aggregate(seed, (sum, o) => …): what came of it so far, and one of them.
        var each = _folds ? hint : null;
        _folds = false;
        if (each != null) hint = new Ty { Name = "()", Args = [each, each], Result = Ty.Outside };
        var list = new List<Argument>();
        if (_r.Tables && i < end && Queries.Contains(_t[i].Text)) { SqlBlock(i, end); return list; }
        if (HasFor(i, end) is > 0 and var loop) { list.Add(new Argument(null, Ty.Named("[]", Comprehension(i, end, loop)))); return list; }
        var n = 0;
        foreach (var (a0, b) in Project.SplitCommas(_t, i, end))
        {
            var a = a0;
            if (a >= b) continue;
            string? name = null;
            var named = a;
            if (a + 2 <= b - 1 + 1 && a + 1 < b && _t[a].Kind == TokKind.Word && (_t[a + 1].Is(":") && !_r.Self.Contains(_t[a].Text) || _t[a + 1].Is("=") && (_r.Typed != TypePlace.Before || !_vars.ContainsKey(_t[a].Text)) && !_r.Declare.Contains("let") | _r.Functions.Contains("fun")))
            { name = _t[a].Text; if (!_r.Labels && !(_r.Matches && _t[a + 1].Is(":"))) NamedArgument(callee, name, a); a += 2; }
            if (_r.LeadingDot && _t[a].Is("\\") && At(a + 1, b, ".") && a + 2 < b && _t[a + 2].Kind == TokKind.Word)
            {
                // orders.map(\.total)
                var on = hint ?? Declared(callee, name, n) switch { { Name: "()" } f => f.Args.FirstOrDefault()?.Instance, _ => null };
                var part = on;
                var known = on != null;
                var k = Postfix(a + 1, b, ref part, null, known);
                if (k < b) Block(k, b);
                list.Add(new Argument(name, new Ty { Name = "()", Result = part }));
                n++;
                continue;
            }
            // out var order, out Order order, &order, *args
            var given = false;
            while (a < b && _t[a].Kind == TokKind.Word && _t[a].Text is "out" or "ref" or "in" && _t[a].Reserved) { given = true; a++; }
            var type = (Ty?)null;
            var declared = Declared(callee, name, n);
            if (given && declared == null && hint is { Of.Length: 0, Args.Length: 2 }) hint = hint.Args[1]; // prices.TryGetValue(order, out var price)
            if (given && a + 1 < b && _t[a].Kind == TokKind.Word && _t[a + 1].Name)
            {
                if (_r.Declare.Contains(_t[a].Text)) Set(_t[a + 1].Text, declared ?? hint);
                else { var k = a; var ty = Project.ReadType(this, _t, ref k, a + 1); Set(_t[a + 1].Text, ty, true); }
                list.Add(new Argument(name, declared));
                n++;
                continue;
            }
            var shorthand = _t[a].Is(".") && _r.Lambda.Contains("braces"); // Swift: pay(with: .card)
            if (declared is { Of: [{ AliasOf: { Name: "()" } meaning }] }) declared = meaning;
            var wants = shorthand ? declared : declared != null && (declared.Name == "()" || declared.Name != null && FunctionTypes.Contains(declared.Name)) ? (declared.Args.Length > 1 && declared.Name == "()" ? declared : declared.Args.FirstOrDefault()) : hint;
            _both = both;
            var outer = _it;
            if (wants != null) _it = wants;
            if (_r.NamesParts && declared != null) wants = GivenTo(declared);
            if (_r.LeadingDot || Wants(a, b)) _want = (declared ?? (_r.NamesParts ? hint : null))?.Instance;
            var next = Expression(a, b, out type, wants);
            _want = null;
            if (next < b) { Block(next, b); type = type?.Vague; }
            if (_it != outer && type is { Name: not "()" } && _r.It.Contains("_") && _t[a].Is("_")) type = new Ty { Name = "()", Result = type };
            _it = outer;
            list.Add(new Argument(name, type, name != null ? named : -1));
            n++;
            if (each != null && n == 1) hint = new Ty { Name = "()", Args = [type?.Instance, each], Result = Ty.Outside };
            // Assert.All(orders, o => …), Array.Find(orders, o => …): o is one of them.
            if (callee == null && hint == null && _r.NamesParts && type is { Of.Length: 0, Result: null, Static: false, Name: not "()" } && type.Each is { } one) hint = one;
        }
        _both = false;
        return list;
    }

    /// <summary>pay(total: 1), new Order(total: 1): the name belongs to what is called. A constructor's can be a property of the type as well.</summary>
    private void NamedArgument(List<(Symbol Symbol, Ty? Via)>? callee, string name, int at)
    {
        if (!_emit || callee == null) return;
        foreach (var (s, _) in callee)
        {
            var makers = s.Role == Role.Type ? s.Members?.Values.SelectMany(m => m).Where(m => m.IsConstructor) : null;
            var takes = (makers ?? Array.Empty<Symbol>()).Append(s).Where(m => m.Parameters != null)
                .SelectMany(m => m.Parameters!.Where(p => p.Name != null && _r.Comparer.Equals(p.Name.TrimStart('$'), name)).Select(p => p.NameAt >= 0 ? m.Code.T[p.NameAt].Line : -1)).ToList();
            if (takes.Count > 0) File.Settled[at] = true;
            // The property itself, unless the constructor has a parameter of its own with that name.
            if (s.Role == Role.Type && s.Members != null && s.Members.TryGetValue(name, out var set))
                foreach (var h in set.Where(x => x.Role == Role.Value && (takes.Count == 0 && x.Declared != null && s.Parameters == null && !s.Members.Values.Any(m => m[0].IsConstructor) || takes.Contains(x.Line))))
                    Use(h, _t[at].Line, true, "set in a new value of its type", at);
        }
    }

    private static Ty? Declared(List<(Symbol Symbol, Ty? Via)>? callee, string? name, int n)
    {
        if (callee == null) return null;
        foreach (var (s, via) in callee)
        {
            var ps = s.Parameters;
            if (s.Role == Role.Type && s.Code.Rules.Labels)
            {
                // The init with that label, or the property it sets.
                var makers = s.Members?.Values.SelectMany(m => m).Where(m => m.IsConstructor && m.Parameters != null).ToList();
                ps = makers?.FirstOrDefault(m => name != null ? m.Parameters!.Any(x => x.Label == name) : n < m.Parameters!.Count && m.Parameters[n].Label == null)?.Parameters;
                if (ps == null && name != null && s.Members != null && s.Members.TryGetValue(name, out var set) && set[0] is { Role: Role.Value, Declared: { } holds }) return Project.Substitute(holds, s, via);
            }
            else if (s.Role == Role.Type && ps == null) ps = s.Members?.Values.SelectMany(m => m).FirstOrDefault(m => m.IsConstructor)?.Parameters;
            if (ps == null) continue;
            var shift = s.ExtensionOf != null && s.Code.Rules.Receiver.Contains("this") ? 1 : 0;
            var p = s.Code.Rules.Labels ? ByLabel(ps, name, n) : name != null ? ps.FirstOrDefault(x => x.Name == name) : n + shift < ps.Count ? ps[n + shift] : ps.LastOrDefault(x => x.Rest);
            if (p?.Declared != null) return Project.Substitute(p.Declared, s.Owner, via);
        }
        return null;
    }

    private static Parameter? ByLabel(List<Parameter> ps, string? label, int n)
    {
        if (label != null) return ps.FirstOrDefault(x => x.Label == label);
        if (n < ps.Count && ps[n].Label == null) return ps[n];
        return ps.LastOrDefault(x => x.Rest) ?? ps.FirstOrDefault(x => x.Label == null);
    }

    /// <summary>pay(with: card, now: true): the declarations whose arguments are called that, in that order.</summary>
    private List<(Symbol Symbol, Ty? Via)> Labelled(List<(Symbol Symbol, Ty? Via)> list, int i, int end, bool block)
    {
        if (!list.Any(x => x.Symbol.Role == Role.Callable && x.Symbol.Parameters != null)) return list;
        var given = Project.SplitCommas(_t, i, end).Where(p => p.Start < p.End).Select(p => p.Start + 1 < p.End && _t[p.Start].Kind == TokKind.Word && _t[p.Start + 1].Is(":") ? _t[p.Start].Text : null).ToList();
        return list.Where(x => x.Symbol.Role != Role.Callable || x.Symbol.Parameters == null || Takes(x.Symbol.Parameters, given, block)).ToList();
    }

    private static bool Takes(List<Parameter> ps, List<string?> given, bool block)
    {
        var k = 0;
        foreach (var label in given)
        {
            if (label == null && k > 0 && ps[k - 1].Rest) continue;
            while (k < ps.Count && ps[k].Label != label && (ps[k].Optional || ps[k].Rest)) k++;
            if (k >= ps.Count || ps[k].Label != label) return false;
            k++;
        }
        var left = ps.Skip(k).Where(p => !p.Optional && !p.Rest).ToList();
        return left.Count == 0 || block && left.Count <= 2 && left.All(p => p.Declared is null or { Of.Length: 0, Name: "()" } || p.Declared.Of.Any(o => o.AliasOf != null || o.Kind == "typealias"));
    }

    /// <summary>Of several declarations with one name, those that take this many arguments.</summary>
    private static List<(Symbol Symbol, Ty? Via)> Fitting(List<(Symbol Symbol, Ty? Via)> list, int argc)
    {
        if (list.Count < 2) return list;
        if (list[0].Symbol.Code.Rules.Deref && list.Any(x => x.Symbol.Role == Role.Value) && list.Any(x => x.Symbol.Role == Role.Callable))
            list = list.Where(x => x.Symbol.Role == Role.Value == argc < 0).ToList(); // Rust: order.total and order.total() are two things
        if (list.Count < 2 || argc < 0) return list;
        var fits = list.Where(x =>
        {
            var ps = x.Symbol.Parameters;
            if (ps == null || x.Symbol.Role != Role.Callable) return true;
            var shift = x.Symbol.ExtensionOf != null && x.Symbol.Code.Rules.Receiver.Contains("this") ? 1 : 0;
            var need = ps.Count(p => !p.Optional && !p.Rest) - shift;
            return argc >= need && (argc <= ps.Count - shift || ps.Any(p => p.Rest));
        }).ToList();
        return fits.Count > 0 ? fits : list;
    }

    /// <summary>Callers teach a function without declared types what it is given.</summary>
    private void Learn(Symbol s, List<Argument> args, Ty? via)
    {
        if (s.Parameters == null) return;
        var shift = s.ExtensionOf != null && s.Code.Rules.Receiver.Contains("this") ? 1 : 0;
        for (var k = 0; k < args.Count; k++)
        {
            var p = args[k].Name is { } name ? s.Parameters.FirstOrDefault(x => s.Code.Rules.Comparer.Equals(x.Name, name)) : k + shift < s.Parameters.Count ? s.Parameters[k + shift] : null;
            if (p == null || p.Declared != null || args[k].Type is not { Useful: true } type) continue;
            if (type.Own) type = type with { Own = false };
            _found.Learned.Add((null, p, p.Rest ? Ty.Named("[]", type) : type));
        }
    }

    private void Construct(List<Symbol> types, List<Argument> args, int line, bool emitType = true, CallShape? shape = null)
    {
        // DynArray<T>() in the class itself declares its constructor.
        if (shape != null && types.Count == 1 && !(types[0] == Self && Function == null) && types[0].Role == Role.Type && !types[0].OutsideBase && !(types[0].Code.Top.TryGetValue(types[0].Name, out var twins) && twins.Count > 1) && !(types[0].Owner?.Members?.TryGetValue(types[0].Name, out var others) == true && others.Count > 1))
        {
            var takes = types[0].Members?.Values.SelectMany(m => m).Where(m => m.IsConstructor).ToList() ?? new List<Symbol>();
            if (types[0].Parameters != null) takes.Add(types[0]);
            Check(takes, shape, line);
        }
        foreach (var type in types)
        {
            if (emitType) Use(type, line, true, "constructed");
            var makers = type.Members?.Values.SelectMany(m => m).Where(m => m.IsConstructor).Select(m => (Symbol: m, Via: (Ty?)null)).ToList();
            if (_r.Labels && makers != null && args.Count > 0)
            {
                makers = makers.Where(m => m.Symbol.Parameters == null || Takes(m.Symbol.Parameters, args.Select(a => a.Name).ToList(), true)).ToList();
                // Order(total: 3) without an init of its own: the labels are its properties.
                if (makers.Count == 0)
                    foreach (var a in args)
                        if (a.At >= 0 && type.Members != null && type.Members.TryGetValue(a.Name!, out var set))
                            foreach (var s in set.Where(s => s.Role == Role.Value)) { Use(s, _t[a.At].Line, true, "set in a new value of its type", a.At); Observe(s, a.Type); }
            }
            if (makers is { Count: > 0 })
            {
                foreach (var (m, _) in Fitting(makers, args.Count)) { Use(m, line, true, "constructed"); Learn(m, args, null); }
            }
            else if (type.Parameters == null)
                foreach (var b in type.Bases.Where(b => b.Of.Length > 0).Take(3)) if (!b.Of.Contains(type)) ConstructBase(b.Of, args, line, 0);
            if (type.Role == Role.Callable) Learn(type, args, null);
            if (type.Parameters == null || type.Members == null || type.Role != Role.Type) continue;
            // class Order(val repo): what is passed is what the field holds.
            for (var k = 0; k < args.Count && k < type.Parameters.Count; k++)
            {
                var p = args[k].Name is { } name ? type.Parameters.FirstOrDefault(x => x.Name == name) : type.Parameters[k];
                if (p?.Name == null || p.Declared != null || args[k].Type is not { Useful: true }) continue;
                _found.Learned.Add((null, p, args[k].Type!));
                if (type.Members.TryGetValue(p.Name, out var m)) Observe(m[0], args[k].Type);
            }
        }
    }

    private void ConstructBase(Symbol[] types, List<Argument> args, int line, int depth)
    {
        if (depth > 5) return;
        foreach (var type in types)
        {
            var makers = type.Members?.Values.SelectMany(m => m).Where(m => m.IsConstructor).Select(m => (Symbol: m, Via: (Ty?)null)).ToList();
            if (makers is { Count: > 0 }) { if (!_r.New.Any() || _r.Constructors.Count > 0) foreach (var (m, _) in Fitting(makers, args.Count)) { Use(m, line, true, "constructed"); Learn(m, args, null); } }
            else foreach (var b in type.Bases.Where(b => b.Of.Length > 0).Take(2)) ConstructBase(b.Of, args, line, depth + 1);
        }
    }

    private int New(int i, int end, out Ty? type, Ty? want = null)
    {
        type = Ty.Outside;
        var j = i + 1;
        if (j >= end) return j;
        var line = _t[i].Line;
        // new() and new[] { … }: the type is written elsewhere
        if (_t[j].Is("(") && _r.Typed == TypePlace.Before && want is { Of.Length: > 0, Soft: false }) type = want.Instance;
        else if (_t[j].Is("(") && _r.Typed == TypePlace.Before) { var c = Close(j, end); if (c < 0) return j; Arguments(j + 1, c, null, null); type = null; return Postfix(c + 1, end, ref type, null, false); }
        if (_r.NamesParts && _t[j].Is("[") && _t[j].Match == j + 1 && At(j + 2, end, "{") && Close(j + 2, end) is > 0 and var listed)
        {
            // new[] { first, second }
            Ty? item = null;
            foreach (var (a, b) in Project.SplitCommas(_t, j + 3, listed)) { var n = Expression(a, b, out var one); if (n < b) Block(n, b); item = Ty.Merge(item, one); }
            type = Ty.Named("[]", item?.Instance);
            return Postfix(listed + 1, end, ref type, null, true);
        }
        if (_t[j].Is("[") && _t[j].Match == j + 1) { type = Ty.Named("[]"); return Postfix(j + 2, end, ref type, null, true); }
        if (_t[j].Is("{")) { type = Ty.Outside; var c = Close(j, end); if (c < 0) return j; if (_r.NamesParts) SettleKeys(j, c); ObjectBody(j + 1, c, null); return Postfix(c + 1, end, ref type, null, true); }
        if (_t[j].Kind != TokKind.Word && !_t[j].Is("\\") && !_t[j].Is("::") && !_t[j].Is("(")) return j;
        if (_t[j].Is("class"))
        {
            // new class(…) extends Order { … }: inside it, this is the new object
            var k = j + 1;
            if (At(k, end, "(") && Close(k, end) is > 0 and var given) { Arguments(k + 1, given, null, null); k = given + 1; }
            while (k < end && !_t[k].Is("{") && _t[k].Kind != TokKind.End) { var before = k; Project.ReadType(this, _t, ref k, end); if (k == before) k++; }
            if (!At(k, end, "{") || Close(k, end) is not (> 0 and var last)) return j;
            var outer = Self;
            Self = null;
            Inside(null, null, () => Block(k + 1, last));
            Self = outer;
            type = null;
            return last + 1;
        }
        if (_t[j].Reserved && _t[j].Text is "function") return j;
        if (_t[j].Is("(")) { }
        else if (_vars.TryGetValue(_t[j].Text, out var held) && (_t[j].Var || _r.Sigil == null) && !(j + 1 < end && _t[j + 1].Is(".") ))
        {
            // new Kind(): Kind is a variable that holds a class
            type = held.Type?.Instance;
            j++;
        }
        else
        {
            var before = j;
            if (_r.Typed == TypePlace.None && File.Top.TryGetValue(_t[j].Text, out var maker) && maker[0].Role == Role.Value && maker[0].Members == null && !(j + 1 < end && _t[j + 1].Is(".")))
                Use(maker[0], _t[j].Line, true, "declared in the same file", j);
            type = Project.ReadType(this, _t, ref j, NewTypeEnd(j, end));
            if (j == before) return j + 1;
            type = type?.Instance;
        }
        if (At(j, end, "[") && Close(j, end) is > 0 and var size)
        {
            Block(j + 1, size);
            j = size + 1;
            type = Ty.Named("[]", type);
        }
        if (_r.Commands && !At(j, end, "(") && type is { Of.Length: > 0 }) { Construct(type.Of.ToList(), new List<Argument>(), line, emitType: false); return j; }
        if (At(j, end, "(") && Close(j, end) is > 0 and var close)
        {
            var args = Arguments(j + 1, close, type?.Of.Length > 0 ? type.Of.Select(s => (s, (Ty?)null)).ToList() : null, null);
            if (type?.Of.Length > 0)
            {
                Construct(type.Of.ToList(), args, line, emitType: false, With(Shape(j + 1, close, false), args));
                if (type.Args.Length == 0) type = type with { Args = Infer(type.Of[0], args) };
            }
            j = close + 1;
        }
        else if (type?.Of.Length > 0) Construct(type.Of.ToList(), new List<Argument>(), line, emitType: false);
        if (At(j, end, "{") && Close(j, end) is > 0 and var body && _r.Typed == TypePlace.Before)
        {
            // new Order { Total = 1 }, new List<Order> { … }; Java's anonymous class has statements instead.
            var keys = j + 2 < body && _t[j + 1].Kind == TokKind.Word && _t[j + 2].Is("=") || type?.Name != null || body == j + 1;
            if (_r.NamesParts && IsOutside(type)) SettleKeys(j, body);
            if (keys) ObjectBody(j + 1, body, null, type?.Of.Length > 0 ? type : null);
            else Inside(null, type?.Of.FirstOrDefault(), () => Block(j + 1, body));
            j = body + 1;
        }
        return Postfix(j, end, ref type, null, true);
    }

    private int NewTypeEnd(int j, int end)
    {
        // new Order() || …: '|' after a bare name is not a union here.
        while (j < end && (_t[j].Kind == TokKind.Word || _t[j].Text is "." or "::" or "\\")) { if (j + 1 < end && _t[j].Kind == TokKind.Word && _t[j + 1].Kind == TokKind.Word) return j + 1; j++; }
        if (At(j, end, "<") && Project.AngleEnd(_t, j, end) is > 0 and var c) j = c + 1;
        if (At(j, end, "[") && _r.GenericOpen == "[" && Close(j, end) is > 0 and var b) j = b + 1;
        while (At(j, end, "[") && _t[j].Match == j + 1) j += 2;
        return j;
    }

    // ---- types of things -------------------------------------------------------------------------------------------

    /// <summary>The value a symbol stands for: a type itself, a variable's type, a function's result.</summary>
    private Ty? TypeOf(Symbol s, Ty? via, Ty?[]? own = null)
    {
        if (s.Role == Role.Type) return new Ty { Of = new[] { s }, Static = true, Exact = true, Args = own ?? Array.Empty<Ty?>() };
        var type = s.Type;
        if (type == null) return s.Members != null && s.Role == Role.Value ? Ty.Is(s) : null;
        if (s.Members != null && s.Role == Role.Value && type.Of.Length == 0) return Ty.Is(s);
        type = Project.Substitute(type, s.Owner, via, s.TypeParameters, own);
        return s.Declared != null ? type?.Instance : type?.Vague;
    }

    /// <summary>A method of a base class that returns this gives the type it was called on.</summary>
    private static Ty? OnReceiver(Symbol s, Ty? result, Ty? receiver)
    {
        if (result is not { Own: true } || s.Role != Role.Callable || s.Owner == null || receiver is not { Of.Length: > 0 }) return result;
        var self = receiver.Of.Where(r => r != s.Owner && !result.Of.Contains(r)).ToArray();
        var of = self.Length == 0 ? result.Of : result.Of.SelectMany(o => o == s.Owner ? self : new[] { o }).ToArray();
        return result with { Of = of, Own = receiver.Own };
    }

    /// <summary>new Repository(orders): T from what is passed.</summary>
    private static Ty?[] Infer(Symbol type, List<Argument> args)
    {
        if (type.TypeParameters == null) return Array.Empty<Ty?>();
        var ps = type.Parameters ?? type.Members?.Values.SelectMany(m => m).FirstOrDefault(m => m.IsConstructor && m.Parameters?.Count == args.Count)?.Parameters;
        return Bind(type.TypeParameters, ps, args);
    }

    private static Ty?[] InferOwn(Symbol s, List<Argument> args) => Bind(s.TypeParameters!, s.Parameters, args);

    private static Ty?[] Bind(List<string> names, List<Parameter>? ps, List<Argument> args)
    {
        var result = new Ty?[names.Count];
        if (ps == null) return result;
        for (var k = 0; k < args.Count && k < ps.Count; k++) Match(ps[k].Declared, args[k].Type);
        return result;

        void Match(Ty? want, Ty? have)
        {
            if (want == null || have == null) return;
            if (want is { Of.Length: 0, Name: not null, Args.Length: 0 } && names.IndexOf(want.Name) is >= 0 and var n) { result[n] ??= have.Instance; return; }
            if (want.Name == "()" && want.Result != null && have.Result != null) { Match(want.Result, have.Result); return; }
            if (want is { Of.Length: 0, Name: "Func", Args.Length: > 0 } && have is { Of.Length: 0, Name: "()", Result: not null }) { Match(want.Args[^1], have.Result); return; }
            for (var a = 0; a < want.Args.Length && a < have.Args.Length; a++) Match(want.Args[a], have.Args[a]);
        }
    }

    private List<(Symbol Symbol, Ty? Via)> Find(Ty type, string name)
    {
        if (type.Module != null || type.Namespace != null)
            return Project.InModule(type, name, File)?.Symbols.Select(s => (s, (Ty?)null)).ToList() ?? new List<(Symbol, Ty?)>();
        var hits = Project.FindMembers(type, name).Select(m => (m.Symbol, (Ty?)m.Via)).ToList();
        if (hits.Count > 0 && hits.All(h => h.Symbol.Inner) && Self != hits[0].Symbol.Owner && Unit != hits[0].Symbol.Unit)
            return hits.SelectMany(h => h.Symbol.Owner!.Bases).Where(b => b.Of.Length > 0 && !b.Of.Contains(hits[0].Symbol.Owner!)).SelectMany(b => Find(b, name)).Distinct().ToList();
        return hits;
    }

    private List<(Symbol Symbol, Ty? Via)> FindAny(Ty type, params string[] names)
    {
        foreach (var n in names) if (Find(type, n) is { Count: > 0 } hit) return hit;
        return new List<(Symbol, Ty?)>();
    }

    /// <summary>The value's type is unknown: if few members of the project have this name, it is probably one of them.</summary>
    private List<(Symbol Symbol, Ty? Via)>? Guess(string name, int line, int argc)
    {
        if (CommonNames.IsCommon(name)) return null;
        var list = Project.MembersNamed(File, name);
        if (list == null) return null;
        var fits = Fitting(list.Select(s => (s, (Ty?)null)).ToList(), argc);
        return fits.Select(f => f.Symbol.Owner).Distinct().Count() <= 3 ? fits : null;
    }

    /// <summary>What LINQ makes of orders besides orders: groups, maps and pairs.</summary>
    private static Ty? Linq(Ty receiver, Ty element, string method, List<Argument>? args)
    {
        var made = args?.Select(a => a.Type).Where(t => t is { Name: "()", Of.Length: 0 } && t.Args.Length == 0).Select(t => t!.Result?.Instance).ToList() ?? new List<Ty?>();
        var each = receiver.Each ?? element;
        return method switch
        {
            "GroupBy" when made.Count > 0 => Ty.Named("[]", Ty.Named("IGrouping", made[0], made.Count > 1 ? made[1] : each)),
            "ToDictionary" when made.Count > 0 => Ty.Named("Dictionary", made[0], made.Count > 1 ? made[1] : each),
            "ToLookup" when made.Count > 0 => Ty.Named("ILookup", made[0], Ty.Named("[]", made.Count > 1 ? made[1] : each)),
            "Zip" when args is [{ Type.Element: { } other }] => Ty.Named("[]", Ty.Tuple(new[] { each, other }, new[] { "First", "Second" })),
            "Index" when args is { Count: 0 } => Ty.Named("[]", Ty.Tuple(new[] { Ty.Named("int"), each }, new[] { "Index", "Item" })),
            "Chunk" => Ty.Named("[]", Ty.Named("[]", each)),
            _ => null,
        };
    }

    /// <summary>What an outside method gives back, from its name: orders.First() is one of them, orders.Where(…) is still orders.</summary>
    private Ty? Outside(Ty? receiver, string method, List<Argument>? args)
        => Project.Given(File, receiver ?? Ty.Outside, method) is { } known ? known.Vague : OutsideCore(receiver, method, args) is { } type ? ReferenceEquals(type, Ty.Outside) ? type : type.Vague : null;

    private Ty? OutsideCore(Ty? receiver, string method, List<Argument>? args)
    {
        if (receiver == null || receiver is { Foreign: true, Static: true, Name: { } on } && _r.BuiltIns.Contains(on) && !char.IsUpper(on[0])) return null;
        var given = args?.Select(a => a.Type).FirstOrDefault(t => t is { Name: "()", Result: not null })?.Result;
        if (method is "reduce" or "fold" or "foldLeft" or "Aggregate" && args is { Count: > 0 } && args.Select(a => a.Type).FirstOrDefault(t => t is { Useful: true, Name: not "()" }) is { } start) return start.Instance;
        if (CommonNames.Maps(method) && given != null) return given.Element != null && (method.Contains("lat", StringComparison.Ordinal) || method == "SelectMany") ? given : CommonNames.GivesItself(method) ? given : Ty.Named(receiver.Name ?? "[]", given.Instance);
        if (_r.NamesParts && receiver.Of.Length == 0 && receiver.Args.Length == 0 && args is [{ Type: { } first }, ..])
        {
            if (method == "Single" && first.Element is { } single) return single; // Assert.Single(orders)
            if (receiver.Name == "Task" && method is "Run" or "FromResult") return first.Name == "()" && first.Result != null ? CommonNames.IsTask(first.Result) ? first.Result : Ty.Named("Task", first.Result.Instance) : Ty.Named("Task", first.Instance);
        }
        if (_r.NamesParts && method == "Invoke" && receiver is { Of.Length: 0, Name: "Func", Args.Length: > 0 }) return receiver.Args[^1]?.Instance;
        if (receiver.Element is not { } element) return CommonNames.GivesItself(method) && receiver.Of.Length > 0 && method is "also" or "apply" or "tap" ? receiver : Ty.Outside;
        if (method is "Key" or "key" or "getKey" && receiver.Args.Length == 2) return receiver.Args[0];
        if (receiver.Args.Length == 2 && method is "Values" or "values" or "valueSequence") return Ty.Named("[]", element);
        if (receiver.Args.Length == 2 && method is "Keys" or "keys" or "keySet") return Ty.Named("[]", receiver.Args[0]);
        if (_r.NamesParts && Linq(receiver, element, method, args) is { } made) return made;
        if (CommonNames.TakesOne(method)) return element;
        if (CommonNames.KeepsType(method) || method is "items" or "entries" or "entrySet" or "iteritems") return receiver with { Static = false };
        return Ty.Outside;
    }
}

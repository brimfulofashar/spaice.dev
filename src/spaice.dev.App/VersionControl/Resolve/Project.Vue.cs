using VersionControl.Syntax;
using VersionControl.Syntax.Markup;

namespace VersionControl.Resolve;

/// <summary>
/// Vue: a .vue file is a component. What its template names are the bindings of &lt;script setup&gt;, or the members of the
/// component: its props, and what data, computed, methods and setup say. Pinia's stores are read the same way.
/// </summary>
internal sealed partial class Project
{
    /// <summary>What a component takes and gives.</summary>
    private sealed class Component
    {
        public readonly List<(Ty Type, bool Certain)> Types = new();
        public readonly HashSet<string> Defaults = new(StringComparer.Ordinal);
        public readonly Dictionary<string, Prop> Named = new(StringComparer.Ordinal);
        public Symbol? Props;

        /// <summary>The mixins it has the props of too.</summary>
        public readonly List<Symbol> From = new();
    }

    private readonly Dictionary<Symbol, Component> _components = new();
    private bool? _hasVue;

    /// <summary>The project is written for Vue.</summary>
    internal bool HasVue => _hasVue ??= _files.Any(f => f.Page is { IsVue: true } || f.Rules.Family == "javascript" && f.Imports.Values.Any(i => i.Path is "vue" or "@vue/composition-api" or "pinia" or "@vueuse/core"));

    private void AddVue(CodeFile f, Func<Language, ResolveRules> rulesOf, Func<Language, CodeTokens> readerOf)
    {
        var language = f.Parsed.Language!;
        var p = new Page(f, f.Parsed.Markup!) { IsVue = true };
        var typed = language.Embedded.GetValueOrDefault("typed");
        var inner = typed != null && p.Markup.Pieces.Any(x => x.Language == typed.Name) ? typed : language.Embedded.GetValueOrDefault("script");
        if (inner is not { HasGrammar: true }) return;
        var rules = rulesOf(inner);
        if (!rules.Any) return;
        var part = new CodeFile { Path = f.Path, Parsed = f.Parsed, Rules = rules, Reader = readerOf(inner), Folder = f.Folder, Stem = f.Stem, Page = p };
        p.Script = part;
        if (language.Embedded.TryGetValue("style", out var style) && style.HasGrammar && p.Markup.Pieces.Any(x => x.Language == style.Name))
            p.Style = new Sheet(new CodeFile { Path = f.Path, Parsed = f.Parsed, Rules = rulesOf(style), Reader = readerOf(style), Folder = f.Folder, Stem = f.Stem, Page = p });
        _pages.Add(p);
        _files.Add(part);
        var family = _families[rules.Family];
        family.ByPath[f.Path.Replace('\\', '/')] = part;
        family.FileEndings.Add(".vue");
        if (f.Stem.EndsWith("/index", StringComparison.Ordinal)) part.Stem = f.Folder;
        Put(family.ByStem, part.Stem, part);
        Put(family.ByStemEnd, part.Stem[(part.Stem.LastIndexOf('/') + 1)..], part);
        Put(family.ByFolder, f.Folder, part);
    }

    /// <summary>The words that mean something of their own in the code of a template.</summary>
    private static readonly HashSet<string> InExpressions = new("true false null undefined this new typeof instanceof in of void delete function async await const let var if else for while do switch case return throw try catch finally as satisfies class super yield".Split(' '), StringComparer.Ordinal);

    /// <summary>The script, then the template as code.</summary>
    private static void ReadVuePieces(CodeFile f)
    {
        var p = f.Page!;
        var all = new List<Tok>();
        f.TemplateAt = int.MaxValue;
        foreach (var piece in p.Markup.Pieces)
        {
            if (piece.Language != f.Rules.Language) continue;
            var whole = piece.Kind == PieceKind.Whole;
            if (!whole && f.TemplateAt == int.MaxValue) f.TemplateAt = all.Count;
            var start = all.Count;
            f.Reader.Read(piece.Text, p.Markup.LineOf(piece.Start), all);
            if (all.Count > start) all[start] = all[start] with { NewLine = whole, Adjacent = !whole && start > 0 && all[start - 1].Is("<") };
            if (whole) all.Add(new Tok { Text = ";", Kind = TokKind.End, Line = p.Markup.LineOf(piece.Start + piece.Text.Length), Match = -1 });
            else
                for (var k = start; k < all.Count; k++)
                {
                    if (all[k].NewLine) all[k] = all[k] with { NewLine = false };
                    if (all[k].Reserved && (!InExpressions.Contains(all[k].Text) || k + 1 < all.Count && (all[k + 1].Is(".") || all[k + 1].Is("(") && all[k].Is("delete") && p.IsAngular) && all[k].Text is "delete" or "in" or "of" or "for" or "switch" or "case" or "return" or "class")) all[k] = all[k] with { Reserved = false }; // a prop can be called type
                }
        }
        f.T = all.ToArray();
        CodeTokens.Pair(f.T);
        var from = p.Markup.Directives.Any(d => d.Name == "jsx") ? 0 : Math.Min(f.TemplateAt, f.T.Length);
        FindTags(f, from);
    }

    private void DeclareVue(Page p, List<(CodeFile, ParsedUnit, string, Symbol?)> later)
    {
        var f = p.Script!;
        var root = p.File.Parsed.Root;
        Declare(f, root, null, "", later);
        var own = new Symbol { Name = Pascal(ComponentName(p.Path)), Kind = "component", Role = Role.Type, Unit = root, IsUnit = true, Code = f };
        own.Units.Add(root);
        own.OutsideBase = true;
        Symbols.Add(own);
        p.Symbol = own;
        f.SymbolOf[root] = own;
        f.Default = own;
        f.IsSetup = p.Markup.Directives.Any(d => d.Name == "setup");
        foreach (var d in p.Markup.Directives.Where(d => d.Name == "generic"))
        {
            var t = f.Reader.Read(d.Value);
            CodeTokens.Pair(t);
            own.TypeParameters = ReadTypeParameters(f.Rules, t, 0, t.Length);
        }
    }

    /// <summary>orders/Card.vue and Card/index.vue are both Card.</summary>
    private static string ComponentName(string path)
    {
        path = path.Replace('\\', '/');
        var file = path[(path.LastIndexOf('/') + 1)..];
        var stem = file[..file.LastIndexOf('.')];
        if (stem != "index" || path.LastIndexOf('/') is not (> 0 and var slash)) return stem;
        return path[(path.LastIndexOf('/', slash - 1) + 1)..slash];
    }

    // ---- objects that have a type of their own ---------------------------------------------------------------------------

    /// <summary>What 'this' is in the functions of an object, when it is not that object.</summary>
    internal readonly Dictionary<Symbol, Symbol> ThisIn = new();

    /// <summary>return { cart, add }, () => ({ open: false }): what a function gives back has the names in it.</summary>
    private void FindReturned(CodeFile f)
    {
        if (f.Rules.Family != "javascript") return;
        var t = f.T;
        for (var i = 1; i < t.Length; i++)
            if (t[i].Is("{") && t[i].Match > i + 1 && (t[i - 1].Is("return") && t[i - 1].Kind == TokKind.Word || i > 1 && t[i - 1].Is("(") && t[i - 2].Is("=>"))) Made(f, i, null);
    }

    /// <summary>A type for the object that is written at a '{'.</summary>
    private Symbol Made(CodeFile f, int open, Symbol? self, string? name = null)
    {
        if (f.Made.TryGetValue(open, out var known)) { if (self != null) ThisIn[known] = self; return known; }
        var unit = f.UnitAt[Math.Min(f.T[open].Line, f.UnitAt.Length - 1)];
        var s = new Symbol { Name = name ?? (unit.Parent == null ? "object" : unit.Name), Kind = "type", Role = Role.Type, Unit = unit, Code = f, Line = f.T[open].Line, StandsAt = open, OutsideBase = true, Members = new Dictionary<string, List<Symbol>>(f.Rules.Comparer) };
        s.Units.Add(unit);
        Symbols.Add(s);
        f.Made[open] = s;
        if (self != null) ThisIn[s] = self;
        ReadKeys(f, s, unit, open + 1, f.T[open].Match);
        return s;
    }

    /// <summary>The object a function gives back: data() { return { … } }, () => ({ … }), or the object itself.</summary>
    private static int ObjectFrom(Tok[] t, int i, int end)
    {
        for (; i < end; i++)
        {
            if (t[i].Is("return") && i + 1 < end && t[i + 1].Is("{")) return i + 1;
            if (t[i].Is("{") && t[i].Match > i)
            {
                // The body of a function, or the object.
                if (i > 0 && (t[i - 1].Text is ")" or "=>" || t[i - 1].Kind == TokKind.Word && !t[i - 1].Is("return"))) continue;
                return i;
            }
            if (t[i].Is("(") && t[i].Match > i && !(t[i - 1].Is("=>"))) i = t[i].Match;
        }
        return -1;
    }

    /// <summary>The options of a component or a store: { props, data, computed, methods, setup }, { state, getters, actions }.</summary>
    private void ReadOptions(CodeFile f, Symbol own, int open, Component? component)
    {
        var t = f.T;
        void Has(int at, bool values = false)
        {
            if (at < 0 || t[at].Match < at) return;
            var s = Made(f, at, own, own.Name);
            if (values) foreach (var m in s.Members!.Values.SelectMany(x => x)) if (m.Role == Role.Callable) { m.Role = Role.Value; m.Kind = "computed"; }
            own.Bases.Add(Ty.Is(s));
        }
        foreach (var (a0, b) in SplitCommas(t, open + 1, t[open].Match))
        {
            var a = a0;
            while (a < b && t[a].Is("async")) a++;
            if (a + 1 >= b || t[a].Kind is not (TokKind.Word or TokKind.String)) continue;
            var value = t[a + 1].Is(":") ? a + 2 : a + 1;
            if (value >= b) continue;
            f.Declares.Add(a);
            switch (Unquote(t[a].Text))
            {
                case "props" when component != null: ReadRuntimeProps(f, own, component, value, b); break;
                case "emits" when component != null: ReadEvents(f, own, component, value, b); break;
                case "data" or "state": Has(ObjectFrom(t, value, b)); break;
                case "computed" or "getters" when t[value].Is("{"): Has(value, true); break;
                case "methods" or "actions" when t[value].Is("{"): Has(value); break;
                case "setup" when component != null:
                {
                    // What is returned last, at the top of the function.
                    var body = value;
                    while (body < b && !t[body].Is("{")) body = t[body].Is("(") && t[body].Match > body ? t[body].Match + 1 : body + 1;
                    if (body >= b) break;
                    for (var k = body + 1; k < t[body].Match; k = t[k].Match > k ? t[k].Match + 1 : k + 1) if (t[k].Is("return") && t[k + 1].Is("{")) Has(k + 1);
                    break;
                }
                case "mixins" when t[value].Is("["):
                    foreach (var (x, y) in SplitCommas(t, value + 1, t[value].Match)) if (y == x + 1 && t[x].Name) f.Extends.Add((own, x));
                    break;
                case "extends" when b == value + 1 && t[value].Name: f.Extends.Add((own, value)); break;
            }
        }
    }

    /// <summary>{ name: String, order: { type: Object as PropType&lt;Order&gt;, required: true } }, ['name', 'order']</summary>
    private void ReadRuntimeProps(CodeFile f, Symbol own, Component c, int i, int end)
    {
        var t = f.T;
        if (i >= end) return;
        if (t[i].Name && end == i + 1) { f.Extends.Add((own, i)); return; }
        if (t[i].Match <= i || !(t[i].Is("[") || t[i].Is("{"))) return;
        var unit = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
        c.Props ??= new Symbol { Name = own.Name, Kind = "type", Role = Role.Type, Unit = unit, Code = f, Line = t[i].Line, StandsAt = i, OutsideBase = true, Members = new Dictionary<string, List<Symbol>>(StringComparer.Ordinal) };
        if (c.Props.Units.Count == 0) { c.Props.Units.Add(unit); Symbols.Add(c.Props); own.Bases.Add(Ty.Is(c.Props)); }
        foreach (var (a, b) in SplitCommas(t, i + 1, t[i].Match))
        {
            if (a >= b) continue;
            if (t[a].Is("...")) { if (b == a + 2 && t[a + 1].Name) f.Extends.Add((own, a + 1)); continue; }
            if (t[a].Kind is not (TokKind.Word or TokKind.String)) continue;
            var name = Camel(Unquote(t[a].Text));
            if (c.Props.Members!.ContainsKey(name)) continue;
            var s = new Symbol { Name = name, Kind = "prop", Role = Role.Value, Unit = unit, Code = f, Line = t[a].Line, Owner = c.Props, StandsAt = a };
            s.Units.Add(unit);
            Symbols.Add(s);
            c.Props.AddMember(s);
            f.Declares.Add(a);
            var needed = false;
            if (t[i].Is("{"))
            {
                for (var k = a + 2; k < b; k++)
                {
                    if (t[k].Is("required") && k + 2 < b && t[k + 1].Is(":")) needed = t[k + 2].Is("true");
                    if (t[k].Is("PropType") && k + 1 < b && t[k + 1].Is("<") && AngleEnd(t, k + 1, b) is > 0 and var close) { s.TypeStart = k + 2; s.TypeEnd = close; }
                    else if (t[k].Is("as") && k + 4 < b && t[k + 1].Is("(") && t[k + 2].Is(")") && t[k + 3].Is("=>") && s.TypeEnd == 0) { s.TypeStart = k + 4; s.TypeEnd = b; }
                }
            }
            c.Named.TryAdd(name, new Prop(s, needed));
        }
    }

    /// <summary>['pay'], { pay: null }, { pay: [order: Order]; (e: 'close'): void }</summary>
    private void ReadEvents(CodeFile f, Symbol own, Component c, int i, int end)
    {
        var t = f.T;
        if (i >= end || t[i].Match <= i) return;
        if (t[i].Is("[")) { for (var k = i + 1; k < t[i].Match; k++) if (t[k].Kind == TokKind.String) Event(k); return; }
        if (!t[i].Is("{")) return;
        var start = true;
        for (var k = i + 1; k < t[i].Match; k = t[k].Match > k ? t[k].Match + 1 : k + 1)
        {
            if (start || t[k].NewLine)
            {
                if (t[k].Kind is TokKind.Word or TokKind.String) Event(k);
                else if (t[k].Is("(") && t[k].Match > k) Signature(k);
            }
            start = t[k].Kind == TokKind.End || t[k].Is(",");
        }

        // (e: 'pay' | 'close', order: Order): void
        void Signature(int open)
        {
            for (var k = open + 1; k < t[open].Match && !t[k].Is(","); k++) if (t[k].Kind == TokKind.String) Event(k);
        }

        void Event(int at) => AddEvent(f, own, c, Unquote(t[at].Text), at);
    }

    private void AddEvent(CodeFile f, Symbol own, Component c, string name, int at)
    {
        var key = "on:" + Camel(name);
        if (c.Named.ContainsKey(key)) return;
        var line = f.T[at].Line;
        var s = new Symbol { Name = Camel(name), Kind = "event", Role = Role.Value, Unit = f.UnitAt[Math.Min(line, f.UnitAt.Length - 1)], Code = f, Line = line, Owner = own, StandsAt = at };
        s.Units.Add(s.Unit);
        Symbols.Add(s);
        c.Named[key] = new Prop(s, false);
    }

    /// <summary>total-amount is totalAmount.</summary>
    private static string Camel(string name) => name.Contains('-') ? string.Concat(name.Split('-').Select((x, n) => n == 0 || x.Length == 0 ? x : char.ToUpperInvariant(x[0]) + x[1..])) : name;

    /// <summary>Finds what a component declares: defineProps(…), or the options it exports. Types are read later.</summary>
    private void FindVueMembers(Page p)
    {
        var f = p.Script!;
        var own = p.Symbol!;
        var t = f.T;
        var c = _components[own] = new Component();
        var stop = Math.Min(t.Length, f.TemplateAt);
        for (var i = 0; i < stop; i++)
        {
            if (t[i].Kind != TokKind.Word || i > 0 && t[i - 1].Is(".")) continue;
            if (t[i].Is("default") && i > 0 && t[i - 1].Is("export"))
            {
                // export default { … }, defineComponent({ … }), Vue.extend({ … })
                var open = i + 1;
                while (open < stop && !t[open].Is("{") && t[open].Kind != TokKind.End && open < i + 12) open++;
                if (open < stop && t[open].Is("{") && t[open].Match > open) ReadOptions(f, own, open, c);
                continue;
            }
            if (t[i].Text is not ("defineProps" or "defineEmits" or "defineModel" or "defineModels")) continue;
            var at = i + 1;
            var close = at < stop && t[at].Is("<") ? AngleEnd(t, at, stop) : -1;
            var call = close > 0 ? close + 1 : at;
            if (call >= stop || !t[call].Is("(") || t[call].Match < 0) continue;
            var args = SplitCommas(t, call + 1, t[call].Match);
            switch (t[i].Text)
            {
                case "defineProps":
                    if (args.Count > 0 && args[0].End > args[0].Start) ReadRuntimeProps(f, own, c, args[0].Start, args[0].End);
                    // withDefaults(defineProps<Props>(), { total: 0 }), const { total = 0 } = defineProps<Props>()
                    if (i > 1 && t[i - 1].Is("(") && t[i - 2].Is("withDefaults") && t[i - 1].Match > 0 && SplitCommas(t, i, t[i - 1].Match) is { Count: > 1 } both && t[both[1].Start].Is("{"))
                        foreach (var (a, b) in SplitCommas(t, both[1].Start + 1, t[both[1].Start].Match)) if (a < b) c.Defaults.Add(Unquote(t[a].Text));
                    if (i > 1 && t[i - 1].Is("=") && t[i - 2].Is("}") && t[i - 2].Match >= 0)
                        foreach (var (a, b) in SplitCommas(t, t[i - 2].Match + 1, i - 2)) if (Enumerable.Range(a, b - a).Any(k => t[k].Is("="))) c.Defaults.Add(t[a].Text);
                    break;
                case "defineModels": break;
                case "defineEmits":
                    if (args.Count > 0 && args[0].End > args[0].Start) ReadEvents(f, own, c, args[0].Start, args[0].End);
                    if (close > 0 && t[at + 1].Is("{")) ReadEvents(f, own, c, at + 1, close);
                    break;
                default:
                {
                    var named = args.Count > 0 && args[0].End == args[0].Start + 1 && t[args[0].Start].Kind == TokKind.String;
                    var name = named ? Camel(Unquote(t[args[0].Start].Text)) : "modelValue";
                    var unit = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
                    var s = new Symbol { Name = name, Kind = "prop", Role = Role.Value, Unit = unit, Code = f, Line = t[i].Line, Owner = own, StandsAt = named ? args[0].Start : i };
                    s.Units.Add(unit);
                    if (close > 0) (s.TypeStart, s.TypeEnd) = (at + 1, close);
                    Symbols.Add(s);
                    c.Named.TryAdd(name, new Prop(s, Enumerable.Range(call, t[call].Match - call).Any(k => t[k].Is("required") && t[k + 2].Is("true"))));
                    c.Named.TryAdd("on:update:" + name, new Prop(s, false));
                    break;
                }
            }
        }
    }

    /// <summary>defineStore('cart', { state, getters, actions })</summary>
    private void FindStores(CodeFile f)
    {
        if (f.Rules.Family != "javascript" || !HasVue) return;
        var t = f.T;
        for (var i = 0; i + 2 < t.Length; i++)
        {
            if (!t[i].Is("defineStore") || !t[i + 1].Is("(") || t[i + 1].Match < 0) continue;
            var args = SplitCommas(t, i + 2, t[i + 1].Match);
            if (args.Count == 0 || args[^1].Start >= args[^1].End || !t[args[^1].Start].Is("{") || t[args[^1].Start].Match < 0) continue;
            var open = args[^1].Start;
            var unit = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
            var s = new Symbol { Name = unit.Parent == null ? "store" : unit.Name, Kind = "type", Role = Role.Type, Unit = unit, Code = f, Line = t[i].Line, StandsAt = open, OutsideBase = true, Members = new Dictionary<string, List<Symbol>>(StringComparer.Ordinal) };
            s.Units.Add(unit);
            Symbols.Add(s);
            f.Stores[open] = s;
            ReadOptions(f, s, open, null);
        }
    }

    private static readonly HashSet<string> OptionNames = new("props data computed methods mixins setup emits watch created mounted".Split(' '), StringComparer.Ordinal);

    /// <summary>export const Themed = { props: { color: String }, methods: { … } }: options that components take in with mixins: [Themed].</summary>
    private void FindMixins(CodeFile f)
    {
        if (f.Rules.Family != "javascript" || f.Page != null || !HasVue) return;
        var t = f.T;
        for (var i = 2; i < t.Length; i++)
        {
            if (!t[i].Is("{") || t[i].Match < i) continue;
            var k = i - 1;
            if (t[k].Is("(") && k > 0 && t[k - 1].Text is "defineComponent" or "extend") { k -= 2; if (k > 1 && t[k].Is(".")) k -= 2; }
            var main = t[k].Is("default");
            if (!main && !(k > 0 && t[k].Is("=") && t[k - 1].Name) || f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)] is { Parent.Parent: not null }) continue;
            if (SplitCommas(t, i + 1, t[i].Match).Count(x => x.Start + 1 < x.End && OptionNames.Contains(t[x.Start].Text) && t[x.Start + 1].Text is ":" or "(") < (main ? 1 : 2) && !SplitCommas(t, i + 1, t[i].Match).Any(x => x.Start + 2 < x.End && t[x.Start].Text is "props" or "methods" && t[x.Start + 2].Is("{"))) { i = main ? i : t[i].Match; continue; }
            var unit = f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)];
            var name = main ? f.Stem[(f.Stem.LastIndexOf('/') + 1)..] : t[k - 1].Text;
            var s = new Symbol { Name = name, Kind = "type", Role = Role.Type, Unit = unit, Code = f, Line = t[i].Line, StandsAt = i, OutsideBase = true };
            s.Units.Add(unit);
            Symbols.Add(s);
            f.Mixins[main ? "default" : name] = s;
            ReadOptions(f, s, i, _components[s] = new Component());
            i = t[i].Match;
        }
    }

    /// <summary>What a name in mixins: […] stands for.</summary>
    private Symbol? MixinNamed(CodeFile f, ParsedUnit unit, string name)
    {
        if (f.Mixins.TryGetValue(name, out var here)) return here;
        if (!f.Imports.TryGetValue(name, out var import) || import.Path == null) return Lookup(f, unit, null, name, false) is { Outside: false, Symbols: [var one, ..] } ? one : null;
        foreach (var file in FindFiles(f, import.Path)) if (file.Mixins.TryGetValue(import.Member ?? (import.Default ? "default" : ""), out var there)) return there;
        return Resolve(f, import) is { Outside: false, Symbols: [var other, ..] } ? other : null;
    }

    /// <summary>The types in what FindVueMembers found, and what a component takes from other objects.</summary>
    private void BindVue(CodeFile f)
    {
        var t = f.T;
        foreach (var (own, at) in f.Extends)
            if (MixinNamed(f, f.UnitAt[Math.Min(t[at].Line, f.UnitAt.Length - 1)], t[at].Text) is { } from && from != own)
            {
                own.Bases.Add(Ty.Is(from));
                if (_components.TryGetValue(from, out _)) { if (_components.TryGetValue(own, out var mine)) mine.From.Add(from); }
                else if (_components.TryGetValue(own, out var c) && from.Members != null) foreach (var m in from.Members.Values) c.Named.TryAdd(m[0].Name, new Prop(m[0], false));
            }
            else own.Open = true;
        if (f.Page is not { IsVue: true, Symbol: { } self }) return;
        var component = _components[self];
        var stop = Math.Min(t.Length, f.TemplateAt);
        for (var i = 0; i + 1 < stop; i++)
        {
            if (t[i].Text is not ("defineProps" or "defineEmits" or "defineModels") || !t[i + 1].Is("<") || AngleEnd(t, i + 1, stop) is not (> 0 and var close)) continue;
            var k = i + 2;
            var type = ReadType(new Scope(this, f, f.UnitAt[Math.Min(t[i].Line, f.UnitAt.Length - 1)]) { Self = self }, t, ref k, close, true);
            if (type == null) continue;
            if (!t[i].Is("defineEmits")) { self.Bases.Add(type); component.Types.Add((type, !Vague(t, i + 2, close))); continue; }
            // defineEmits<Emits>()
            foreach (var s in type.Of)
            {
                var from = s.NameAt >= 0 ? s.NameAt : s.StandsAt;
                if (from < 0 || t[i + 2].Is("{")) continue;
                var x = s.Code.T;
                while (from < x.Length && !x[from].Is("{") && x[from].Kind != TokKind.End) from++;
                if (from < x.Length && x[from].Is("{")) ReadEvents(s.Code, self, component, from, x[from].Match + 1);
            }
        }
    }

    internal Ty? PropsType(Symbol component) => _components.TryGetValue(component, out var c) ? c.Types.Count > 0 ? c.Types[0].Type : c.Props != null ? Ty.Is(c.Props) : null : null;

    /// <summary>What can be given to a component of Vue: its props by name, its events as on:name.</summary>
    private void ReadVueProps(Symbol c, Dictionary<string, Prop> props, int depth = 0)
    {
        if (!_components.TryGetValue(c, out var known) || depth > 8) return;
        foreach (var from in known.From) { ReadVueProps(from, props, depth + 1); c.Open |= from.Open; }
        foreach (var (name, p) in known.Named) props[name] = p;
        foreach (var (type, certain) in known.Types)
        {
            var given = new Dictionary<string, Prop>(StringComparer.Ordinal);
            AddMembers(type, given, certain);
            foreach (var (name, p) in given) props.TryAdd(Camel(name), known.Defaults.Contains(name) ? p with { Needed = false } : p);
        }
    }

    // ---- names that no import brings ---------------------------------------------------------------------------------------

    /// <summary>For each site that has it so, by the folder it is in: what its composables, utils and stores declare is there in every file.</summary>
    private Dictionary<string, Dictionary<string, List<Symbol>>>? _everywhere;
    private static readonly string[] AutoFolders = { "composables", "utils", "stores", "shared/utils", "shared/types" };

    /// <summary>useCart() without an import, in Nuxt and with unplugin-auto-import.</summary>
    private Found? Everywhere(CodeFile f, string name)
    {
        if (f.Rules.Family != "javascript") return null;
        if (_everywhere == null)
        {
            var all = new Dictionary<string, Dictionary<string, List<Symbol>>>(StringComparer.OrdinalIgnoreCase);
            var sites = _files.Where(x => Path.GetFileName(x.Path).StartsWith("nuxt.config.", StringComparison.Ordinal)).Select(x => x.Folder).ToHashSet();
            foreach (var p in Parsed)
                if (Path.GetFileName(p.Path) == "package.json" && p.Lines.Any(l => l.Contains("\"unplugin-auto-import\"", StringComparison.Ordinal))) sites.Add(p.Path.Replace('\\', '/').LastIndexOf('/') is > 0 and var slash ? p.Path[..slash].Replace('\\', '/') : "");
            foreach (var site in sites)
            {
                var names = all[site] = new Dictionary<string, List<Symbol>>(StringComparer.Ordinal);
                var root = site.Length > 0 ? site + "/" : "";
                foreach (var x in _files)
                    if (LoadsFiles(x.Rules) && x.Page == null && AutoFolders.Any(s => new[] { "", "app/", "src/" }.Any(a => (x.Folder + "/").StartsWith(root + a + s + "/", StringComparison.OrdinalIgnoreCase))) && !x.Path.Contains(".test.", StringComparison.Ordinal) && !x.Path.Contains(".spec.", StringComparison.Ordinal))
                        foreach (var (n, list) in x.Top) if (list[0].Owner == null) Put(names, n, list[0]);
            }
            _everywhere = all;
        }
        foreach (var (site, names) in _everywhere)
            if ((site.Length == 0 || f.Path.Replace('\\', '/').StartsWith(site + "/", StringComparison.OrdinalIgnoreCase)) && names.TryGetValue(name, out var found)) return new Found { Symbols = found, Why = "there for every file", Sure = found.Count == 1 };
        return null;
    }

    private Dictionary<string, List<Symbol>>? _componentsNamed;

    /// <summary>A component by the name of its tag: what the script calls so, or one that is there for all.</summary>
    internal Found? ComponentNamed(CodeFile f, ParsedUnit unit, string name)
    {
        var said = Lookup(f, unit, null, name, false);
        if (said != null && (said.Outside || said.Symbols.Count > 0 || said.Value != null)) return said;
        var small = char.ToLowerInvariant(name[0]) + name[1..];
        if (f.Imports.ContainsKey(small) && Lookup(f, unit, null, small, false) is { } camel) return camel;
        if (_componentsNamed == null)
        {
            var all = new Dictionary<string, List<Symbol>>(StringComparer.Ordinal);
            foreach (var p in _pages)
            {
                if (!p.IsVue || p.Symbol == null) continue;
                Put(all, p.Symbol.Name, p.Symbol);
                // Nuxt: components/base/Card.vue is BaseCard.
                var path = "/" + p.Path.Replace('\\', '/');
                var at = path.LastIndexOf("/components/", StringComparison.Ordinal);
                if (at < 0) continue;
                var parts = path[(at + 12)..].Split('/');
                var full = "";
                var own = p.Symbol.Name;
                foreach (var folder in parts[..^1].Select(Pascal)) if (!full.EndsWith(folder, StringComparison.Ordinal)) full += folder;
                if (full.Length > 0 && !(parts[^1] == "index.vue")) { var joined = own.StartsWith(full, StringComparison.Ordinal) ? own : full + own; if (joined != own) Put(all, joined, p.Symbol); }
            }
            _componentsNamed = all;
        }
        if (!_componentsNamed.TryGetValue(name, out var found)) return null;
        var near = found.Max(s => Shared(s.Code.Path, f.Path));
        var best = found.Where(s => Shared(s.Code.Path, f.Path) == near).ToList();
        return new Found { Symbols = best, Why = "the component with this name", Sure = best.Count == 1 };
    }
}

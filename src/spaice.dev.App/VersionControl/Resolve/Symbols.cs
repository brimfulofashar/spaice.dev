using VersionControl.Syntax;

namespace VersionControl.Resolve;

public enum Role { Type, Value, Callable }

/// <summary>A declared name: a unit, or a member too small to be a unit (an enum constant, a struct's field).</summary>
public sealed class Symbol
{
    public string Name { get; init; } = "";
    public string Kind { get; internal set; } = "";
    public Role Role { get; internal set; }

    /// <summary>The type (or object) this is a member of.</summary>
    public Symbol? Owner { get; internal set; }

    /// <summary>The unit that declares it; for small members, the unit whose text contains it.</summary>
    public ParsedUnit Unit { get; init; } = null!;

    /// <summary>False when it has no unit of its own.</summary>
    public bool IsUnit { get; init; }

    public string File => Code.Path;
    public int Line { get; internal set; }

    /// <summary>The last line of its declaration, for one without a unit of its own; otherwise <see cref="Line"/>.</summary>
    public int EndLine { get; internal set; }

    /// <summary>A whole file: what a page loads, or a page used as a component.</summary>
    public bool IsFile => IsUnit && Unit.Parent == null;

    /// <summary>For a style sheet, the rules without a class or id (body, h1): they count for whoever loads it.</summary>
    internal List<ParsedUnit>? Common;

    /// <summary>All units that declare it: a partial or reopened type has several.</summary>
    public IReadOnlyList<ParsedUnit> Declarations => Units.Count > 0 ? Units : new[] { Unit };
    public string Namespace { get; internal set; } = "";

    /// <summary>Order.refund</summary>
    public string Label => Owner != null ? Owner.Label + "." + Name : Name;

    /// <summary>What it is called with: "Pay(order, total?)"; just the name when it declares no parameters.</summary>
    public string Signature => Parameters == null ? Name
        : $"{Name}({string.Join(", ", Parameters.Select(p => (p.Rest ? "..." : "") + (p.Name ?? p.Label ?? "_") + (p.Optional ? "?" : "")))})";

    /// <summary>"Pay(Order order, int total)".</summary>
    public string Asks => Parameters == null ? Name : $"{Name}({string.Join(", ", Parameters.Select(p => (p.Declared?.Said is { } t and not "?" ? t + (p.Declared.Exact ? "" : "~") + " " : "") + (p.Name ?? p.Label ?? "_")))})";

    /// <summary>Its language takes a missing argument for an empty one.</summary>
    internal bool MayLeaveOut => Code.Rules.ExtraArguments || Code.Rules.PartialNames;

    /// <summary>How many arguments it must and can be given.</summary>
    internal (int, int) Takes => Parameters == null ? (-1, -1) : (Parameters.Count(p => !p.Optional && !p.Rest), Parameters.Any(p => p.Rest) ? int.MaxValue : Parameters.Count);

    internal CodeFile Code = null!;
    internal readonly List<ParsedUnit> Units = new();
    internal Dictionary<string, List<Symbol>>? Members;
    internal readonly List<Ty> Bases = new();
    internal List<string>? TypeParameters;
    internal List<Parameter>? Parameters;

    /// <summary>What a type parameter must be, as written: T : Order. Token ranges in the file that declares it.</summary>
    internal List<(string Name, int Start, int End)>? Bounds;
    internal Ty? Declared;
    internal Ty? Observed { get => Readers.Note(this, _observed); set => _observed = value; }
    private Ty? _observed;
    internal Ty? Next;
    internal Ty? AliasOf;

    /// <summary>get total() or set total(value) in JavaScript: used like a field.</summary>
    internal bool Getter, Setter;

    /// <summary>A component with a mixin that is not in the project: it may take more than is known.</summary>
    internal bool Open;

    /// <summary>The type parameters whose members this type has too.</summary>
    internal List<int>? Offers;

    internal Ty? ExtensionOf;
    internal bool IsConstructor;

    /// <summary>How many type parameters it is written with: Option and Option&lt;T&gt; are two types.</summary>
    internal int Arity;
    internal bool IsEnum;

    /// <summary>class Order(by: User): by can be used inside the class, but order.by is not one of its members.</summary>
    internal bool Inner;

    /// <summary>It extends or implements something from outside the project.</summary>
    internal bool OutsideBase;

    /// <summary>Order.prototype.size = 1: given to the type itself, so a subclass has its own.</summary>
    internal bool OnPrototype;

    /// <summary>A type written in a comment, read once every name is known.</summary>
    internal string? DocType;

    /// <summary>Token positions found by ReadSignature: the name, the declared type, the header or body.</summary>
    internal int NameAt = -1, TypeStart, TypeEnd, BodyAt = -1, RangeEnd;

    /// <summary>The token that names a member without a unit of its own.</summary>
    internal int StandsAt = -1;

    /// <summary>The name a method gives its receiver: o in func (o *Order) Pay.</summary>
    internal string? ReceiverName;

    /// <summary>Declared type, or what the code was seen to give it.</summary>
    internal Ty? Type => Declared ?? Observed;

    internal void AddMember(Symbol m)
    {
        Members ??= new Dictionary<string, List<Symbol>>(Code.Rules.Comparer);
        if (!Members.TryGetValue(m.Name, out var list)) Members[m.Name] = list = new List<Symbol>(1);
        list.Add(m);
        m.Owner = this;
    }

    public override string ToString() => $"{Kind} {Label}";
}

internal sealed class Parameter
{
    public string? Name;

    /// <summary>What callers write before the argument, where that is part of the function's name.</summary>
    public string? Label;
    public Ty? Declared;
    public Ty? Observed { get => Readers.Note(this, _observed); set => _observed = value; }
    private Ty? _observed;
    public Ty? Next;

    /// <summary>Some call gives it something that is not known, or the function goes where it can be called with anything: as read last, and for good.</summary>
    public bool Open, StaysOpen;
    public bool Optional;
    public bool Rest;

    /// <summary>Token ranges, read once every type is known.</summary>
    public int TypeStart, TypeEnd, DefaultStart, DefaultEnd, PatternStart, PatternEnd, NameAt = -1;
}

/// <summary>What is known about a value: project types, or an outside type with its arguments, or a module.</summary>
internal sealed record Ty
{
    public Symbol[] Of { get; init; } = Array.Empty<Symbol>();
    public string? Name { get; init; }
    public Ty?[] Args { get; init; } = Array.Empty<Ty?>();

    /// <summary>What the parts of a tuple are called, one for each of <see cref="Args"/>: null for one without a name.</summary>
    public string?[]? Names { get; init; }

    /// <summary>The type itself (Order.Create), not a value of it.</summary>
    public bool Static { get; init; }

    /// <summary>Worked out from callers or a guess, so links through it are guesses.</summary>
    public bool Soft { get; init; }

    /// <summary>The object itself (return this, bare new): called on a subclass, it is the subclass.</summary>
    public bool Own { get; init; }

    /// <summary>Certainly not of the project (a module of the language's library, a built-in): none of its members are the project's.</summary>
    public bool Foreign { get; init; }
    /// <summary>All there is to say about the type is here: nothing was left out when it was read, and it was not guessed.</summary>
    public bool Exact { get; init; }

    /// <summary>One of the files of a folder, loaded by a name made when the code runs: nothing is linked to them (Project.Folders.cs).</summary>
    public bool Plug { get; init; }

    /// <summary>Written with a '*'.</summary>
    public bool Pointer { get; init; }
    public CodeFile[]? Module { get; init; }
    public string? Namespace { get; init; }

    /// <summary>A function value's result.</summary>
    public Ty? Result { get; init; }

    /// <summary>The name of a type of the language's own library of which no more is known.</summary>
    public const string Library = "?library";

    public static readonly Ty Outside = new() { Name = "?" };

    /// <summary>Learned for a parameter: not every call is known.</summary>
    public static readonly Ty Unsaid = new() { Name = "?unsaid" };
    public static Ty Named(string name, params Ty?[] args) => new() { Name = name, Args = args };
    public static Ty Tuple(Ty?[] parts, string?[]? names) => new() { Name = "()", Args = parts, Names = names };
    public static Ty Is(Symbol s, bool isStatic = false) => new() { Of = new[] { s }, Static = isStatic, Exact = true };

    public bool InProject => Of.Length > 0 || Module != null || Namespace != null;

    /// <summary>Says something the resolver can follow.</summary>
    public bool Useful => InProject || Args.Any(a => a != null && a.Useful) || Result is { Useful: true };

    /// <summary>Which part of a tuple has that name, or -1: Item1 is the first.</summary>
    public int PartCalled(string name)
    {
        if (!IsTuple || Args.Length < 2 && Names == null) return -1;
        if (Names != null && Array.IndexOf(Names, name) is >= 0 and var at) return at;
        return name.StartsWith("Item", StringComparison.Ordinal) && int.TryParse(name.AsSpan(4), out var n) && n >= 1 && n <= Args.Length ? n - 1 : -1;
    }

    /// <summary>(Order, int), { first = …, second = … }: a value made of parts.</summary>
    public bool IsTuple => Name == "()" && Result == null && Of.Length == 0 && Args.Length > 0;

    /// <summary>An entry of a map, or a map, whose items are entries: it knows what its keys and its values are.</summary>
    public bool IsEntry => IsMap || Args.Length == 2 && Of.Length == 0 && Result == null && Name is "Entry" or "MapEntry" or "KeyValuePair";

    public Ty Vague => Exact ? this with { Exact = false } : this;

    /// <summary>As it could be written: Order, List&lt;Order&gt;.</summary>
    public string Said
    {
        get
        {
            if (Of.Length == 0 && Name == "[]") return (Args.FirstOrDefault()?.Said ?? "?") + "[]";
            var name = Of.Length > 0 ? string.Join("|", Of.Select(o => o.Name).Distinct()) : Name?.TrimStart('?') switch { "#whole" or "#real" or "#number" => "a number", "#text" => "a string", "#char" => "a character", "#bool" => "a bool", var n => n ?? "?" };
            return Args.Length == 0 ? name : name + "<" + string.Join(", ", Args.Select(a => a?.Said ?? "?")) + ">";
        }
    }

    public Ty Instance => Static ? this with { Static = false } : this;

    /// <summary>What a collection or wrapper holds (a map: its values; a Result: its success value).</summary>
    public Ty? Element => ElementOf(0) is { } e ? Of.Length == 0 && Name != null && Holders.Contains(Name) ? e : e.Vague : null;

    private static readonly HashSet<string> Holders = new("[] List IList IEnumerable ICollection IReadOnlyList IReadOnlyCollection HashSet ISet Set Array ArrayList Collection Iterable MutableList MutableSet Sequence Seq Vector Vec VecDeque list set Queue Stack Span ReadOnlySpan Task ValueTask Future Promise Dictionary IDictionary IReadOnlyDictionary Map HashMap MutableMap map".Split(' '), StringComparer.Ordinal);

    private Ty? ElementOf(int depth)
    {
        if (Foreign && Of.Length == 0 && Name is Library or "?") return this; // what a value of the library holds is the library's too
        if (IsTuple && Args.Length > 1) return Args.Aggregate((Ty?)null, Merge)?.Vague;
        if (Args.Length > 0) return Name is "Result" or "Either" && Args.Length == 2 ? (Name == "Result" ? Args[0] : Args[1]) : Args[^1];
        if (Of.Length == 0 || depth > 8) return null; // typedef struct item item: an alias can lead back to itself
        foreach (var s in Of)
        {
            if (s.AliasOf?.ElementOf(depth + 1) is { } e) return e;
            // class Orders : List<Order>
            foreach (var b in s.Bases) if (b.Of.Length == 0 && b.Args.Length > 0) return b.ElementOf(depth + 1);
            if (Iterated(s, 0) is { } item) return item;
        }
        return null;
    }

    private static readonly string[] Iterators = { "makeIterator", "__iter__", "iterator", "GetEnumerator", "iter", "into_iter", "Iterator" };
    private static readonly string[] Steps = { "next", "__next__", "Current", "current" };

    /// <summary>What a loop over a type of the project gets, by what its iterator is declared to give.</summary>
    private static Ty? Iterated(Symbol s, int depth)
    {
        if (depth > 3 || s.Members == null) return null;
        foreach (var name in Iterators)
        {
            if (!s.Members.TryGetValue(name, out var m) || m[0].Role != Role.Callable || m[0].Declared is not { } by) continue;
            if (by.Args.Length > 0)
            {
                var item = by.Args[^1];
                while (item is { Of.Length: 0, Args.Length: 1, Name: "Array" or "[]" or "Slice" or "ArraySlice" }) item = item.Args[0];
                return item?.Instance;
            }
            foreach (var o in by.Of)
                foreach (var step in Steps)
                    if (o.Members != null && o.Members.TryGetValue(step, out var next) && next[0].Declared is { Of.Length: > 0 } one) return one.Instance;
        }
        if (s.OutsideBase && s.Members.TryGetValue("subscript", out var at) && at[0].Declared is { Of.Length: > 0 } held) return held.Instance;
        foreach (var b in s.Bases) foreach (var o in b.Of) if (o != s && Iterated(o, depth + 1) is { } up) return up;
        return null;
    }

    private bool IsMap => Args.Length == 2 && Of.Length == 0 && Name != null
        && (Name.Contains("Dictionary", StringComparison.Ordinal) || Name.EndsWith("Map", StringComparison.Ordinal) || Name.EndsWith("Lookup", StringComparison.Ordinal) || Name.EndsWith("dict", StringComparison.OrdinalIgnoreCase) || Name.EndsWith("map", StringComparison.Ordinal) || Name is "Mapping" or "[]" or "array" or "iterable");

    /// <summary>What a loop or lambda over it gets: an item, or for a map an entry (which still knows both types).</summary>
    public Ty? Each => IsMap ? this with { Static = false, Exact = false } : Element;

    /// <summary>Whether two types say the same in every respect.</summary>
    public static bool Same(Ty? a, Ty? b, int depth = 0)
        => ReferenceEquals(a, b) || a != null && b != null && depth < 8 && a.Name == b.Name && a.Namespace == b.Namespace
            && (a.Static, a.Soft, a.Own, a.Foreign, a.Exact, a.Pointer, a.Plug) == (b.Static, b.Soft, b.Own, b.Foreign, b.Exact, b.Pointer, b.Plug)
            && a.Of.AsSpan().SequenceEqual(b.Of) && (ReferenceEquals(a.Module, b.Module) || a.Module != null && b.Module != null && a.Module.AsSpan().SequenceEqual(b.Module))
            && (ReferenceEquals(a.Names, b.Names) || a.Names != null && b.Names != null && a.Names.AsSpan().SequenceEqual(b.Names))
            && Same(a.Result, b.Result, depth + 1) && a.Args.Length == b.Args.Length && a.Args.Zip(b.Args).All(x => Same(x.First, x.Second, depth + 1));

    public static Ty? Merge(Ty? a, Ty? b)
        => MergeCore(a, b) is { } both && a != null && b != null && both.Exact && !(a.Exact && b.Exact && a.Said == b.Said) ? both with { Exact = false } : MergeCore(a, b);

    private static Ty? MergeCore(Ty? a, Ty? b)
    {
        if (a == null || ReferenceEquals(a, Outside) && b != null) return b;
        if (b == null || ReferenceEquals(a, b)) return a;
        if (a.Plug != b.Plug && a.Useful && b.Useful) return a.Plug ? b : a;
        if (a.Of.Length > 0 && b.Of.Length > 0)
        {
            var all = a.Of.Union(b.Of).ToArray();
            if (all.Length == a.Of.Length) return a.Soft && !b.Soft && b.Of.Length == all.Length ? a with { Soft = false } : a; // a guess at two is not settled by one
            return all.Length > 4 ? a : a with { Of = all, Soft = a.Soft || b.Soft };
        }
        if (a.Useful) return a.Name == "()" && a.Of.Length == 0 && b is { Of.Length: > 0, Static: false } ? b : a; // an order, or a function: more likely used as the order
        if (b.Useful) return b;
        return a.Foreign && !b.Foreign ? a with { Foreign = false } : a;
    }
}

/// <summary>Which learned types the unit being read depends on: it need not be read again while those stay the same.</summary>
internal static class Readers
{
    [ThreadStatic] internal static HashSet<object>? Current;

    public static Ty? Note(object of, Ty? type)
    {
        Current?.Add(of);
        return type;
    }
}

/// <summary>What going over some code brought up, in order.</summary>
internal sealed class Findings
{
    public readonly List<CodeLink> Uses = new();
    public readonly List<LooseName> Loose = new();
    public readonly List<Call> Calls = new(), Misfits = new();
    public readonly List<Absent> Absent = new();
    public readonly List<Passed> Passed = new();

    /// <summary>Types that values and parameters without a declared one were given.</summary>
    public readonly List<(Symbol? Of, Parameter? Parameter, Ty Type)> Learned = new();
}

/// <summary>A name brought in by an import statement.</summary>
internal sealed class Import
{
    /// <summary>A quoted path ("./order"), or null when the path is made of names.</summary>
    public string? Path;
    public string[] Names = Array.Empty<string>();

    /// <summary>The name taken out of the file; null for the module itself.</summary>
    public string? Member;

    /// <summary>import * as orders: the file itself, even when it has a main export.</summary>
    public bool Whole;

    /// <summary>import Order from './order': the file's main export.</summary>
    public bool Default;

    /// <summary>The scripts a page loads together with this one: what they pass on themselves does not count.</summary>
    public bool Beside;

    public Found? Resolved;
    public bool Busy;
}

/// <summary>The answer to "what does this name mean here?".</summary>
internal sealed class Found
{
    public List<Symbol> Symbols = new();
    public Ty? Value;
    public bool Sure = true;
    public string Why = "";

    /// <summary>The name is known to come from outside the project.</summary>
    public bool Outside;

    /// <summary>And surely so: nothing in the project is called like the module it comes from, or it is the language's own.</summary>
    public bool Certain;
    public static readonly Found External = new() { Outside = true, Value = Ty.Outside };
}

internal sealed class CodeFile
{
    public string Path = "";
    public string Folder = "";
    public string Stem = "";
    public ParsedFile Parsed = null!;
    public ResolveRules Rules = null!;
    public CodeTokens Reader = null!;
    public Tok[] T = Array.Empty<Tok>();

    /// <summary>For the code in a page: the page.</summary>
    public Page? Page;

    /// <summary>For each line, the innermost unit that holds it.</summary>
    public ParsedUnit[] UnitAt = Array.Empty<ParsedUnit>();
    public readonly Dictionary<ParsedUnit, List<(int Start, int End)>> Ranges = new();
    public readonly Dictionary<ParsedUnit, Symbol> SymbolOf = new();
    public readonly Dictionary<ParsedUnit, string> NamespaceOf = new();

    /// <summary>Tokens whose meaning is certain: a sure link, a local variable, or a member of an outside type.</summary>
    public bool[] Settled = Array.Empty<bool>();

    /// <summary>The local variables and parameters of each unit.</summary>
    public readonly Dictionary<ParsedUnit, HashSet<string>> Locals = new();

    /// <summary>Tokens that declare a name, so are not uses of it.</summary>
    public readonly HashSet<int> Declares = new();

    /// <summary>Words that callers write before an argument, where they are declared: they name nothing by themselves.</summary>
    public readonly HashSet<int> Labels = new();

    /// <summary>The tags in it: &lt;OrderCard total={5}&gt;.</summary>
    public readonly List<Tag> Tags = new();

    /// <summary>Where the element that starts at a '&lt;' ends.</summary>
    public readonly Dictionary<int, int> Elements = new();

    /// <summary>Words that name an attribute or an element of a page, and nothing of the code.</summary>
    public readonly HashSet<int> Keys = new();

    /// <summary>For the template of an Angular component: the file and the class it belongs to.</summary>
    public (CodeFile File, ParsedUnit Class)? Home;
    public Symbol? Component => Home is { } h ? h.File.SymbolOf.GetValueOrDefault(h.Class) : null;

    /// <summary>Where the code of a component's template starts among the tokens.</summary>
    public int TemplateAt = int.MaxValue;

    /// <summary>&lt;script setup&gt;: the template sees what the script declares.</summary>
    public bool IsSetup;

    /// <summary>The types of objects that are written out, by their '{': what a function returns, the options of a component.</summary>
    public readonly Dictionary<int, Symbol> Made = new();

    /// <summary>The stores of Pinia, by the '{' of their options.</summary>
    public readonly Dictionary<int, Symbol> Stores = new();

    /// <summary>Options for components to take in, by name; "default" for the file's main export.</summary>
    public readonly Dictionary<string, Symbol> Mixins = new();

    /// <summary>The names of objects whose members a component has too.</summary>
    public readonly List<(Symbol Own, int At)> Extends = new();

    /// <summary>The members among them that have no unit of their own.</summary>
    public readonly Dictionary<int, Symbol> Small = new();

    /// <summary>Import statements: only their imported names are uses.</summary>
    public readonly Dictionary<int, int> ImportSpans = new();
    public string Namespace = "";
    public readonly Dictionary<string, Import> Imports = new();
    public readonly List<Import> Opened = new();
    public readonly List<(int At, Import Import)> ImportUses = new();

    /// <summary>What this file imports for all files of its project (global using): by the name it gets, or null for a whole namespace.</summary>
    public readonly List<(string? Name, Import Import)> ForAll = new();

    /// <summary>Each line that brings in names: the name, or null when it opens a whole namespace or file (and which namespace).</summary>
    public readonly List<(int Line, string? Name, string? Namespace)> ImportNames = new();

    /// <summary>First and last line of each import statement.</summary>
    public readonly List<(int From, int To)> ImportBlocks = new();
    public Symbol? Default;
    public readonly Dictionary<string, List<Symbol>> Top = new();
}

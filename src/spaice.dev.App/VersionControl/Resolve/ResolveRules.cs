using VersionControl.Syntax.Grammar;

namespace VersionControl.Resolve;

/// <summary>Where a declaration writes its type.</summary>
public enum TypePlace
{
    /// <summary>The language has no declared types (types come from assignments, callers and doc comments).</summary>
    None,
    /// <summary>Order order</summary>
    Before,
    /// <summary>order: Order</summary>
    After,
    /// <summary>order Order</summary>
    Space,
}

/// <summary>
/// What the resolver has to know about a language, read from the &lt;?resolve …?&gt; instructions at the top
/// of its outline grammar. The engine itself knows no language: a new one needs only these lines.
///
///   &lt;?resolve types class struct?&gt;        unit kinds that are types (they have members)
///   &lt;?resolve opens impl extension?&gt;      kinds that add members to a type declared elsewhere
///   &lt;?resolve scopes namespace?&gt;          kinds that only group names
///   &lt;?resolve values field variable?&gt;     kinds that hold a value; every other kind is callable
///   &lt;?resolve enums enum?&gt;                kinds whose body lists constants
///   &lt;?resolve embeds embed?&gt;              kinds that name a base type
///   &lt;?resolve aliases typedef?&gt;           kinds that give another type a new name
///   &lt;?resolve typed before?&gt;              before | after : | space | none (see TypePlace)
///   &lt;?resolve returns : -&gt;?&gt;               what comes before a return type written after the parameters
///   &lt;?resolve generics &lt; &gt;?&gt;               type argument brackets
///   &lt;?resolve member . ?.?&gt;               member access operators
///   &lt;?resolve self this?&gt;  &lt;?resolve super base?&gt;
///   &lt;?resolve implicit-self?&gt;             members can be used without self
///   &lt;?resolve assigned-fields?&gt;           self.x = … declares a field
///   &lt;?resolve sigil $?&gt;                   variables are written $x
///   &lt;?resolve declare let const?&gt;         words that declare a variable
///   &lt;?resolve assign = local?&gt;            operators that assign; "local": a plain assignment declares
///   &lt;?resolve new new?&gt;                   words that construct: new Order()
///   &lt;?resolve construct call literal .new?&gt;  Order(…), Order{…}, Order.new(…)
///   &lt;?resolve constructors __init__?&gt;     names of constructor members
///   &lt;?resolve inherit : extends (?&gt;       what introduces base types in a type's header
///   &lt;?resolve mixin include use?&gt;         statements in a type's body that add a base type
///   &lt;?resolve import import from use?&gt;    statements that bring names in
///   &lt;?resolve require require?&gt;           functions that return a module
///   &lt;?resolve include #include?&gt;          lines (skipped by the lexer) that name an included file
///   &lt;?resolve package package?&gt;           statement naming the file's namespace
///   &lt;?resolve modules file | folder | names | global?&gt;  what an import names; what is visible without one
///   &lt;?resolve functions function def?&gt;    words that start a nested or anonymous function
///   &lt;?resolve lambda =&gt; -&gt; pipes braces?&gt;    lambda forms
///   &lt;?resolve it it $0 _?&gt;                a lambda's unnamed parameter
///   &lt;?resolve trailing-block?&gt;            xs.each { … } passes the block to the call
///   &lt;?resolve for for foreach?&gt;  &lt;?resolve in in of?&gt;   loops, and what comes before the collection
///   &lt;?resolve cast as?&gt;  &lt;?resolve test is instanceof?&gt;
///   &lt;?resolve lines?&gt;                     a line break ends a statement
///   &lt;?resolve implicit-return?&gt;           the last expression is the result
///   &lt;?resolve commands?&gt;                  only the first word of a command is a name (shells)
///   &lt;?resolve deref?&gt;                     members of Box&lt;T&gt; include T's
///   &lt;?resolve type-brackets?&gt;             [Order] names a type (PowerShell)
///   &lt;?resolve receiver group | dot | this?&gt;  func (o *Order) Pay, fun Order.pay, Pay(this Order o)
///   &lt;?resolve hole ${ }?&gt;                 code inside a string; hole-prefix $ limits it to prefixed strings
///   &lt;?resolve hole-name $?&gt;               a bare name inside a string
///   &lt;?resolve code-in DollarQuoted?&gt;      tokens whose text is code
///   &lt;?resolve wraps setmetatable?&gt;        functions that return their last argument
///   &lt;?resolve attribute-suffix Attribute?&gt;
///   &lt;?resolve family javascript?&gt;         languages that see each other's names
///   &lt;?resolve exports module.exports exports default return?&gt;   how a file names what it gives out
///   &lt;?resolve prototype prototype?&gt;     Order.prototype.pay = … adds a member
///   &lt;?resolve hoist Companion?&gt;         a nested type whose members are used as the outer type's
///   &lt;?resolve plain-quotes '?&gt;         strings in these quotes hold no code
///   &lt;?resolve wrappers Optional?&gt;      generic types that stand for what they hold
///   &lt;?resolve open-enums?&gt;             an enum's constants are used without its name (C)
///   &lt;?resolve doc-types?&gt;               @typedef comments declare types
///   &lt;?resolve open-blocks?&gt;             a block can run with another object as self, so a bare name may be its member
///   &lt;?resolve passes 6?&gt;                 go over the code this often to learn types (3 when not said), and on until it is settled what callers give
///   &lt;?resolve built-in print len?&gt;      names the language itself provides: without a declaration in sight they mean nothing of the project
///   &lt;?resolve library os java?&gt;         modules that come with the language (the first part of an import)
///   &lt;?resolve gives string.trim,lower=string open=file?&gt;  what library members and functions give back:
///                                            a type's name, X[] (many of them), = (the same again), * (an item)
///   &lt;?resolve extra-arguments?&gt;         more arguments than parameters are no mistake
///   &lt;?resolve numbers int long double?&gt;   the language's types for numbers; reals: those with a fraction; also texts, chars, bools
///   &lt;?resolve any-type object?&gt;          a parameter of this type takes anything
///   &lt;?resolve fits int=long,double List=IEnumerable?&gt;   what a value is taken for besides its own type
///   &lt;?resolve same-type Int32=int?&gt;       two names of one type
///   &lt;?resolve structural interface?&gt;     what has the members of one of these is one (all: every kind)
///   &lt;?resolve open-types trait?&gt;         these can be carried out for a library's type too
///   &lt;?resolve seals-basics?&gt;            nothing else is a number or a string, or turns into one by itself
///   &lt;?resolve joins?&gt;                   "total: " + 3 is a string
///   &lt;?resolve narrows?&gt;                 after 'if (x is Order)' x is an Order; number-enums: enum values are numbers;
///                                        implicits: conversions can be declared anywhere
///   &lt;?resolve types-by-arity?&gt;          Option and Option&lt;T&gt; are two types
///   &lt;?resolve partial-names?&gt;           an argument can be named by the start of its name
///   &lt;?resolve styles?&gt;                 a style sheet: its units are used by the classes, ids and names in their selectors
///   &lt;?resolve markup?&gt;                 pages: elements that load files, use classes and hold code (see &lt;?template?&gt; and &lt;?embed?&gt;)
///   &lt;?resolve with css javascript?&gt;    families of other languages that its files have links to
///   &lt;?resolve words var yield?&gt;           words that are never names (besides the grammar's keyword rule)
///   &lt;?resolve words-before from file?&gt;   words that are names unless another word follows: from x in list, but from.Total
///   &lt;?resolve platform jvm?&gt;            languages that can use each other's types where they share a package
/// </summary>
public sealed class ResolveRules
{
    private readonly Dictionary<string, List<string>> _settings = new(StringComparer.Ordinal);

    public string Language { get; }
    public string Family { get; }

    /// <summary>platform jvm: what compiles together with other languages of the same platform; null when nothing does.</summary>
    public string? Platform { get; }
    public TypePlace Typed { get; }
    public string Annotation { get; } = ":";
    public string GenericOpen { get; } = "<";
    public string GenericClose { get; } = ">";
    public StringComparer Comparer { get; }

    public IReadOnlySet<string> Types { get; }
    public IReadOnlySet<string> Opens { get; }
    public IReadOnlySet<string> Scopes { get; }
    public IReadOnlySet<string> Values { get; }
    public IReadOnlySet<string> Enums { get; }
    public IReadOnlySet<string> Embeds { get; }
    public IReadOnlySet<string> Aliases { get; }
    public IReadOnlySet<string> Returns { get; }
    public IReadOnlySet<string> Member { get; }
    public IReadOnlySet<string> Self { get; }
    public IReadOnlySet<string> Super { get; }
    public IReadOnlySet<string> Declare { get; }
    public IReadOnlySet<string> Assign { get; }
    public IReadOnlySet<string> New { get; }
    public IReadOnlySet<string> Constructors { get; }
    public IReadOnlySet<string> Inherit { get; }
    public IReadOnlySet<string> Mixin { get; }
    public IReadOnlySet<string> Import { get; }
    public IReadOnlySet<string> Require { get; }
    public IReadOnlySet<string> Include { get; }
    public IReadOnlySet<string> Package { get; }
    public IReadOnlySet<string> Functions { get; }
    public IReadOnlySet<string> Lambda { get; }
    public IReadOnlySet<string> It { get; }
    public IReadOnlySet<string> For { get; }
    public IReadOnlySet<string> In { get; }
    public IReadOnlySet<string> Cast { get; }
    public IReadOnlySet<string> Test { get; }
    public IReadOnlySet<string> Receiver { get; }
    public IReadOnlySet<string> Wraps { get; }
    public IReadOnlySet<string> CodeIn { get; }
    public IReadOnlySet<string> Exports { get; }
    public IReadOnlySet<string> Prototype { get; }
    public IReadOnlySet<string> Words { get; }

    /// <summary>words-before from: a keyword only where another word follows it, and a name like any other elsewhere.</summary>
    public IReadOnlySet<string> WordsBefore { get; }
    public IReadOnlyList<(string Open, string Close)> Holes { get; }
    public IReadOnlyList<string> HoleNames { get; }
    public IReadOnlySet<string> Hoist { get; }
    public IReadOnlySet<string> Wrappers { get; }

    /// <summary>built-in print len: names the language provides without an import.</summary>
    public IReadOnlySet<string> BuiltIns { get; }

    /// <summary>library os java: modules that come with the language, by the first part of their name.</summary>
    public IReadOnlySet<string> Library { get; }

    /// <summary>gives string.trim=string: what a member of a library type, or a built-in function, gives back.</summary>
    public IReadOnlyDictionary<string, string> Gives { get; }
    /// <summary>passes 7: how often the code is gone over to learn types; more when nothing declares them.</summary>
    public int Passes { get; }
    /// <summary>A block can run with another object as self (Kotlin), so a bare name may be any type's member.</summary>
    public bool OpenBlocks { get; }
    public bool DocTypes { get; }
    public bool OpenEnums { get; }
    public IReadOnlySet<string> PlainQuotes { get; }
    public string? HolePrefix { get; }
    public string? Sigil { get; }
    public string? AttributeSuffix { get; }

    public bool ImplicitSelf { get; }
    public bool AssignedFields { get; }
    public bool AssignDeclares { get; }
    public bool ConstructCall { get; }
    public bool ConstructLiteral { get; }
    public IReadOnlySet<string> ConstructMethods { get; }
    public bool TrailingBlock { get; }

    /// <summary>a plus b calls a method without a dot.</summary>
    public bool Infix { get; }

    /// <summary>x match { case Paid(on) => … }: patterns take values apart.</summary>
    public bool Matches { get; }

    /// <summary>Names are columns of the tables a statement reads.</summary>
    public bool Tables { get; }

    /// <summary>What joins a function's name and the class it is for: R's print.order.</summary>
    public string? Dispatch { get; }

    /// <summary>What can stand between the parts of a declared name: Order.total, Order::total. R and Bash names have dots and colons of their own.</summary>
    internal char[] Qualifiers { get; }

    /// <summary>.paid stands for a member of the type expected there.</summary>
    public bool LeadingDot { get; }

    /// <summary>The words before arguments are part of a function's name: pay(with:) and pay(by:) are two functions.</summary>
    public bool Labels { get; }
    public bool LineEnds { get; }
    public bool ImplicitReturn { get; }
    public bool Commands { get; }
    public bool Deref { get; }
    public bool TypeBrackets { get; }

    /// <summary>An import names a file (JavaScript, Python).</summary>
    public bool FileModules { get; }

    /// <summary>An import names a folder, and files in one folder see each other (Go).</summary>
    public bool FolderModules { get; }

    /// <summary>A generic type of the library may offer the members of what it holds: Partial&lt;Order&gt;, Box&lt;Order&gt;, but not List&lt;Order&gt; in Java.</summary>
    public bool SeesThrough => Deref || LeadingDot || FileModules && Typed != TypePlace.Before;

    /// <summary>pay(total = 1) names an argument; elsewhere it is an assignment.</summary>
    public bool NamedByEquals => AssignDeclares || Functions.Contains("fun") || Matches && GenericOpen == "[" || Functions.Contains("function") && Assign.Contains("<-");

    /// <summary>Arguments beyond the parameters are no mistake: JavaScript, Lua, PHP.</summary>
    public bool ExtraArguments { get; }

    // ---- which values a parameter takes (TypeRules)

    /// <summary>The language's own types that are understood completely: two of them that do not fit are a mistake.</summary>
    public IReadOnlySet<string> Closed { get; }
    public IReadOnlySet<string> AnyType { get; }

    /// <summary>These, and all they are taken for: a type of the project that builds on nothing outside is none of them.</summary>
    public IReadOnlySet<string> Named { get; }
    public IReadOnlySet<string> Numbers { get; }
    public IReadOnlySet<string> Reals { get; }
    public IReadOnlySet<string> Chars { get; }
    public IReadOnlySet<string> Bools { get; }
    public IReadOnlyList<string> Texts { get; }

    /// <summary>fits int=long,double: a value of the first is taken where one of the others is asked for.</summary>
    public IReadOnlyDictionary<string, string[]> Fits { get; }
    public IReadOnlyDictionary<string, string> SameType { get; }

    /// <summary>Kinds that whatever has their members is one of: Go's interfaces; all for every type.</summary>
    public IReadOnlySet<string> Structural { get; }

    /// <summary>Kinds that can be carried out for any type, also a library's: Rust's traits, Swift's protocols.</summary>
    public IReadOnlySet<string> OpenTypes { get; }

    /// <summary>What only collections are taken for: IEnumerable, not IComparable.</summary>
    public IReadOnlySet<string> Collections { get; }

    /// <summary>Nothing can build on the language's numbers and strings, or turn into one by itself.</summary>
    public bool SealsBasics { get; }

    /// <summary>"total: " + 3 is a string.</summary>
    public bool Joins { get; }

    /// <summary>After a test the variable has the type tested for.</summary>
    public bool Narrows { get; }

    /// <summary>An enum value is a number as well: C, C++, TypeScript.</summary>
    public bool OpenEnumTypes { get; }

    /// <summary>Conversions can be declared anywhere: Scala.</summary>
    public bool HasImplicits { get; }
    public bool ChecksTypes => Closed.Count > 0;

    /// <summary>Option and Option&lt;T&gt; are two types: C#.</summary>
    public bool TypesByArity { get; }

    /// <summary>(string Name, int Count): the parts of a tuple can have names. C#.</summary>
    public bool NamesParts => TypesByArity;

    /// <summary>What the parts of a tuple are called: first, second; _1, _2.</summary>
    public List<string> Parts { get; }

    /// <summary>What an entry of a map calls its key and its value.</summary>
    public List<string> Entry { get; }

    /// <summary>Types of the library that are tuples: Pair, std::tuple.</summary>
    public IReadOnlySet<string> Tuples { get; }

    /// <summary>Types of the library that are functions: for each, which of its type arguments it takes ('*' for a list of them) and which it gives.</summary>
    public IReadOnlyDictionary<string, (string Takes, int Gives)> FunctionTypes { get; }

    /// <summary>callable(Order): Bill, Fn(Order) -> Bill: names of function types that are followed by what they take.</summary>
    public IReadOnlySet<string> WrittenFunctions { get; }

    /// <summary>Methods that call a function: owed.apply(bill).</summary>
    public IReadOnlySet<string> Calls { get; }

    /// <summary>How the parts of a value are named in a pattern, Paid(bill: …): bare (a plain name is bound), typed (Order found, var found), or null.</summary>
    public string? Patterns { get; }

    /// <summary>The first item of a list is number one.</summary>
    public bool CountsFromOne { get; }

    /// <summary>An argument can be named by the start of its name: R.</summary>
    public bool PartialNames { get; }

    /// <summary>Everything in the project is visible without an import (C#, Swift, C with headers).</summary>
    public bool GlobalNames { get; }

    /// <summary>modules names: a name of another namespace is only seen where an import opens it or names it.</summary>
    public bool OpensNames { get; }

    /// <summary>A style sheet.</summary>
    public bool Styles { get; }

    /// <summary>HTML and the like.</summary>
    public bool Markup { get; }

    /// <summary>The families of other languages its files have links to.</summary>
    public IReadOnlySet<string> With { get; }

    /// <summary>False when the grammar has no &lt;?resolve?&gt; lines: its files are left out of the map.</summary>
    public bool Any => _settings.Count > 0;

    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        "types", "opens", "scopes", "values", "enums", "embeds", "aliases", "typed", "returns", "generics", "member", "self", "super",
        "implicit-self", "assigned-fields", "sigil", "declare", "assign", "new", "construct", "constructors", "inherit",
        "mixin", "import", "require", "include", "package", "modules", "functions", "lambda", "it", "leading-dot", "infix", "matches", "tables", "labels", "dispatch", "trailing-block", "for", "in", "cast",
        "test", "lines", "implicit-return", "commands", "deref", "type-brackets", "receiver", "hole", "hole-prefix",
        "hole-name", "code-in", "wraps", "attribute-suffix", "family", "platform", "words", "words-before",
        "exports", "prototype", "hoist", "plain-quotes", "wrappers", "open-enums", "doc-types", "passes", "open-blocks", "built-in", "library", "gives", "extra-arguments", "partial-names", "types-by-arity",
        "parts", "entry", "tuples", "function-types", "written-functions", "calls", "from-one", "patterns",
        "any-type", "numbers", "reals", "chars", "bools", "texts", "fits", "same-type", "structural", "open-types", "narrows", "joins", "seals-basics", "number-enums", "implicits", "styles", "markup", "with",
    };

    public ResolveRules(string language, OutlineGrammar grammar)
    {
        Language = language;
        var g = grammar.Source;
        Comparer = g.Setting("case-insensitive") != null ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var holes = new List<(string, string)>();
        foreach (var line in g.Settings("resolve"))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (!Known.Contains(parts[0])) throw new EbnfException($"<?resolve {parts[0]}?> is not known (known: {string.Join(", ", Known.OrderBy(k => k))})");
            if (parts[0] == "hole")
            {
                if (parts.Length != 3) throw new EbnfException("<?resolve hole?> needs an opener and a closer, e.g. <?resolve hole ${ }?>");
                holes.Add((parts[1], parts[2]));
            }
            if (!_settings.TryGetValue(parts[0], out var list)) _settings[parts[0]] = list = new List<string>();
            list.AddRange(parts.Skip(1));
        }
        Holes = holes;
        HoleNames = List("hole-name");
        Family = First("family") ?? language;
        Platform = First("platform");
        var typed = List("typed");
        Typed = typed.FirstOrDefault() switch
        {
            null or "none" => TypePlace.None,
            "before" => TypePlace.Before,
            "after" => TypePlace.After,
            "space" => TypePlace.Space,
            var other => throw new EbnfException($"<?resolve typed {other}?> is not known (known: before, after, space, none)"),
        };
        if (typed.Count > 1) Annotation = typed[1];
        var generics = List("generics");
        if (generics.Count == 2) (GenericOpen, GenericClose) = (generics[0], generics[1]);

        Types = Set("types"); Opens = Set("opens"); Scopes = Set("scopes"); Values = Set("values"); Enums = Set("enums");
        Embeds = Set("embeds"); Aliases = Set("aliases"); Returns = Set("returns"); Member = Set("member"); Self = Set("self");
        Super = Set("super"); Declare = Set("declare"); New = Set("new"); Constructors = Set("constructors"); Inherit = Set("inherit");
        Mixin = Set("mixin"); Import = Set("import"); Require = Set("require"); Include = Set("include"); Package = Set("package");
        Functions = Set("functions"); Lambda = Set("lambda"); It = Set("it"); For = Set("for"); In = Set("in"); Cast = Set("cast");
        Test = Set("test"); Receiver = Set("receiver"); Wraps = Set("wraps"); CodeIn = Set("code-in");
        Hoist = Set("hoist"); Wrappers = Set("wrappers"); DocTypes = Has("doc-types"); OpenBlocks = Has("open-blocks"); Passes = First("passes") is { } passes ? int.Parse(passes, System.Globalization.CultureInfo.InvariantCulture) : 0; OpenEnums = Has("open-enums"); PlainQuotes = Set("plain-quotes"); Exports = Set("exports"); Prototype = Set("prototype");
        Assign = Set("assign", "local");
        AssignDeclares = List("assign").Contains("local");
        var construct = List("construct");
        ConstructCall = construct.Contains("call");
        ConstructLiteral = construct.Contains("literal");
        ConstructMethods = construct.Where(c => c.StartsWith('.')).Select(c => c[1..]).ToHashSet(Comparer);
        var modules = List("modules");
        FileModules = modules.Contains("file");
        FolderModules = modules.Contains("folder");
        GlobalNames = modules.Contains("global");
        OpensNames = modules.Contains("names");
        ImplicitSelf = Has("implicit-self"); AssignedFields = Has("assigned-fields"); TrailingBlock = Has("trailing-block"); LeadingDot = Has("leading-dot"); Tables = Has("tables"); Infix = Has("infix"); Matches = Has("matches"); Dispatch = Set("dispatch").FirstOrDefault();
        Qualifiers = new[] { '.', ':', '\\', '#' }.Where(c => c is '\\' or '#' || Member.Any(m => m.Contains(c) && !(c == ':' && m.StartsWith("::") && Member.Contains("@")))).ToArray(); Labels = Has("labels");
        LineEnds = Has("lines"); ImplicitReturn = Has("implicit-return"); Commands = Has("commands");
        Deref = Has("deref"); TypeBrackets = Has("type-brackets");
        HolePrefix = First("hole-prefix"); Sigil = First("sigil"); AttributeSuffix = First("attribute-suffix");

        Styles = Has("styles"); Markup = Has("markup"); With = Set("with");
        ExtraArguments = Has("extra-arguments"); PartialNames = Has("partial-names"); TypesByArity = Has("types-by-arity");
        AnyType = Set("any-type"); Numbers = Set("numbers"); Reals = Set("reals"); Chars = Set("chars"); Bools = Set("bools"); Texts = List("texts");
        Structural = Set("structural"); OpenTypes = Set("open-types"); Narrows = Has("narrows"); OpenEnumTypes = Has("number-enums"); HasImplicits = Has("implicits");
        SameType = Pairs("same-type").ToDictionary(p => p.Name, p => p.To[0], StringComparer.Ordinal);
        Fits = Pairs("fits").GroupBy(p => p.Name).ToDictionary(p => p.Key, p => p.SelectMany(x => x.To).ToArray(), StringComparer.Ordinal);
        Closed = Numbers.Concat(Chars).Concat(Bools).Concat(Texts).Concat(Fits.Keys).ToHashSet(StringComparer.Ordinal);
        Named = Closed.Concat(Fits.Values.SelectMany(x => x)).Except(AnyType).ToHashSet(StringComparer.Ordinal);
        Joins = Has("joins"); SealsBasics = Has("seals-basics");
        bool Single(string n) => Numbers.Contains(n) || Texts.Contains(n) || Chars.Contains(n) || Bools.Contains(n);
        Collections = Fits.Where(f => !Single(f.Key)).SelectMany(f => f.Value).Except(Fits.Where(f => Single(f.Key)).SelectMany(f => f.Value)).Except(AnyType).ToHashSet(StringComparer.Ordinal);
        Parts = List("parts"); Entry = List("entry"); Tuples = Set("tuples"); WrittenFunctions = Set("written-functions"); Calls = Set("calls"); CountsFromOne = Has("from-one");
        // Function=1:2 takes its first type argument and gives its second, Supplier=:1 takes nothing.
        FunctionTypes = Pairs("function-types").ToDictionary(p => p.Name, p => (p.To[0].Split(':')[0], p.To[0].Split(':') is [_, { Length: > 0 } gives] ? int.Parse(gives, System.Globalization.CultureInfo.InvariantCulture) : 0), StringComparer.Ordinal);
        Patterns = First("patterns");
        BuiltIns = Set("built-in"); Library = Set("library");
        var gives = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var g1 in List("gives"))
        {
            // string.trim,lower=string
            var eq = g1.IndexOf('=');
            if (eq < 1 || eq == g1.Length - 1) throw new EbnfException($"<?resolve gives {g1}?> needs names, '=' and a type, e.g. string.trim,lower=string");
            var names = g1[..eq].Split(',', StringSplitOptions.RemoveEmptyEntries);
            var dot = names[0].LastIndexOf('.');
            for (var k = 0; k < names.Length; k++) gives[k == 0 || dot < 0 ? names[k] : names[0][..(dot + 1)] + names[k]] = g1[(eq + 1)..];
        }
        Gives = gives;

        // The grammar's own keyword production, plus any words named here.
        var words = new HashSet<string>(List("words"), Comparer);
        var keyword = g.Syntax.FirstOrDefault(p => p.Name is "keyword" or "reserved_word" or "Keyword");
        if (keyword != null) Collect(keyword.Body, words);
        WordsBefore = Set("words-before");
        words.UnionWith(WordsBefore);
        Words = words;
    }

    private static void Collect(Expr e, HashSet<string> into)
    {
        switch (e)
        {
            case Literal l: into.Add(l.Value); break;
            case Choice c: foreach (var a in c.Alternatives) Collect(a, into); break;
            case Seq { Items.Count: 1 } s: Collect(s.Items[0], into); break;
        }
    }

    private IEnumerable<(string Name, string[] To)> Pairs(string key)
    {
        foreach (var pair in List(key))
        {
            var eq = pair.IndexOf('=');
            if (eq < 1 || eq == pair.Length - 1) throw new EbnfException($"<?resolve {key} {pair}?> needs a name, '=' and one or more names, e.g. int=long,double");
            yield return (pair[..eq], pair[(eq + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries));
        }
    }

    private bool Has(string key) => _settings.ContainsKey(key);
    private List<string> List(string key) => _settings.TryGetValue(key, out var l) ? l : new List<string>();
    private string? First(string key) => List(key).FirstOrDefault();
    private HashSet<string> Set(string key, string? except = null) => List(key).Where(x => x != except).ToHashSet(Comparer);
}

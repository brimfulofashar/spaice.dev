using VersionControl.Git;
using VersionControl.Resolve;
using VersionControl.Syntax;

namespace ChangeGraph.Tests;

/// <summary>A link is only sure when the name is in scope: the same name elsewhere is no proof.</summary>
public static partial class Tests
{
    private static string Text(params string[] lines) => string.Join("\n", lines) + "\n";

    public static void ANamespaceMeansTheOneOfItsOwnLanguage()
    {
        var java = ("j/shop/Order.java", Text("package shop.orders;", "", "public class Order {", "    public void refund() {}", "}"));
        var kotlin = ("k/Order.kt", Text("package shop.orders", "", "class Order {", "    fun refund() {}", "}"));
        var use = ("k/Use.kt", Text("package shop.billing", "", "import shop.orders.*", "", "fun run(o: Order) {", "    o.refund()", "}"));
        var map = MapOf(java, kotlin, use);
        Check.Equal("k/Order.kt", string.Join(" ", map.Links.Where(l => l.FromFile == "k/Use.kt").Select(l => l.To.File).Distinct()), "Kotlin's own, though Java comes first");

        map = MapOf(java, ("k/Bag.kt", Text("package shop.orders", "", "class Bag")), use);
        Check.Equal("Order.refund", Uses(map, "k/Use.kt", 6), "Kotlin sees Java's, as they compile together");

        map = MapOf(("a/Order.cs", Text("namespace Shop.Orders;", "", "public class Rush { public void Pay() { } }")),
            ("b/Bag.php", Text("<?php", "namespace Shop\\Orders;", "", "class Bag {}")),
            ("b/use.php", Text("<?php", "namespace Shop\\Billing;", "", "function run() {", "    new \\Shop\\Orders\\Rush();", "    new \\Shop\\Orders\\Bag();", "}")));
        Check.Equal("b/Bag.php", string.Join(" ", map.Links.Where(l => l.FromFile == "b/use.php").Select(l => l.To.File).Distinct()), "PHP does not see C#");
    }

    public static void ATypeThatNothingOpensIsAGuess()
    {
        var user = ("App/Models/User.cs", Text("namespace App.Models;", "", "public class User", "{", "    public string Id;", "}"));
        string Controller(string open) => Text(open + "namespace App.Web;", "", "public class Home : Controller", "{", "    void Run() { User.Find(1); }", "    int Of(User u) => u.Id;", "}");
        var map = MapOf(user, ("App/Web/Home.cs", Controller("")));
        Check.Equal("User?", Uses(map, "App/Web/Home.cs", 5), "the framework's User is likelier");
        Check.Equal("User.Id?, User?", Uses(map, "App/Web/Home.cs", 6), "and what it has is as uncertain");
        Check.True(map.Loose.Any(l => l.FromFile == "App/Web/Home.cs" && l.Name == "User"), "a recording still takes it for possible");

        foreach (var (what, files) in new (string, (string, string)[])[]
        {
            ("using", new[] { ("App/Web/Home.cs", Controller("using App.Models; ")) }),
            ("global using", new[] { ("App/Web/Home.cs", Controller("")), ("App/Usings.cs", Text("global using App.Models;")) }),
            ("the project file", new[] { ("App/Web/Home.cs", Controller("")), ("App/App.csproj", "<Project>\n<ItemGroup><Using Include=\"System.Text;App.Models\" /></ItemGroup>\n</Project>\n") }),
            ("Directory.Build.props", new[] { ("App/Web/Home.cs", Controller("")), ("App/App.csproj", "<Project />\n"), ("Directory.Build.props", "<Project><ItemGroup><Using Include='App.Models'/></ItemGroup></Project>\n") }),
        })
        {
            map = MapOf(files.Prepend(user).ToArray());
            Check.Equal("User, User.Id", Uses(map, "App/Web/Home.cs", 6), what);
        }

        map = MapOf(user, ("Web/Home.cs", Controller("")), ("App/App.csproj", "<Project />\n"), ("Web/Web.csproj", "<Project />\n"), ("App/Usings.cs", Text("global using App.Models;")));
        Check.Equal("User?", Uses(map, "Web/Home.cs", 5), "a global using is for its own project");
        map = MapOf(user, ("App/Web/Home.cs", Controller("")), ("App/App.csproj", "<Project>\n<!-- <Using Include=\"App.Models\" /> -->\n</Project>\n"));
        Check.Equal("User?", Uses(map, "App/Web/Home.cs", 5), "a remark in the project file is none");

        map = MapOf(("Ext.cs", Text("namespace Microsoft.Extensions.DependencyInjection;", "public static class BusExtensions { public static void AddBus(int x) { } }")),
            ("Use.cs", Text("class Use { void Run() { BusExtensions.AddBus(1); } }")),
            ("Web.csproj", "<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>\n"));
        Check.Equal("BusExtensions, BusExtensions.AddBus", Uses(map, "Use.cs", 1), "implicit usings");

        map = MapOf(("Services/Common/Common.cs", Text("namespace Shop.Services.Common;", "public static class Common { public static int Id = 1; }")),
            ("Services/Catalog/Mock.cs", Text("namespace Shop.Services.Catalog;", "class Mock { int A = Common.Common.Id; }")));
        Check.Equal("Common, Common.Id", Uses(map, "Services/Catalog/Mock.cs", 2), "a namespace before a class that is called the same");
    }

    public static void OnlyAttributesAreAttributes()
    {
        var types = ("Types.cs", Text("namespace Shop;", "", "public class Parameter { public Parameter(int n) { } }", "public class Module { }", "public class ModuleAttribute : System.Attribute { public string Name; }",
            "public class Cleanup : ResultFilterAttribute { }", "public class Late : Cleanup { }"));
        var map = MapOf(types, ("Use.cs", Text("namespace Shop;", "", "public class Use", "{", "    [Parameter] public int A;", "    [Module(Name = \"x\")] public int B;", "    [Obsolete, Cleanup] public int C;", "    [Late] public void D(int[] all, Parameter p) { all[1] = new Parameter(3) == p ? 1 : 0; }", "}")));
        Check.Equal("", Uses(map, "Use.cs", 5), "[Parameter] is not the project's class");
        Check.True(!map.Loose.Any(l => l.FromFile == "Use.cs" && l.Line == 4 && l.Name == "Parameter"), "and nothing to be careful about");
        Check.Equal("ModuleAttribute, ModuleAttribute.Name", Uses(map, "Use.cs", 6), "[Module] is ModuleAttribute");
        Check.Equal("Cleanup", Uses(map, "Use.cs", 7), "built on an attribute from outside");
        Check.Equal("Late, Parameter, Parameter.Parameter", Uses(map, "Use.cs", 8), "elsewhere the class is meant");
    }

    public static void WordsOfAQueryAreNamesToo()
    {
        var map = MapOf(("a.cs", Text("class Store { }", "class Repo { public Repo Store; public int[] All() => null; public int Lack(int[] a) => 1; }", "class Use", "{",
            "    int A(Repo from) { return from.Lack(from.Store.All()); }", "    void B(Repo[] all) { foreach (var file in all) file.All(); }", "    object C(Repo r) => from x in r.All() where x > 1 select x;", "    void D() { if (this is { } record) record.A(null); }", "}")));
        Check.Equal("Repo, Repo.All, Repo.Lack, Repo.Store", Uses(map, "a.cs", 5), "a parameter called from");
        Check.Equal("Repo, Repo.All", Uses(map, "a.cs", 6), "a variable called file");
        Check.Equal("Repo, Repo.All", Uses(map, "a.cs", 7), "a query");
        Check.Equal("Use.A", Uses(map, "a.cs", 8), "a variable called record");
    }

    /// <summary>All the small projects in one repository, as in cg's own: what is sure stays within each.</summary>
    public static void ProjectsSideBySideAreKeptApart()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "ResolveSamples");
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => (Path: Path.GetRelativePath(root, f).Replace('\\', '/'), Text: File.ReadAllText(f))).ToList();
        static string Of(string path) => path[..path.IndexOf('/')];
        // These two are written in one language and use the same namespace.
        static string Home(string path) => Of(path) is "razor" ? "csharp" : Of(path);
        var all = MapOf(files.ToArray());
        var astray = all.Links.Where(l => l.Sure && Home(l.FromFile) != Home(l.To.File)).Select(l => $"{l.FromFile}:{l.Line + 1} -> {l.To.Label} {l.To.File} ({l.Why})").ToList();
        Check.Equal("", string.Join("\n      ", astray), "sure links from one project into another");
    }

    public static void FoldersCanBeLeftOutOfTheMap()
    {
        GitFiles Files(params (string Path, string Text)[] all)
        {
            var files = new GitFiles();
            foreach (var (path, text) in all) files.Set(path, new GitFile(new string('0', 40), GitFiles.Plain, () => System.Text.Encoding.UTF8.GetBytes(text)));
            return files;
        }
        string Kept(params (string, string)[] all) => string.Join(" ", Attributes.With(Attributes.Map, Files(all)).Keys.Where(k => !k.EndsWith(".gitattributes", StringComparison.Ordinal)));
        (string, string)[] With(string attributes, string deeper = "") => new[] { (".gitattributes", attributes), ("tests/.gitattributes", deeper), ("a.cs", ""), ("tests/b.cs", ""), ("tests/data/c.py", ""), ("tests/data/deep/d.py", "") };
        Check.Equal("a.cs tests/b.cs tests/data/c.py tests/data/deep/d.py", Kept(With("*.py text eol=lf\n")), "other attributes do nothing");
        foreach (var line in new[] { "tests/data/** -cg-map", "/tests/data -cg-map", "tests/data/ text cg-map=false\r", "\"tests/data/**\"\t-cg-map", "data -cg-map" }) Check.Equal("a.cs tests/b.cs", Kept(With("# why\n" + line + "\n")), line);
        Check.Equal("a.cs tests/b.cs tests/data/c.py", Kept(With("tests/data/** -cg-map\ntests/data/*.py cg-map\n")), "a later line counts");
        Check.Equal("a.cs tests/data/c.py", Kept(With("tests/** -cg-map\n", "data/c.py cg-map\n")), "a line nearer to the file counts");
        Check.Equal("a.cs tests/b.cs", Kept(With("*.py -cg-map\n")), "a kind of file");
    }
}

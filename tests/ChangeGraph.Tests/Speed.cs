using VersionControl.Engine;
using VersionControl.Resolve;
using VersionControl.Syntax;

namespace ChangeGraph.Tests;

/// <summary>What is not worked out again has to come to the same.</summary>
public static partial class Tests
{
    public static void WhatALanguageIsLinkedToIsReadWithoutItsGrammar()
    {
        foreach (var l in LanguageRegistry.Default.All.Where(l => l.HasGrammar))
        {
            var rules = new ResolveRules(l.Name, l.Grammar);
            Check.Equal($"{(rules.Any ? rules.Family : null)}: {string.Join(" ", rules.With.Order())}", $"{l.Kin.Family}: {string.Join(" ", l.Kin.With.Order())}", l.Name);
        }
    }

    public static void AMapFromTheCacheIsTheSame()
    {
        using var r = new TempRepo(("Pay.cs", PayCs("Rates.Low(a)")), ("Rates.cs", "namespace Shop;\n\npublic static class Rates\n{\n    public static decimal Low(decimal a) => a;\n}\n"),
            ("web/cart.js", "import { total } from './sum.js';\nexport function cart() { return total(1); }\n"), ("web/sum.js", "export function total(a) { return a; }\n"));
        for (var i = 0; i < 10; i++) r.Write($"More{i}.cs", $"namespace Shop;\n\npublic class More{i} : Pay {{ public decimal Two(decimal a) => Fee(Fee(a)); }}\n");
        CodeCache Cache() => Repository.CodeCacheOf(r.Repo.Git, LanguageRegistry.Default)!;
        string Map(CodeCache? cache, Func<string, bool>? some = null)
        {
            var map = CodeMap.Of(r.Repo.Git.FilesOnDisk(out _).Where(f => some == null || some(f.Key)), LanguageRegistry.Default, cache: cache);
            return string.Join("\n", map.Links.Select(l => $"{l.FromFile}:{l.Line} {l.From.Name} -> {l.To.Label} {l.Sure} {l.Why}").Order(StringComparer.Ordinal)) + "\n" + string.Join("\n", map.Symbols.Select(s => $"{s.Kind} {s.Label} {s.File}:{s.Line}"));
        }
        var plain = Map(null);
        Check.Contains(plain, "Low", "there is something in it");
        Check.Equal(plain, Map(Cache()), "when it is made");
        Check.Equal(plain, Map(Cache()), "and when it is read");
        // One language alone does not throw out what is known of the others.
        for (var i = 0; i < 10; i++) r.Write($"New{i}.cs", $"namespace Shop;\n\npublic class New{i} {{ }}\n");
        Map(Cache(), p => p.EndsWith(".cs"));
        var text = r.Read("web/cart.js");
        Check.True(Cache().Get("web/cart.js", text, LanguageRegistry.Default.ForPath("web/cart.js")!) != null, "the script is still known");
        r.Write("Rates.cs", "namespace Shop;\n\npublic static class Rates\n{\n    public static decimal Other(decimal a) => a;\n}\n");
        Check.Equal(Map(null), Map(Cache()), "after an edit");
    }

    public static void ATreeIsTheSameWhenOnlyWhatIsNewIsLookedAt()
    {
        using var r = new TempRepo(("a/b/One.cs", "class One { }\n"), ("a/Two.cs", "class Two { }\n"), ("Three.cs", "class Three { }\n"));
        void Same(string what)
        {
            r.Record(what);
            var files = r.Repo.Git.FilesOf(r.Repo.Store.GetFeature(r.Repo.Head).Tip!);
            // This one looks at everything.
            Check.Equal(r.Repo.Git.WriteTree(files), r.Repo.Git.Commit(r.Repo.Store.GetFeature(r.Repo.Head).Tip!).Tree, what);
            Check.Equal("", string.Join(" ", r.Repo.Git.FilesOnDisk(out var edited).Keys.Except(files.Keys)) + string.Join(" ", edited), what + ": the folder is what was recorded");
        }
        r.Write("a/b/One.cs", "class One { int n; }\n"); Same("an edit");
        r.Write("a/c/d/New.cs", "class New { }\n"); Same("a new folder");
        File.Delete(Path.Combine(r.Dir, "a/Two.cs")); Same("a file less");
        Directory.Delete(Path.Combine(r.Dir, "a/c"), true); Same("a folder less");
        r.Write("a/Two.cs", "class Two { }\n"); Same("one back again");
        // The new objects are written, also when another one has the same content.
        r.Write("Copy.cs", "class Three { }\n"); Same("a copy");
    }

    /// <summary>A code graph of a few files, asked for as each command does: by a program that knows of nothing but what is on the disk.</summary>
    private sealed class Graph : IDisposable
    {
        private readonly TempFolder _folder = new("cggraph-");
        public readonly Dictionary<string, string> Files;
        public string File => Path.Combine(_folder.Path, "map");
        public int Reached { get; private set; }
        public int Tries { get; private set; }
        public Graph(params (string Path, string Text)[] files) => Files = files.ToDictionary(f => f.Path, f => f.Text);

        /// <summary>How the map was come by, after making sure that it is right.</summary>
        public string Ask(string what)
        {
            var files = new VersionControl.Git.GitFiles();
            foreach (var (p, t) in Files) { var b = System.Text.Encoding.UTF8.GetBytes(t); files.Set(p, new(VersionControl.Git.GitHash.Of(t), VersionControl.Git.GitFiles.Plain, () => b)); }
            var graph = new CodeGraph(_folder.Path);
            var map = graph.Map("map", files, files.IdOf, LanguageRegistry.Default, null);
            (Reached, Tries) = (graph.Reached, graph.Tries);
            Check.Equal(GraphCheck.Tell(CodeMap.Of(files, LanguageRegistry.Default)), GraphCheck.Tell(map), what);
            return graph.How;
        }
        public string Edit(string path, string from, string to, string what)
        {
            Check.Contains(Files[path], from, what);
            Files[path] = Files[path].Replace(from, to);
            return Ask(what);
        }
        public void Dispose() => _folder.Dispose();
    }

    private static Graph Tills() => new(
        ("Rates.cs", "namespace Shop;\n\npublic static class Rates\n{\n    public static decimal Low(decimal a)\n    {\n        return a;\n    }\n    public static decimal High(decimal a) => a * 2;\n}\n"),
        ("Pay.cs", "namespace Shop;\n\npublic class Pay\n{\n    public decimal Fee(decimal a)\n    {\n        return Rates.Low(a);\n    }\n}\n"),
        ("Till.cs", "namespace Shop;\n\npublic class Till\n{\n    public decimal Ring() => new Pay().Fee(1);\n}\n"));

    public static void TheCodeGraphIsKeptUntilSomethingChanges()
    {
        using var g = Tills();
        Check.Equal("full", g.Ask("at first"), "there is nothing to go by");
        Check.Equal("saved", g.Ask("again"), "nothing has changed");
        Check.Equal("updated", g.Edit("Pay.cs", "Rates.Low(a)", "Rates.High(a)", "a call to something else"), "the inside of a method");
        Check.Equal("saved", g.Ask("and again"), "what was updated is saved");
        Check.Equal("updated", g.Edit("Rates.cs", "return a;", "\n        return a + 1;", "a line more"), "what comes after it is on another line");
        Check.Equal("updated", g.Edit("Pay.cs", "Rates.High(a)", "Rates.High(a) + new Till().Ring()", "once more"), "an update on top of others");
    }

    public static void WhatOthersCanSeeIsFollowedToTheCodeThatSaysIt()
    {
        using var g = Tills();
        g.Files["Apart.cs"] = "namespace Shop;\n\npublic class Apart\n{\n    public int One() => 1;\n    public int Two() => One();\n}\n";
        g.Ask("at first");
        void Follow(int files, string what, string how) { Check.Equal("followed", how, what); Check.Equal(files, g.Reached, what + ": files that are looked at again"); }
        // Pay.cs says Low, and Apart.cs says nothing of all this.
        Follow(2, "a type that others see", g.Edit("Rates.cs", "decimal Low(decimal a)", "decimal Low(decimal a, int b = 0)", "a parameter more"));
        Follow(2, "a name that is gone", g.Edit("Rates.cs", "Low", "Lower", "another name"));
        Follow(1, "a member nobody uses", g.Edit("Rates.cs", "    public static decimal High", "    public static decimal Mid(decimal a) => a;\n    public static decimal High", "a method more"));
        Follow(2, "a name that is back", g.Edit("Rates.cs", "Mid", "Low", "the name that Pay.cs still says"));
        g.Files["More.cs"] = "namespace Shop;\n\npublic class More : Pay { public decimal Twice() => Fee(2); }\n";
        Follow(1, "a file", g.Ask("a file more"));
        // Till.cs and More.cs use what Pay has.
        Follow(3, "what a type builds on", g.Edit("Pay.cs", "class Pay", "class Pay : Apart", "a base type"));
        g.Files.Remove("Pay.cs");
        Check.Equal("followed", g.Ask("the base type of another is gone"), "a file less");
        Check.Equal("saved", g.Ask("again"), "what was followed is saved");
        g.Files["Shop.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Using Include=\"Shop\" /></ItemGroup></Project>\n";
        Check.Equal("full", g.Ask("settings"), "what counts for every file");
    }

    public static void PagesAndStylesAreFollowedAsWell()
    {
        using var g = new Graph(
            ("Shop/_Imports.razor", "@using Shop.Data\n"),
            ("Shop/OrderCard.razor", "<div class=\"card\">@Total</div>\n\n@code {\n    [Parameter] public int Total { get; set; }\n}\n"),
            ("Shop/Orders.razor", "@page \"/orders\"\n<p class=\"note\">All</p>\n<OrderCard Total=\"@Count()\" />\n\n@code {\n    int Count() => new Order().Lines;\n}\n"),
            ("Shop/Data/Order.cs", "namespace Shop.Data;\n\npublic class Order\n{\n    public int Lines { get; set; }\n    public int Twice()\n    {\n        return 2;\n    }\n}\n"),
            ("Shop/wwwroot/index.html", "<html><head><link rel=\"stylesheet\" href=\"site.css\"></head>\n<body><p class=\"note\">x</p>\n<script>\nfunction show() { return 1; }\nshow();\n</script></body></html>\n"),
            ("Shop/wwwroot/site.css", ":root { --unused: red }\n.card { color: var(--unused) }\n.note { color: blue }\n.box { color: var(--own); --own: red }\n"));
        g.Ask("at first");
        Check.Equal("updated", g.Edit("Shop/Data/Order.cs", "return 2", "return 3", "the inside of a method"), "the variables of a style sheet stay, linked to or not");
        void Follow(string what, string how) => Check.Equal("followed", how, what);
        Follow("a class", g.Edit("Shop/wwwroot/site.css", ".note", ".notes", "another name in the style sheet"));
        Follow("a rule more", g.Edit("Shop/wwwroot/site.css", ".card", ".note { margin: 0 }\n.card", "and the old one again"));
        Follow("text above a script", g.Edit("Shop/wwwroot/index.html", "<body>", "<body>\n<h1 class=\"card\">Shop</h1>\n", "the script is on other lines"));
        Follow("a parameter of a component", g.Edit("Shop/OrderCard.razor", "int Total", "string Total", "another type"));
        Follow("the name of a parameter", g.Edit("Shop/OrderCard.razor", "Total", "Sum", "it is no longer there"));
        Follow("a class in C#", g.Edit("Shop/Data/Order.cs", "Lines", "Rows", "that a page uses"));
        Follow("what all pages open", g.Edit("Shop/_Imports.razor", "Shop.Data", "Shop.Other", "another namespace"));
        g.Files["Shop/OrderBox.razor"] = g.Files["Shop/OrderCard.razor"];
        g.Files.Remove("Shop/OrderCard.razor");
        Follow("a component", g.Ask("it is called something else"));
        Check.Equal("full", g.Edit("Shop/wwwroot/index.html", "return 1", "return 2", "the script itself"), "a script is read as a whole");
    }

    public static void ACodeGraphThatIsDamagedIsMadeAgain()
    {
        using var g = Tills();
        g.Ask("at first");
        var good = File.ReadAllBytes(g.File);
        for (var at = 0; at < good.Length; at += Math.Max(1, good.Length / 25))
        {
            var bad = (byte[])good.Clone();
            bad[at] ^= 0x55;
            File.WriteAllBytes(g.File, bad);
            Check.Equal("full", g.Ask($"byte {at}"), $"byte {at} is wrong");
        }
        File.WriteAllBytes(g.File, good[..(good.Length / 2)]);
        Check.Equal("full", g.Ask("half of it"), "half of it is gone");
        File.WriteAllBytes(g.File, []);
        Check.Equal("full", g.Ask("none of it"), "all of it is gone");
        File.Delete(g.File);
        Check.Equal("full", g.Ask("no file"), "the file is gone");
        Check.Equal("saved", g.Ask("in the end"), "and it is there again");
    }

    public static void TheCodeGraphIsRightAfterRandomEdits()
    {
        foreach (var dir in new[] { "ResolveSamples", "SettledSamples" }.SelectMany(d => Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, d)).Order(StringComparer.Ordinal)))
        {
            var seed = Random.Shared.Next();
            using var folder = new TempFolder("cggraph-");
            var tally = GraphCheck.Run(VersionControl.Git.Folder.Read(dir).ToDictionary(f => f.Key, f => f.Value), 8, new Random(seed), folder.Path, simple: seed % 3 == 0);
            Check.Equal(null, tally.Wrong, $"{Path.GetFileName(dir)}, seed {seed}");
        }
    }

    public static void AnEditIsTriedOnceAndTheRightWay()
    {
        using var g = Tills();
        g.Ask("at first");
        void Once(string how, string what, string came) { Check.Equal(how, came, what); Check.Equal(1, g.Tries, what + ": ways that were tried"); }
        Once("updated", "the inside of a method", g.Edit("Pay.cs", "Rates.Low(a)", "Rates.High(a)", "a call to something else"));
        Once("followed", "a parameter", g.Edit("Pay.cs", "Fee(decimal a)", "Fee(decimal a, int b = 0)", "a parameter more"));
        Once("followed", "a type", g.Edit("Pay.cs", "int b = 0", "long b = 0", "another type"));
        Once("followed", "a member", g.Edit("Rates.cs", "    public static decimal High", "    public static decimal Mid(decimal a) => a;\n    public static decimal High", "a method more"));
    }

    /// <summary>What is in quotes must not count as brackets, or as the end of what is.</summary>
    public static void QuotesAndBracketsInCodeDoNotLoseUnits()
    {
        void Has(string file, string text, params string[] names)
        {
            var parsed = UnitExtractor.Parse(file, text, LanguageRegistry.Default);
            Check.Equal(false, parsed.HasSyntaxErrors, $"{file} is read as a whole:\n{text}");
            var found = parsed.Root.SelfAndDescendants().Select(u => u.Name).ToHashSet();
            foreach (var n in names) Check.Equal(true, found.Contains(n), $"{n} in {file}:\n{text}");
        }
        foreach (var line in new[]
        {
            @"if (q != '\n') { q = '{'; }", @"if (q != '\'') { q = '}'; }", @"if (q == '\\') { F('\u0041', '('); }", "x = $\"'{a.Split('\\n')[0]}'\";",
            "x = $\"{(a ? $\"b\" : \"\")}{(c ? $\", {d(e)}{(g != null ? $\" \\\"{h}\\\"\" : \"\")}\" : \"\")}\";", "x = $\"{time:#.0} s\";", "x = $\"{global::A.B:##}{(c ? 1 : 2)}\";", "x = $\"{t:yyyy-MM-dd'T'HH}\"; {{ }}".Replace("{{ }}", "{ }"),
        })
            Has("A.cs", "class A\n{\n    void M()\n    {\n        " + line + "\n    }\n    void After() { }\n}\n", "A", "M", "After");
        Has("A.java", "class A {\n    void m() { if (q != '\\n') { q = '{'; } }\n    void after() { }\n}\n", "A", "m", "after");
        Has("a.go", "package a\n\nfunc m() { if q != '\\n' { q = '{' } }\n\nfunc after() { }\n", "m", "after");
        Has("A.kt", "class A {\n    fun m() { if (q != '\\n') { q = '{' } }\n    fun after() { }\n}\n", "A", "m", "after");
        Has("A.scala", "class A {\n  def m() = { if (q != '\\n') { q = '{' } }\n  def after() = { 1 }\n}\n", "A", "m", "after");
        Has("a.rs", "fn m() { if q != '\\'' { q = '{'; } }\n\nfn after() { }\n", "m", "after");
    }
}

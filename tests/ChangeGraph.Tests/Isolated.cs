using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Features that use each other's code while each branch holds only its own; a release brings them together.</summary>
public static partial class Tests
{
    private const string ThemeCs = "namespace Shop;\n\npublic class Theme\n{\n    public string Color() => \"red\";\n}\n";
    private const string CtaCs = "namespace Shop;\n\npublic class Cta\n{\n    public string Show(string text) => new Theme().Color() + text;\n    public string Other() => \"x\";\n}\n";
    private const string BannerCs = "namespace Shop;\n\npublic class Banner\n{\n    public string Draw() => new Cta().Show(\"buy\");\n}\n";

    private static Repository.RecordResult Work(TempRepo r, string feature, string path, string text, string? on = "r0")
    {
        if (!r.Repo.Store.HasFeature(feature)) r.Repo.FeatureNew("/" + feature, feature.Contains('/') ? null : on);
        if (r.Repo.Head != feature) r.Repo.Switch("/" + feature);
        r.Write(path, text);
        return r.Record(feature);
    }

    /// <summary>/Banner uses /CTA, which uses /Theme; /Footer has nothing to do with them.</summary>
    private static TempRepo BannerAndCta()
    {
        var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "Theme", "Theme.cs", ThemeCs);
        Work(r, "CTA", "Cta.cs", CtaCs);
        Work(r, "Footer", "Footer.cs", "namespace Shop;\n\npublic class Footer { }\n");
        Work(r, "Banner", "Banner.cs", BannerCs);
        return r;
    }

    private static string FilesIn(Repository repo, string release) => string.Join(" ", repo.Git.FilesOf(repo.Store.GetRelease(release).Commit).Keys.Where(k => k.EndsWith(".cs", StringComparison.Ordinal)).Select(k => k[..^3]));
    private static string AlongOf(ReleaseReport r) => string.Join(" ", r.Along.Select(a => $"{a.Name}<{string.Join(",", a.NeededBy)}"));
    private static string LinksOf(Repository repo, string feature) => string.Join("; ", repo.Store.GetFeature(feature).Needs.Select(n => $"{n.On}{(n.Declared ? "!" : "")}: {string.Join(", ", n.Links.Select(l => $"{l.FromName}>{l.ToName}"))}"));
    private static string Told(ReleaseReport r) => string.Join("; ", r.Warnings!);

    public static void ABranchHoldsOnlyItsOwnCode()
    {
        using var r = BannerAndCta();
        Check.True(!File.Exists(Path.Combine(r.Dir, "Cta.cs")), "nothing of /CTA is in the folder");
        Check.Equal("Banner Page", string.Join(" ", r.Repo.Git.FilesOf(r.Repo.Store.GetFeature("Banner").Tip!).Keys.Where(k => k.EndsWith(".cs", StringComparison.Ordinal)).Select(k => k[..^3])), "nor in the branch");
        Check.Equal(4, r.Repo.Store.GetFeature("Banner").Changes.Count, "nor among the changes");
        Check.Equal("CTA: Shop.Banner.Draw>Shop.Cta, Shop.Banner.Draw>Shop.Cta.Show", LinksOf(r.Repo, "Banner"), "it is linked");
        Check.Equal("Theme: Shop.Cta.Show>Shop.Theme, Shop.Cta.Show>Shop.Theme.Color", LinksOf(r.Repo, "CTA"), "and what that needs is said there");
        Check.Equal("", LinksOf(r.Repo, "Footer") + LinksOf(r.Repo, "Theme"), "nothing where nothing is used");
        Check.Equal("CTA<Banner Theme<CTA", string.Join(" ", r.Repo.NeedsOf().Along.Select(a => $"{a.Name}<{string.Join(",", a.NeededBy)}")), "what comes along");

        Check.Equal("CTA<Banner Theme<CTA", AlongOf(r.Repo.ReleaseCreate("banner", ["/Banner"], "r0")), "releasing /Banner takes /CTA along, and what that needs");
        Check.Equal("Banner Cta Page Theme", FilesIn(r.Repo, "banner"), "all of it is in the release");
        Check.Contains(Git_Text(r, "banner", "Cta.cs"), "Other()", "the branch as a whole");
        Check.Equal("Theme<CTA", AlongOf(r.Repo.ReleaseCreate("cta", ["/CTA"], "r0")), "releasing /CTA does not take /Banner along");
        Check.Equal("Cta Page Theme", FilesIn(r.Repo, "cta"), "only what it needs");
        Check.Equal("", AlongOf(r.Repo.ReleaseCreate("all", ["/Banner", "/CTA", "/Theme"], "r0")), "who is chosen does not come along");
        Check.Equal("Banner Page", string.Join(" ", r.Repo.Git.FilesOf(r.Repo.Store.GetFeature("Banner").Tip!).Keys.Where(k => k.EndsWith(".cs", StringComparison.Ordinal)).Select(k => k[..^3])), "the branch is still by itself");
        SameForOthers(r);
    }

    public static void WhatOnlyTestsUseDoesNotComeAlong()
    {
        using var r = BannerAndCta();
        Work(r, "Footer", "tests/FooterTests.cs", "namespace Shop.Tests;\n\npublic class FooterTests\n{\n    public void Fits() => new Theme().Color();\n}\n");
        Check.Equal("Theme: Shop.Tests.FooterTests.Fits>Shop.Theme, Shop.Tests.FooterTests.Fits>Shop.Theme.Color", LinksOf(r.Repo, "Footer"), "it is known");
        Check.True(r.Repo.Store.GetFeature("Footer").Needs.Single().OnlyTests, "as a use of tests");
        var alone = r.Repo.TrialRelease(["/Footer"], "r0");
        Check.Equal("", AlongOf(alone), "the footer works without");
        Check.Contains(Told(alone), "the tests of '/Footer' also use '/Theme', which is not in it", "and it is said");
        Check.True(!Told(alone).Contains("FooterTests.Fits", StringComparison.Ordinal), "once: " + Told(alone));
        Check.Equal("", Told(r.Repo.TrialRelease(["/Footer", "/Theme"], "r0")), "nothing to say when it is there");

        // To see whether the two fit together it is built, and then without the tests that can't be.
        Work(r, "Footer", "tests/Helped.cs", "namespace Shop.Tests;\n\npublic class Helped\n{\n    public void Same() => new FooterTests().Fits();\n}\n");
        Work(r, "Footer", "tests/Plain.cs", "namespace Shop.Tests;\n\npublic class Plain\n{\n    public Footer Is() => new();\n}\n");
        string Built(params string[] features) => string.Join(" ", r.Repo.Git.FilesOf(r.Repo.TrialCommit(r.Repo.TrialRelease(features, "r0"))).Keys.Where(k => k.EndsWith(".cs", StringComparison.Ordinal)));
        Check.Equal("Footer.cs Page.cs tests/Plain.cs", Built("/Footer"), "nor those that use them");
        Check.Equal("Footer.cs Page.cs Theme.cs tests/FooterTests.cs tests/Helped.cs tests/Plain.cs", Built("/Footer", "/Theme"), "all of them where they can");
        using (var folder = new TempFolder("cgtests-"))
            Check.Equal("Theme", string.Join(" ", r.Repo.ExportFeature(Path.Combine(folder.Path, "x"), "/Footer").Along.Select(a => a.Name)), "the feature by itself is there to be tested, with what that takes");

        // Its own code uses it as well.
        Work(r, "Footer", "Footer.cs", "namespace Shop;\n\npublic class Footer\n{\n    public string Draw() => new Theme().Color();\n}\n");
        Check.Equal("Theme<Footer", AlongOf(r.Repo.TrialRelease(["/Footer"], "r0")), "then it does");
    }

    public static void AReleaseSaysWhatIsCertainBeforeWhatItGuesses()
    {
        using var r = BannerAndCta();
        Work(r, "Footer", "Guess.cs", "namespace Shop;\n\npublic class Guess\n{\n    public object Of(dynamic paint) => paint.Color();\n}\n");
        Work(r, "Footer", "tests/FooterTests.cs", "namespace Shop.Tests;\n\npublic class FooterTests\n{\n    public void Fits() => new Theme().Color();\n}\n");
        var said = r.Repo.TrialRelease(["/Footer"], "r0").Warnings!;
        Check.Equal(2, said.Count, string.Join("; ", said));
        Check.Contains(said[0], "the tests of '/Footer' also use '/Theme'", "this is so");
        Check.Contains(said[1], "may use method Shop.Theme.Color of '/Theme'", "and this may be");
    }

    public static void AReleaseNotesWhatFeaturesNeedByNow()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        // What it uses is recorded after it.
        Work(r, "Banner", "Banner.cs", BannerCs);
        Work(r, "CTA", "Cta.cs", CtaCs);
        Work(r, "Theme", "Theme.cs", ThemeCs);
        Check.Equal("", LinksOf(r.Repo, "Banner"), "not known yet");
        Check.Equal("CTA<Banner Theme<CTA", AlongOf(r.Repo.ReleaseCreate("v1", ["/Banner"], "r0")), "found for the release");
        Check.Equal("CTA: Shop.Banner.Draw>Shop.Cta, Shop.Banner.Draw>Shop.Cta.Show", LinksOf(r.Repo, "Banner"), "and known from then on");
        SameForOthers(r);
    }

    public static void TestsAreKnownByPlaceAndName()
    {
        foreach (var path in new[] { "tests/Any.cs", "src/Cart/tests/Helper.cs", "Shop.Tests/Any.cs", "src/CartTests.cs", "src/CartTest.java", "web/cart.test.ts", "web/cart.spec.js", "web/__tests__/cart.js", "cart/cart_test.go", "test_cart.py", "spec/cart_helper.rb", "src/test/java/Cart.java" })
            Check.True(TestCode.Is(path), path);
        foreach (var path in new[] { "src/Cart.cs", "src/Latest.cs", "src/Test.cs", "src/TestRunner.cs", "src/Pages/UnitTest.razor", "src/Testing/Run.cs", "src/Shop/spec/Key.java", "contest.py", "src/Test/Run.cs" })
            Check.True(!TestCode.Is(path), path);
    }

    public static void APageFindsTheCodeOfItsOwnModule()
    {
        const string Form = "namespace Shop.Orders;\n\npublic class OrderForm\n{\n    public string Title() => \"x\";\n}\n";
        const string Page = "@inject OrderForm Form\n\n<p>@Form.Title()</p>\n";
        const string Project = "<Project Sdk=\"Microsoft.NET.Sdk.Razor\">\n</Project>\n";
        foreach (var (folder, name, own, above) in new[]
        {
            ("Orders", "Shop.Orders", Project, "<Project>\n</Project>\n"),
            // A module in several projects: each is named after its own part, and has its pages with the others.
            ("Orders/List", "Shop.Orders.List", Project, "<Project>\n</Project>\n"),
            ("Orders/List", "Shop.Orders.List", Project, "<Project><PropertyGroup><RootNamespace>$([System.IO.Path]::GetFileNameWithoutExtension($(MSBuildProjectName)))</RootNamespace></PropertyGroup></Project>\n"),
            ("Any", "Any", Project.Replace(">\n<", "><PropertyGroup><RootNamespace>Shop.Orders</RootNamespace></PropertyGroup>\n<"), "<Project>\n</Project>\n"),
        })
        {
            using var r = new TempRepo(("Directory.Build.props", above), ("Core/Core.cs", "namespace Shop;\n\npublic class Core { }\n"));
            Work(r, "Form", "Form/OrderForm.cs", Form);
            r.Repo.FeatureNew("/List", "r0");
            r.Repo.Switch("/List");
            r.Write($"{folder}/{name}.csproj", own);
            Work(r, "List", $"{folder}/OrderList.razor", Page);
            Check.Contains(LinksOf(r.Repo, "List"), "Form: ", $"{folder}/{name} uses it: " + string.Join("; ", r.Repo.NeedsOf("/List").Doubts));
            Check.Equal("Form<List", AlongOf(r.Repo.TrialRelease(["/List"], "r0")), "and it comes along");
        }
    }

    /// <summary>Related features are looked at together: what one has must not hide or blur what another has.</summary>
    public static void UsesOfManyFeaturesAreToldApart()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page\n{\n    public int Size() => 1;\n}\n"));
        foreach (var n in new[] { "One", "Two", "Three", "Four", "Five" })
            Work(r, n, n + ".cs", $"namespace Shop;\n\npublic class {n}\n{{\n    public int Get() => 1;\n}}\n\npublic class Same\n{{\n    public int {n}s() => 1;\n}}\n");
        Work(r, "User", "User.cs", "namespace Shop;\n\npublic class User\n{\n    public int Draw() => new One().Get() + new Three().Get() + new Five().Get();\n}\n");
        Check.Equal("Five<User One<User Three<User", AlongOf(r.Repo.TrialRelease(["/User"], "r0")), "the three it uses");
        // Worked out before, and no longer so.
        Work(r, "User", "User.cs", "namespace Shop;\n\npublic class User\n{\n    public int Draw() => new Two().Get();\n}\n");
        Check.Equal("Two<User", AlongOf(r.Repo.TrialRelease(["/User"], "r0")), "and the one after that");
        Check.Equal("Two<User", AlongOf(r.Again().TrialRelease(["/User"], "r0")), "the next time as well");
    }

    private static string Git_Text(TempRepo r, string release, string path) => r.Repo.Git.FilesOf(r.Repo.Store.GetRelease(release).Commit)[path];

    /// <summary>Whoever has only git's data puts the same releases together from the tags.</summary>
    private static void SameForOthers(TempRepo r)
    {
        InOrder(r, "in order");
        static List<string> All(Repository repo) => repo.Store.AllReleases().Select(x => $"{x.Name} on {x.On} {x.Latest} {x.Commit} [{string.Join(" ", x.Features.OrderBy(f => f.Key).Select(f => $"{f.Key}@{f.Value.Commit}{f.Value.Selected}{f.Value.UpTo}{string.Join(",", f.Value.NeededBy ?? [])}{(f.Value.Changes is { } some ? "(" + string.Join(" ", some) + ")" : "")}"))}] {string.Join(",", x.With ?? [])} {string.Join(" ", x.ChangeSet)}").Append(repo.LatestRelease()).ToList();
        var mine = All(r.Repo);
        r.Repo.Store.Close();
        using var folder = new TempFolder("cgother-");
        foreach (var f in Directory.EnumerateFiles(r.Dir, "*", SearchOption.AllDirectories))
        {
            var path = Path.GetRelativePath(r.Dir, f).Replace('\\', '/');
            if (path.StartsWith(".git/cg/", StringComparison.Ordinal)) continue;
            var to = Path.Combine(folder.Path, path);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }
        using (var other = TempRepo.In(folder.Path)) Check.Equal(string.Join("\n", mine), string.Join("\n", All(other.Repo)), "read from git alone");
        r.Again();
    }

    public static void AReleaseBuildsOnTheOneThatIsNamed()
    {
        using var r = BannerAndCta();
        string Parents(string release) => string.Join(" ", r.Repo.Git.Commit(r.Repo.Store.GetRelease(release).Commit).Parents.Select(p => r.Repo.Store.AllReleases().First(x => x.Commit == p).Name));
        string Latest() => r.Repo.Store.AllReleases().First(x => x.Commit == r.Repo.Git.Branches()[Repository.LatestBranch]).Name;
        r.Repo.ReleaseCreate("r1", ["/Footer"], "r0");
        r.Repo.ReleaseCreate("r2", ["/Banner"], "r1");
        Check.Equal("Banner Cta Footer Page Theme", FilesIn(r.Repo, "r2"), "on top: all that r1 has as well");
        Check.Equal("r2 r2 r1", $"{Latest()} {r.Repo.LatestRelease()} {Parents("r2")}", "it follows r1 and is the latest");

        var fresh = r.Repo.ReleaseCreate("fresh", ["/Banner"], "r0");
        Check.Equal("Banner Cta Page Theme", FilesIn(r.Repo, "fresh"), "fresh: only what is chosen and what that needs");
        Check.Equal("/Footer", string.Join(" ", fresh.Without), "what drops out is said");
        Check.Equal("r2 r0", $"{Latest()} {Parents("fresh")}", "it stands beside the line");
        Check.Equal("r2", r.Repo.FeatureNew("/Next").BaseRelease, "a new feature starts on the latest");

        Work(r, "PayFix", "Footer.cs", "namespace Shop;\n\npublic class Footer { public int Pay() => 1; }\n", "r1");
        var fix = r.Repo.ReleaseCreate("r1.1", ["/PayFix"], "r1");
        Check.Equal("Footer Page", FilesIn(r.Repo, "r1.1"), "a hotfix has nothing of what came later");
        Check.Equal("", Told(fix), "and nothing to warn of");
        Check.Equal("r2 r1", $"{Latest()} {Parents("r1.1")}", "the latest stays");

        Work(r, "Next", "Next.cs", "namespace Shop;\npublic class Next { }\n");
        Check.Contains(Told(r.Repo.TrialRelease(["/Next"], "r1")), "r1.1 was made on r1 and has /PayFix, which this release does not", "a second fix for r1 is told of the first");
        var r3 = r.Repo.ReleaseCreate("r3", ["/Next"], "r2");
        Check.Contains(Told(r3), "r1.1 was made on r1 and has /PayFix, which this release does not", "the next release is told of a fix it lacks");
        Check.Contains(Told(r.Repo.TrialRelease(["/Next"], "r3")), "--with r1.1 adds it", "and every one after that, until it is in");
        Check.Equal("", Told(r.Repo.TrialRelease(["/PayFix"], "r3")), "nor when it is in it");

        var swap = r.Repo.ReleaseCreate("r4", ["/Footer"], "r0", latest: true);
        Check.Equal("r4 r4 r0 r3", $"{Latest()} {r.Repo.LatestRelease()} {Parents("r4")}", "somebody can say that a fresh one is the latest; the branch only goes forward");
        Check.Equal("/Banner /CTA /Next /Theme", string.Join(" ", swap.Without), "what it leaves behind");
        r.Repo.ReleaseCreate("r5", ["/Next"], "r4");
        Check.Equal("Footer Next Page", FilesIn(r.Repo, "r5"), "and the line goes on from there");
        SameForOthers(r);
        r.Repo.OpRestore(r.Repo.Store.Operations().First(o => o.Description.Contains("elease r3", StringComparison.Ordinal)).Id);
        Check.Equal("r3 r3", $"{Latest()} {r.Repo.LatestRelease()}", "taken back");
        SameForOthers(r);
    }

    public static void WhatAReleaseHasIsOnlyReplacedWhenSomethingNewerIsNeeded()
    {
        using var r = BannerAndCta();
        r.Repo.ReleaseCreate("r1", ["/Banner"], "r0");
        var clash = Work(r, "CTA", "Cta.cs", CtaCs.Replace("Show(string text)", "Show(string text, int size)"));
        Check.Contains(string.Join(";", clash.Clashes), "(from '/Banner') calls Cta.Show with 1 argument, but it is Show(text, size) now", "whoever changes it is told who uses it");
        Check.Contains(string.Join(";", clash.Notified), "Banner: method Show", "and those who use it as well");
        Check.Equal("", AlongOf(r.Repo.TrialRelease(["/Banner"], "r1")), "r1 has the /CTA that /Banner was written for: it stays");
        Check.Contains(Told(r.Repo.TrialRelease(["/Banner", "/CTA"], "r1")), "calls Cta.Show with 1 argument", "choosing it takes the new one");
        var fresh = r.Repo.TrialRelease(["/Banner"], "r0");
        Check.Equal("CTA<Banner Theme<CTA", AlongOf(fresh), "a fresh one takes it as it is now");
        Check.Contains(Told(fresh), "calls Cta.Show with 1 argument, but it is Show(text, size) now", "and says what no longer fits");
        Check.Equal("Shop.Cta.Show", string.Join(" ", r.Repo.NeedsOf("/Banner").Needs.SelectMany(n => n.Changed).Select(c => c.Link.ToName)), "it is on the list");

        // Written for the new one: now that is needed.
        Work(r, "Banner", "Banner.cs", BannerCs.Replace("\"buy\"", "\"buy\", 3"));
        Check.Equal(0, r.Repo.KnownNeeds().Sum(n => n.Changed.Count), "it fits again");
        var next = r.Repo.ReleaseCreate("r2", ["/Banner"], "r1");
        Check.Equal("CTA<Banner | CTA | ", $"{AlongOf(next)} | {string.Join(" ", next.Updated)} | {Told(next)}", "r1 lacks what it needs: /CTA is brought up to date, /Theme is there");
        Check.Contains(Git_Text(r, "r2", "Cta.cs"), "int size", "the new one is in it");
        SameForOthers(r);

        // Another body is no break; still it is said that it has changed.
        Work(r, "CTA", "Cta.cs", CtaCs.Replace("Show(string text)", "Show(string text, int size)").Replace("+ text", "+ text + size"));
        r.Repo.Switch("/Banner");
        Check.Equal(1, r.Repo.KnownNeeds().Sum(n => n.Changed.Count), "changed since");
        r.Repo.FeatureDepend("/CTA");
        Check.Equal(0, r.Repo.KnownNeeds().Sum(n => n.Changed.Count), "somebody has looked at it");

        Work(r, "CTA", "Cta.cs", "namespace Shop;\n\npublic class Cta\n{\n    public string Other() => \"x\";\n}\n");
        Check.Contains(Told(r.Repo.TrialRelease(["/Banner"], "r0")), "Shop.Banner.Draw", "what is gone is noticed");
        Check.Equal("Shop.Cta.Show", string.Join(" ", r.Repo.NeedsOf("/Banner").Needs.SelectMany(n => n.Gone).Select(l => l.ToName)), "and the link stays, to say so");
    }

    public static void LinksAreFoundWhicheverCameFirst()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Check.Equal(0, Work(r, "Banner", "Banner.cs", BannerCs).Linked.Count, "nobody has it yet");
        Work(r, "Theme", "Theme.cs", ThemeCs);
        Work(r, "CTA", "Cta.cs", CtaCs);
        Check.Equal("CTA<Banner Theme<CTA", AlongOf(r.Repo.TrialRelease(["/Banner"], "r0")), "a release looks again");
        r.Repo.Switch("/Banner");
        r.Write("Banner.cs", BannerCs.Replace("new Cta().Show(\"buy\")", "\"nothing\""));
        Check.Equal("", string.Join(";", r.Record("alone").Linked), "it uses nothing any more");
        Check.Equal("", LinksOf(r.Repo, "Banner") + AlongOf(r.Repo.TrialRelease(["/Banner"], "r0")), "so nothing comes along");

        // Both need each other.
        Work(r, "Theme", "Theme.cs", ThemeCs.Replace("\"red\"", "new Cta().Other()"));
        Check.Equal("CTA<Theme", AlongOf(r.Repo.TrialRelease(["/Theme"], "r0")), "a circle is no problem");
        Check.Equal("Theme<CTA", AlongOf(r.Repo.TrialRelease(["/CTA"], "r0")), "from either side");

        // Members added to something that everybody has.
        Work(r, "Titles", "Page.cs", "namespace Shop;\n\npublic class Page\n{\n    public string Title() => \"\";\n}\n");
        Work(r, "User", "User.cs", "namespace Shop;\n\npublic class User\n{\n    string A(Page p) => p.Title();\n}\n");
        Check.Equal("Titles<User", AlongOf(r.Repo.TrialRelease(["/User"], "r0")), "the class is there, the member is not");

        // Something that everybody has, called the way only another feature has it.
        using var s = new TempRepo(("Tax.cs", "namespace Shop;\n\npublic class Tax\n{\n    public int Of(int sum) => sum;\n    public int Flat() => 1;\n}\n"));
        Work(s, "Rates", "Tax.cs", "namespace Shop;\n\npublic class Tax\n{\n    public int Of(int sum, string land) => sum;\n    public int Flat() => 2;\n}\n");
        Check.Contains(string.Join(";", Work(s, "Bill", "Bill.cs", "namespace Shop;\n\npublic class Bill\n{\n    int A() => new Tax().Of(1, \"ae\");\n}\n").Linked), "Shop.Bill.A uses Shop.Tax.Of: '/Rates' comes along", "with the new parameter");
        Check.Equal("Rates<Bill", AlongOf(s.Repo.TrialRelease(["/Bill"], "r0")), "it needs the change");
        Check.Equal(0, Work(s, "Old", "Old.cs", "namespace Shop;\n\npublic class Old\n{\n    int A() => new Tax().Of(1) + new Tax().Flat();\n}\n").Linked.Count, "what fits what it has needs nobody");
    }

    public static void SomebodyDecidesWhereTheCodeDoesNot()
    {
        using var r = BannerAndCta();
        Work(r, "Other", "Cta2.cs", CtaCs.Replace("new Theme().Color() + ", ""));
        r.Repo.Switch("/Banner");
        r.Write("Second.cs", "namespace Shop;\n\npublic class Second { string A() => new Cta().Show(\"\"); }\n");
        var both = r.Record("Second");
        Check.Contains(string.Join(";", both.Doubts), "uses class Cta, which '/CTA' and '/Other' each have: 'cg feature depend <one of them>' says which", "two have it");
        Check.NotContains(LinksOf(r.Repo, "Banner"), "Second", "nothing is chosen for you");
        Check.Contains(LinksOf(r.Repo, "Banner"), "CTA: Shop.Banner.Draw>Shop.Cta,", "what was clear before stays");
        r.Repo.FeatureDepend("/CTA");
        Check.Contains(LinksOf(r.Repo, "Banner"), "CTA!: Shop.Banner.Draw>Shop.Cta, Shop.Banner.Draw>Shop.Cta.Show, Shop.Second", "somebody says which");
        Check.Equal("CTA<Banner Theme<CTA", AlongOf(r.Repo.TrialRelease(["/Banner"], "r0")), "and that one comes along");

        // Without any trace in the code.
        r.Repo.Switch("/Footer");
        r.Repo.FeatureDepend("/Theme");
        Check.Equal("Theme!: ", LinksOf(r.Repo, "Footer"), "declared");
        Check.Equal("Theme<Footer", AlongOf(r.Repo.TrialRelease(["/Footer"], "r0")), "it comes along");
        r.Repo.ReleaseCreate("r1", ["/Theme"], "r0");
        Check.Equal("", AlongOf(r.Repo.TrialRelease(["/Footer"], "r1")), "unless it is there");
        Check.Equal(0, r.Repo.FeatureUndepend("/Theme").Still.Count, "taken back");
        Check.Equal("", AlongOf(r.Repo.TrialRelease(["/Footer"], "r0")), "and gone");
        Check.Equal(2, r.Repo.FeatureUndepend("/Theme", "/CTA").Still.Count, "what the code shows stays");
        Check.Throws<CgException>(() => r.Repo.FeatureDepend("/Footer"), "itself");
        Check.Throws<CgException>(() => r.Repo.FeatureUndepend("/CTA"), "it never did");
        Check.Contains(string.Join(";", r.Repo.FeatureDelete("/Theme", force: true).Notes), "/CTA needs /Theme: a release of it will lack that", "deleting says who needs it");
        Check.Contains(Told(r.Repo.TrialRelease(["/CTA"], "r0")), "'/CTA' needs Shop.Theme, Shop.Theme.Color of '/Theme', which no longer exists", "and so does a release");
        InOrder(r, "after all that");
    }

    public static void LinksWorkInOtherLanguagesToo()
    {
        foreach (var (what, path, text, usePath, use) in new[]
        {
            ("TypeScript", "cta.ts", "export function show(text: string): string {\n  return text;\n}\n", "banner.ts", "import { show } from './cta';\n\nexport function draw(): string {\n  return show('buy');\n}\n"),
            ("JavaScript", "cta.js", "export function show(text) {\n  return text;\n}\n", "banner.js", "import { show } from './cta.js';\n\nexport function draw() {\n  return show('buy');\n}\n"),
            ("Python", "cta.py", "def show(text):\n    return text\n", "banner.py", "from cta import show\n\ndef draw():\n    return show('buy')\n"),
            ("Java", "shop/Cta.java", "package shop;\n\npublic class Cta {\n    public String show() { return \"\"; }\n}\n", "shop/Banner.java", "package shop;\n\npublic class Banner {\n    String draw() { return new Cta().show(); }\n}\n"),
            ("Java, a class called like its package", "acme/cta/Cta.java", "package acme.cta;\n\npublic class Cta {\n    public String show() { return \"\"; }\n}\n", "acme/cta/web/Banner.java", "package acme.cta.web;\n\nimport acme.cta.Cta;\n\npublic class Banner {\n    String draw(Cta cta) { return cta.show(); }\n}\n"),
            ("PHP", "src/Cta.php", "<?php\nnamespace Shop;\n\nclass Cta {\n    public function show() { return ''; }\n}\n", "src/Banner.php", "<?php\nnamespace Shop;\n\nclass Banner {\n    public function draw() { return (new Cta())->show(); }\n}\n"),
            ("Go", "cta.go", "package shop\n\nfunc Show(text string) string {\n\treturn text\n}\n", "banner.go", "package shop\n\nfunc Draw() string {\n\treturn Show(\"buy\")\n}\n"),
            ("SQL", "orders.sql", "CREATE TABLE orders (\n  id int\n);\n", "view.sql", "CREATE VIEW recent AS\nSELECT id FROM orders;\n"),
            ("CSS", "cta.css", ".cta-button { color: red; }\n", "banner.html", "<!DOCTYPE html>\n<html>\n<head><link rel=\"stylesheet\" href=\"cta.css\"></head>\n<body><a class=\"cta-button\">Buy</a></body>\n</html>\n"),
        })
        {
            using var r = new TempRepo(("readme.txt", "x\n"));
            Work(r, "CTA", path, text);
            var done = Work(r, "Banner", usePath, use);
            Check.Equal("CTA<Banner", AlongOf(r.Repo.TrialRelease(["/Banner"], "r0")), what);
            Check.True(done.Linked.Count == 1, what + ": told at once");
            Check.Equal("", AlongOf(r.Repo.TrialRelease(["/CTA"], "r0")), what + ": not the other way round");
        }
    }

    /// <summary>A file or method that two features change: what the other one wrote in it is not what this one uses.</summary>
    public static void WhatOthersWroteInTheSameUnitIsNotUsed()
    {
        const string page = "<html>\n<head>\n  <title>Shop</title>\n</head>\n<body>\n  <h1>Welcome</h1>\n  <p>Fresh bread</p>\n  <footer>12 Mill Lane</footer>\n</body>\n</html>\n";
        const string shop = "namespace Shop;\n\npublic class Page\n{\n    public void Load()\n    {\n        var a = 1;\n        var b = 2;\n        var c = 3;\n        var d = 4;\n        var e = 5;\n    }\n}\n";
        using var r = new TempRepo(("index.html", page), ("Page.cs", shop));
        r.Repo.FeatureNew("/Banner", "r0");
        r.Repo.Switch("/Banner");
        r.Write("css/banner.css", ".banner {\n  color: gold;\n}\n");
        r.Write("index.html", page.Replace("<body>\n", "<body>\n  <div class=\"banner\">Sale</div>\n").Replace("<title>", "<link rel=\"stylesheet\" href=\"css/banner.css\">\n  <title>"));
        r.Write("Page.cs", shop.Replace("var a = 1;", "var a = 10;"));
        r.Record("banner");
        r.Repo.FeatureNew("/Footer", "r0");
        r.Repo.Switch("/Footer");
        r.Write("css/footer.css", "footer {\n  color: white;\n}\n");
        r.Write("Foot.cs", "namespace Shop;\n\npublic class Foot\n{\n    public void Draw() { }\n}\n");
        r.Write("index.html", page.Replace("</head>", "  <link rel=\"stylesheet\" href=\"css/footer.css\">\n</head>"));
        r.Write("Page.cs", shop.Replace("var e = 5;", "var e = 5;\n        new Foot().Draw();"));
        r.Record("footer");
        Check.Equal("", LinksOf(r.Repo, "Footer"), "/Footer's page does not name what /Banner has");

        r.Repo.Switch("/Banner");
        r.Write("css/banner.css", ".banner {\n  color: gold;\n  padding: 8px;\n}\n");
        var told = r.Record("padding");
        Check.Equal("", LinksOf(r.Repo, "Banner"), "the line that /Footer added to the page, and the call it added to the method, are not /Banner's");
        Check.Equal("", string.Join("; ", told.Linked), "and nothing is said of it");
        Check.Equal("", AlongOf(r.Repo.ReleaseCreate("banner", ["/Banner"], "r0")), "so /Footer does not come along");

        // Its own line that names the other's file is a use, as before.
        r.Write("index.html", r.Read("index.html").Replace("<h1>Welcome</h1>", "<h1>Welcome</h1>\n  <link rel=\"stylesheet\" href=\"css/footer.css\">"));
        r.Write("Page.cs", r.Read("Page.cs").Replace("var b = 2;", "var b = 2;\n        new Foot().Draw();"));
        r.Record("use it");
        Check.Contains(LinksOf(r.Repo, "Banner"), "Footer: ", "what it says itself is found");
        Check.Contains(LinksOf(r.Repo, "Banner"), "css/footer.css", "in the page");
        Check.Contains(LinksOf(r.Repo, "Banner"), "Shop.Foot.Draw", "and in the method");
    }

    public static void NestedFeaturesNeedEachOtherLikeOthers()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "main/Theme", "Theme.cs", ThemeCs);
        Work(r, "main/CTA", "Cta.cs", CtaCs);
        Work(r, "main/Banner", "Banner.cs", BannerCs);
        Work(r, "main", "Main.cs", "namespace Shop;\n\npublic class Start { }\n");
        Check.Equal("main/CTA<main/Banner main/Theme<main/CTA", AlongOf(r.Repo.TrialRelease(["/main/Banner"], "r0")), "side by side");
        Check.Contains(string.Join(" ", r.Repo.TrialRelease(["/main/Banner"], "r0").Snapshot.Files.Keys), "Main.cs", "with what they are in");
        Check.Equal("main/CTA", r.Repo.FeatureRename("/main/CTA", "Cta2").From, "renamed");
        Check.Contains(LinksOf(r.Repo, "main/Banner"), "main/Cta2: ", "links follow a rename");
        r.Repo.Land("/main/Cta2");
        Check.Equal("main/Theme<main", AlongOf(r.Repo.TrialRelease(["/main/Banner"], "r0")), "landed: /main has it now, and needs what that needs");
        Check.Throws<CgException>(() => r.Repo.FeatureDepend("/main", "/main/Banner"), "a feature it sits in");
    }

    public static void AFeatureCanBeBuiltWithWhatItNeeds()
    {
        using var r = BannerAndCta();
        using var folder = new TempFolder("cgexport-");
        string There() => string.Join(" ", Directory.EnumerateFiles(folder.Path, "*.cs", SearchOption.AllDirectories).Select(f => Path.GetFileNameWithoutExtension(f)).Order(StringComparer.Ordinal));
        var x = r.Repo.ExportFeature(folder.Path);
        Check.Equal("Banner Cta Page Theme", There(), "all that it needs to build");
        Check.Equal("CTA Theme", string.Join(" ", x.Along.Select(a => a.Name)), "and whose it is");
        Check.Equal(0, r.Repo.DirtyFiles().Count, "the project's own folder is as it was");

        Directory.CreateDirectory(Path.Combine(folder.Path, "bin"));
        File.WriteAllText(Path.Combine(folder.Path, "bin", "out.dll"), "built");
        var then = File.GetLastWriteTimeUtc(Path.Combine(folder.Path, "Cta.cs"));
        r.Write("Banner.cs", BannerCs.Replace("\"buy\"", "\"BUY\""));
        r.Write("New.cs", "class New { }\n");
        x = r.Repo.ExportFeature(folder.Path);
        Check.Equal("2: Banner.cs New.cs", $"{x.Written}: {string.Join(" ", x.Edits)}", "what is being written counts, and only that is touched");
        Check.Contains(File.ReadAllText(Path.Combine(folder.Path, "Banner.cs")), "BUY", "the edit is there");
        Check.True(File.GetLastWriteTimeUtc(Path.Combine(folder.Path, "Cta.cs")) == then && File.Exists(Path.Combine(folder.Path, "bin", "out.dll")), "a build can go on from the last one");
        r.Repo.Discard();
        r.Repo.ExportFeature(folder.Path, "/Footer");
        Check.Equal("Footer Page", There(), "what no longer belongs there is gone");
        Check.True(File.Exists(Path.Combine(folder.Path, "bin", "out.dll")), "and nothing else");

        using var full = new TempFolder("cgfull-");
        Directory.CreateDirectory(full.Path);
        File.WriteAllText(Path.Combine(full.Path, "thesis.txt"), "mine");
        Check.Contains(Check.Catch<CgException>(() => r.Repo.ExportFeature(full.Path)).Message, "is not empty", "somebody's own folder");
        Check.Contains(Check.Catch<CgException>(() => r.Repo.ExportFeature(Path.Combine(r.Dir, "out"))).Message, "own folder", "inside the project");
        File.WriteAllText(Path.Combine(folder.Path, ".cg-export"), "../" + Path.GetFileName(full.Path) + "/thesis.txt\n");
        r.Repo.ExportFeature(folder.Path);
        Check.True(File.Exists(Path.Combine(full.Path, "thesis.txt")), "a list that leads elsewhere is not followed");
    }

    public static void LinksAreSharedWithoutBeingInAnyCommit()
    {
        using var place = new TempFolder("cgplace-");
        GitRepo.Init(place.Path, bare: true);
        using var ann = BannerAndCta();
        ann.Repo.Git.AddRemote("origin", place.Path);
        PushAll(ann);
        using var folder = new TempFolder("cgclone-");
        using var bob = ClonedFrom(place.Path, folder.Path);
        Check.Equal(LinksOf(ann.Repo, "Banner"), LinksOf(bob.Repo, "Banner"), "the links are there");
        Check.NotContains(ann.Repo.Git.Commit(ann.Repo.Store.GetFeature("Banner").Tip!).Message, "CTA", "and no commit says them");
        Check.Equal("CTA<Banner Theme<CTA", AlongOf(bob.Repo.TrialRelease(["/Banner"], "r0")), "a release there takes the same along");

        // Both say something at once.
        var (a, b) = (ann.Repo.Marks(), ann.Repo.Marks());
        FeatureLink L(string to) => new() { From = a.Features["Banner"].Needs[0].Links[0].From, To = to, FromName = "x", ToName = to };
        ann.Repo.MarksAreShared("there", Json.Unpack<SharedMarks>(Json.Pack(a)));
        b.Features["Banner"] = new FeatureMarks { Needs = [new FeatureNeed { On = "CTA", Declared = true, Links = [.. a.Features["Banner"].Needs[0].Links.Skip(1), L("u2")] }] };
        var need = ann.Repo.MergeMarks("there", b).Features["Banner"].Needs.Single();
        Check.Equal("True Shop.Cta.Show u2", $"{need.Declared} {string.Join(" ", need.Links.Select(l => l.ToName))}", "what is new on one side is added, what one side removed is gone");
        foreach (var bad in new[] { "{\"on\":\"a\",\"links\":null}", "{\"on\":\"a\",\"links\":[null]}", "{\"on\":\"a\",\"links\":[{\"from\":null}]}", "{\"on\":\"a\",\"links\":[{\"seen\":\"../x\"}]}" })
            Check.Throws<Exception>(() => Repository.ReadMarks(System.Text.Encoding.UTF8.GetBytes("{\"features\":{\"a\":{\"needs\":[" + bad + "]}}}")), bad);
    }

    public static void ReleasesFromBeforeAreRead()
    {
        using var r = new TempRepo(("a.cs", "class A { }\n"));
        r.Feature("x");
        r.Write("b.cs", "class B { }\n");
        r.Record("b");
        r.Repo.ReleaseCreate("r1", ["/x"], "r0");
        r.Repo.Store.Close();
        // As the versions before this one wrote them.
        var (r0, r1) = (Path.Combine(r.Dir, ".git", "cg", "refs", "releases", "r0.json"), Path.Combine(r.Dir, ".git", "cg", "refs", "releases", "r1.json"));
        File.WriteAllText(r0, File.ReadAllText(r0).Replace("\"features\": {}", "\"features\": { \"(import)\": [\"c1\"] }"));
        File.WriteAllText(r1, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(r1).Replace("\"on\": \"r0\"", "\"baseRelease\": \"r0\""), "\"features\": \\{.*?\\}\\s*\\}", "\"features\": { \"x\": [\"c1\", \"c2\"] }", System.Text.RegularExpressions.RegexOptions.Singleline));
        Check.Contains(File.ReadAllText(r0) + File.ReadAllText(r1), "(import)", "the test's own files");
        Check.Contains(File.ReadAllText(r1), "baseRelease", "the test's own files");
        var again = r.Again();
        Check.Equal("r0 on :  | r1 on r0: x", string.Join(" | ", again.Store.AllReleases().Select(x => $"{x.Name} on {x.On}: {string.Join(" ", x.Features.Keys)}")), "they are what they were");
        Check.Equal("r1", again.LatestRelease(), "with the latest one");
        again.ReleaseCreate("r2", ["/x"], "r1");
    }
}

using VersionControl.Engine;
using VersionControl.Resolve;
using VersionControl.Syntax;

namespace ChangeGraph.Tests;

/// <summary>Names the code itself settles are neither links nor guesses, and what nobody can know is still told.</summary>
public static partial class Tests
{
    private static string OpenIn(CodeMap map, string file) => string.Join(" ", map.Loose.Where(l => l.FromFile == file).Select(l => l.Name).Distinct().Order(StringComparer.Ordinal));

    /// <summary>What another feature happens to call the same: every name below is one of its members.</summary>
    private const string Alike = "namespace Shop;\n\npublic class Alike\n{\n    public int One, Two, Ready, Key, Length, Count, Text, Kind, Found, Enter, Single, Input, Item, Shown, Told, Trim;\n}\n";

    public static void NamesTheCodeSettlesAreNoGuesses()
    {
        var map = MapOf(("Alike.cs", Alike), ("Use.cs", """
            using System.Collections.Generic;
            using System.Linq;
            using Avalonia.Input;

            namespace Shop;

            public class Box : System.Exception
            {
                public static (int One, string Two) Pair() => (1, "");

                public int Run(List<(string Key, int Count)> all, string text, KeyEventArgs e)
                {
                    var (Ready, Found) = Pair();
                    var total = Pair().One + Pair().Two.Length + Ready;
                    foreach (var (Text, Kind) in all) total += Kind + Text.Trim().Length;
                    if (text is { Length: > 3 } Item) total += Item.Length;
                    if (e.Key == Avalonia.Input.Key.Enter) total++;
                    total += all.Where(x => x.Count > 1).Sum(x => x.Key.Length);
                    total += all.Select(x => (Shown: x.Key, x.Count)).Single().Shown.Length;
                    return total + Told(1);

                    int Told(int Input) => Input;
                }
            }
            """));
        Check.Equal("", OpenIn(map, "Use.cs"), "nothing is left open");
        Check.Equal("", string.Join(" ", map.Uses.Where(u => u.FromFile == "Use.cs" && u.To.File == "Alike.cs").Select(u => u.To.Name)), "and nothing is taken for the other's");
    }

    /// <summary>
    /// Each folder in SettledSamples is a small project in one language, with a file of names that nothing else means. Every
    /// line says what it uses, as in ResolveSamples, and nothing may be left open: the code says all of it.
    /// </summary>
    public static void WhatTheCodeSaysIsNoGuessInAnyLanguage()
    {
        var only = Environment.GetEnvironmentVariable("CG_LANG");
        var problems = new List<string>();
        foreach (var dir in Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "SettledSamples")).Order(StringComparer.Ordinal))
        {
            var language = Path.GetFileName(dir);
            if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(language)) continue;
            problems.AddRange(CheckSample(dir));
            var map = CodeMap.Of(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Select(f => KeyValuePair.Create(Path.GetRelativePath(dir, f).Replace('\\', '/'), File.ReadAllText(f))), LanguageRegistry.Default);
            problems.AddRange(map.Loose.Select(l => $"{language}/{l.FromFile}:{l.Line + 1}: {l.Name} is left open"));
            problems.AddRange(map.Uses.Where(u => u.To.File.Contains("like.") && !u.FromFile.Contains("like.")).Select(u => $"{language}/{u.FromFile}:{u.Line + 1}: {u.To.Label} is not meant"));
        }
        Check.True(problems.Count == 0, $"{problems.Count} differ\n      " + string.Join("\n      ", problems));
    }

    public static void WhatNobodyCanKnowIsStillTold()
    {
        var map = MapOf(("Alike.cs", Alike), ("Use.cs", """
            namespace Shop;

            public class Use
            {
                public object Run(dynamic any) => any.Shown;
                public object All(System.Collections.Generic.List<dynamic> all) => all[0].Told;
            }
            """));
        Check.Equal("Shown Told", OpenIn(map, "Use.cs"), "a value of any kind, alone and in a list");
    }

    public static void APageKnowsItsOwnMethodsAndWhatIsOnlyText()
    {
        var map = MapOf(("Tick.razor", "<CheckBox Text=\"@Text\" />\n@code {\n    [Parameter] public string Text { get; set; }\n}\n"), ("Alike.cs", "namespace Shop;\n\npublic static class Picks\n{\n    public static int Toggle(int a) => a;\n    public static int Ticked, folder, Choose;\n}\n"),
            ("Use.razor", """
            @using static Shop.Picks

            <Grid Title="Choose a folder. Ticked ones come along" Width="@Wide()" />
            @Row(3)

            @code {
                private int Wide() => 1;

                private RenderFragment Row(int n) => @<Button OnClick="() => Toggle(n)" Text="Ticked. folder">@Mark(n)</Button>;

                private RenderFragment Rows()
                {
                    if (Wide() > 1)
                    {
                        <Text>It can't be (here</Text>
                    }
                    return Row(1);
                }

                private void Toggle(int n) => Mark(n);
                private string Mark(int n) => "";

                private RenderFragment Ticks(int n) => __builder =>
                {
                    var some = n > 0 ? "some" : "none";
                    <DockPanel Tip="@some">
                        <Button Name="@("Tick " + n)" OnClick="() => Tick(n)">
                            <TextBlock Text="@(n == 0 ? " " : "x")" />
                        </Button>
                        @if (n > 1)
                        {
                            <TextBlock Text="@($"{n}/2")" />
                        }
                    </DockPanel>
                };

                private void Tick(int n) => Toggle(n);
            }
            """));
        Check.Equal("", string.Join(" ", map.Uses.Where(u => u.FromFile == "Use.razor" && (u.To.File == "Alike.cs" && u.To.Name != "Picks" || u.To.File == "Tick.razor")).Select(u => $"{u.Line + 1}:{u.To.Name}")), "its own Toggle and Tick are meant");
        Check.Equal("", OpenIn(map, "Use.razor"), "and text is no name");
        Check.True(map.Uses.Any(u => u.FromFile == "Use.razor" && u.Line == 8 && u.To.Name == "Toggle"), "what the markup in its code calls is known");
    }

    /// <summary>The same through features: a branch that only looks like it uses another takes nothing along and says nothing.</summary>
    public static void AReleaseDoesNotGuessAtNamesTheCodeExplains()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { }\n"));
        Work(r, "Other", "Alike.cs", Alike);
        Work(r, "Mine", "Box.cs", "using System.Linq;\n\nnamespace Shop;\n\npublic class Box\n{\n    private static (int One, string Two) Pair() => (1, \"\");\n    public int Run(string[] all) => Pair().One + all.Select(x => (Text: x, Key: 1)).Single().Text.Length;\n}\n");
        var tried = r.Repo.TrialRelease(["/Mine"], "r0");
        Check.Equal("", AlongOf(tried), "nothing comes along");
        Check.Equal("", Told(tried), "and nothing is guessed");
    }

    /// <summary>What a name means can depend on a third feature: then all that is needed is looked at together.</summary>
    public static void AGuessIsLookedAtAgainWithAllThatIsNeeded()
    {
        using var r = new TempRepo(("Page.cs", "namespace Shop;\n\npublic class Page { public int Size; }\n"));
        Work(r, "Parcel", "Parcel.cs", "namespace Shop;\n\npublic class Parcel\n{\n    public int Track() => 1;\n}\n");
        Work(r, "Song", "Song.cs", "namespace Shop;\n\npublic class Song\n{\n    public int Play() => 1;\n    public int Size;\n}\n");
        Work(r, "Cart", "Cart.cs", "namespace Shop;\n\npublic class Cart\n{\n    public Parcel Last() => new();\n    public Page Top() => new();\n}\n");
        Work(r, "Till", "Till.cs", "namespace Shop;\n\npublic class Till\n{\n    public int Run() => new Cart().Last().Track() + new Cart().Top().Size;\n}\n");
        var tried = r.Repo.TrialRelease(["/Till"], "r0");
        Check.Equal("Cart<Till Parcel<Cart,Till", string.Join(" ", AlongOf(tried).Split(' ').Order(StringComparer.Ordinal)), "the cart says whose Track it is");
        Check.Equal("", Told(tried), "and that its Size is no song's");
        InOrder(r, "after looking again");
    }

    /// <summary>The languages as an earlier version had them: a page was one piece of text.</summary>
    private sealed class WithoutPages : GrammarSource
    {
        public override string Fingerprint => "without pages";
        public override string? Read(string path) => BuiltIn.Read(path) is { } text && path == "languages.json" ? text.Replace("\".razor\"", "\".razor-not-yet\"", StringComparison.Ordinal) : BuiltIn.Read(path);
        public override string Describe(string path) => BuiltIn.Describe(path);
    }

    public static void APageRecordedInOnePieceIsNoReasonToWarn()
    {
        const string Page = "<Combo OnChanged=\"Take\" OnClosed=\"Done\" />\n\n@code {\n    int _n;\n\n    void Take(int n)\n    {\n        _n = n;\n    }\n\n    void Done()\n    {\n        _n = 0;\n    }\n}\n";
        using var r = new TempRepo(("Pick.razor", "<p>Pick</p>\n"));
        r.Repo.Store.Close();
        var older = Repository.Open(r.Dir, LanguageRegistry.Load(new WithoutPages()));
        older.FeatureNew("/Form", "r0");
        older.Switch("/Form");
        r.Write("Form.razor", Page);
        Check.Equal(1, older.Record("Form", "test").Changes[0].Ops.Count(o => o.Kind is VersionControl.Model.OpKind.FileAdd or VersionControl.Model.OpKind.UnitAdd), "one piece");
        older.Store.Close();

        r.Again();
        Work(r, "Other", "Other.razor", "<Form />\n\n@code {\n    int Many() => 1;\n}\n");
        r.Repo.Switch("/Form");
        Check.Equal("", Told(r.Repo.TrialRelease(["/Form", "/Other"], "r0")), "its methods are as they were");
        r.Write("Form.razor", Page.Replace("_n = 0;", "_n = -1;"));
        r.Record("Another");
        Check.Equal("", Told(r.Repo.TrialRelease(["/Form", "/Other"], "r0")), "also after it is changed");
        InOrder(r, "after changing it");
    }
}

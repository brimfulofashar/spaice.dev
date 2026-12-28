using ChangeGraph.Engine;
using ChangeGraph.Storage;

namespace ChangeGraph.Tests;

public static partial class Tests
{
    public static void TellsWhatHappenedToASymbol()
    {
        using var r = SomeWork(); // /a and /b have both 'Checked add', /b has 'Checked sub'
        string Of(string name, string? feature = null) => string.Join(" | ", r.Repo.History(name, feature).Select(h => $"{h.Name}{(h.In == "" ? " gone" : h.In != null ? " in " + h.In : "")}: " +
            string.Join(", ", h.Changes.Select(c => (c.Change.Origin == "(import)" ? "start" : c.Change.Intent) + (c.Release != null ? " @" + c.Release : " /" + string.Join("+", c.Features)) + (c.Here ? "" : " elsewhere")).Distinct())));

        r.Repo.Switch("/main");
        Check.Equal("Demo.Calc.Add: Checked add /a+b elsewhere, start @r0", Of("Calc.Add"), "from every feature, the newest first");
        Check.Equal("Demo.Calc.Sub: Checked sub /b elsewhere, start @r0", Of("sub"), "only what is about it");
        Check.Equal("Demo.Calc: Checked sub /b elsewhere, Checked add /a+b elsewhere, start @r0", Of("Calc"), "a class: with what is in it");
        Check.Equal("Demo.Use in a/part: Use it /a/part elsewhere", Of("Use"), "what only another feature has");
        Check.True(Of("notes.txt").Contains("Checked sub /b elsewhere"), "a file");
        Check.Throws<CgException>(() => r.Repo.History("Nowhere"), "Nothing is or was called");

        // Another name, then gone.
        r.Repo.Switch("/a");
        r.Edit("Calc.cs", "int Add(", "int Plus(");
        r.Record("Say plus");
        Check.Equal("Demo.Calc.Plus: Say plus /a, Checked add /a+b, start @r0", Of("Plus"), "by its new name");
        Check.Equal(Of("Plus"), Of("Demo.Calc.Plus"), "in full");
        r.Repo.ReleaseCreate("v1", ["a"], null, false);
        Check.Equal("Demo.Calc.Plus: Say plus @v1, Checked add @v1, start @r0", Of("Plus"), "once it is released");
        r.Repo.Switch("/a/part");
        r.Write("Use.cs", "namespace Demo;\n\npublic class Other\n{\n}\n");
        r.Record("No use any more");
        Check.True(Of("Two").StartsWith("Two gone: ", StringComparison.Ordinal) && Of("Two").Contains("Use it") && Of("Two").Contains("No use any more"), "what is gone: " + Of("Two"));
        Check.Equal(Of("Plus", "a"), Of("Calc.Plus", "a").Replace(" elsewhere", ""), "as seen from another feature");

        // Taken out again: nobody has it, and that is said.
        r.Repo.Switch("/b");
        r.Repo.Withdraw(r.ChangeFor("b", "Sub").Id, reason: "Not now");
        Check.Equal(1, r.Repo.History("Sub").Single().Left, "one that nobody has");
    }
}

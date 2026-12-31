using VersionControl.Engine;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

public static partial class Tests
{
    /// <summary>Only what was edited is staged, and the commit and the index are as git makes them from the whole folder.</summary>
    public static void StagesWhatGitWould()
    {
        if (NoGit()) return;
        using var r = new TempRepo(("keep.txt", "keep\n"), ("edit.txt", "one\n"), ("gone.txt", "gone\n"), ("dir/in.txt", "in\n"), ("file", "file\n"), ("lines.txt", "a\nb\n"), ("back.txt", "back\n"));
        r.Feature("a");
        void Same(string intent, string left = "")
        {
            r.Record(intent);
            var commit = r.Repo.Store.GetFeature("a").Tip!;
            Check.Equal(left, Git(r.Dir, "status", "--porcelain").Trim(), intent + ": nothing is left to stage");
            var recorded = Git(r.Dir, "rev-parse", commit + "^{tree}").Trim();
            Check.Equal(recorded, Git(r.Dir, "write-tree").Trim(), intent + ": the index holds the commit");
            Git(r.Dir, "read-tree", "--empty");
            Git(r.Dir, "add", "-A");
            Check.Equal(recorded, Git(r.Dir, "write-tree").Trim(), intent + ": as git has it");
        }

        r.Write("edit.txt", "two\n");
        r.Write("new/deep/file.txt", "new\n");
        r.Write("bin/out.dll", "ignored\n");
        File.Delete(Path.Combine(r.Dir, "gone.txt"));
        Same("edited, new, deleted and ignored");

        // A folder where a file was, and a file where a folder was.
        File.Delete(Path.Combine(r.Dir, "file"));
        r.Write("file/in.txt", "a folder now\n");
        Directory.Delete(Path.Combine(r.Dir, "dir"), true);
        r.Write("dir", "a file now\n");
        Same("file and folder swapped");

        // Staged with git and then put back: as the commit has it in the folder, but not in the index.
        r.Write("back.txt", "changed\n");
        Git(r.Dir, "add", "back.txt");
        r.Write("back.txt", "back\n");
        r.Write("edit.txt", "three\n");
        Same("staged and put back");

        r.Write(".gitattributes", "*.txt text\n");
        r.Write("lines.txt", "a\r\nb\r\nc\r\n");
        Same("line endings");
        Check.Equal("a\nb\nc\n", Git(r.Dir, "show", "HEAD:lines.txt"), "as the repository stores them");
    }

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

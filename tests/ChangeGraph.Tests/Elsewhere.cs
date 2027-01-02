using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Work on a feature that was done in another folder.</summary>
public static partial class Tests
{
    private const string Cart = "namespace Shop;\n\npublic class Cart\n{\n    public int Pay()\n    {\n        return 1;\n    }\n\n    public int Ship()\n    {\n        return 2;\n    }\n\n    public int Tax()\n    {\n        return 3;\n    }\n}\n";
    private const string Ship = "    public int Ship()\n    {\n        return 2;\n    }\n\n";

    private static TempRepo Till()
    {
        var r = new TempRepo(("Cart.cs", Cart), ("notes.txt", "one\ntwo\nthree\nfour\nfive\n"), ("logo.bin", "a\0b"));
        r.Feature("A", switchTo: false);
        r.Feature("B", switchTo: false);
        r.Repo.Switch("/A");
        return r;
    }

    /// <summary>The tree of a commit with some files as they are given; null takes one away.</summary>
    private static string TreeWith(TempRepo r, string commit, params (string Path, string? Text)[] files)
    {
        var all = r.Repo.Git.FilesOf(commit);
        foreach (var (path, text) in files)
            if (text == null) all.Remove(path);
            else all.Set(path, new GitFile(r.Repo.Git.WriteBlob(System.Text.Encoding.UTF8.GetBytes(text)), GitFiles.Plain, null));
        return r.Repo.Git.WriteTree(all);
    }

    private static string TipOf(TempRepo r, string feature) => r.Repo.Store.GetFeature(feature).Tip!;

    private static string FileAt(TempRepo r, string commit, string path) => r.Repo.Git.FilesOf(commit)[path];

    public static void WorkFromElsewhereGoesIntoItsFeature()
    {
        using var r = Till();
        var (a, b) = (TipOf(r, "A"), TipOf(r, "B"));
        var one = r.Repo.RecordElsewhere("B", b, TreeWith(r, b, ("Cart.cs", Cart.Replace("return 3", "return 30"))), "Tax for b");
        Check.Equal(1, one.Recorded!.Changes.Count, "recorded");
        Check.Equal("A " + a, r.Repo.Head + " " + TipOf(r, "A"), "the folder's feature is left alone");
        Check.Equal(Cart, r.Read("Cart.cs"), "and so are its files");
        var two = r.Repo.RecordElsewhere("A", a, TreeWith(r, a, ("Cart.cs", Cart.Replace("return 1", "return 10"))), "Pay for a");
        Check.Equal(Cart.Replace("return 1", "return 10"), r.Read("Cart.cs"), "the folder follows the feature it holds");
        Check.Equal(0, r.Repo.DirtyFiles().Count, "with nothing left to record");
        Check.Equal(0, r.Repo.RecordElsewhere("A", two.Tip, r.Repo.Git.Commit(two.Tip).Tree, "Nothing").Recorded!.Changes.Count, "no edits, no recording");
        Check.Equal(two.Tip, TipOf(r, "A"), "and no commit");
        Check.Equal("Pay for a", r.Repo.Store.GetChange(two.Recorded!.Changes[0].Id).Intent, "with its own intent");
    }

    public static void WorkFromElsewhereIsPutOnTopOfWhatCameMeanwhile()
    {
        using var r = Till();
        var start = TipOf(r, "A");
        var one = r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("Cart.cs", Cart.Replace("return 1", "return 10")), ("notes.txt", "ONE\ntwo\nthree\nfour\nfive\n")), "First");
        var two = r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("Cart.cs", Cart.Replace("return 3", "return 30")), ("notes.txt", "one\ntwo\nthree\nfour\nFIVE\n"), ("New.cs", "public class New { }\n")), "Second");
        Check.Equal(Cart.Replace("return 1", "return 10").Replace("return 3", "return 30"), r.Read("Cart.cs"), "both");
        Check.Equal("ONE\ntwo\nthree\nfour\nFIVE\n", r.Read("notes.txt"), "in text as well");
        Check.True(File.Exists(Path.Combine(r.Dir, "New.cs")), "and what is new");
        Check.Equal(one.Tip, r.Repo.Git.Commit(two.Tip).Parents.Single(), "one after the other");
        var all = r.Repo.Store.GetFeature("A").Changes.Select(r.Repo.Store.GetChange).ToList();
        Check.Equal("First,Second", string.Join(",", all.Select(c => c.Intent).Distinct()), "each with its own changes");
        Check.Equal(all.Count, r.Repo.Store.AllChanges().Count(c => c.Origin == "A"), "and nothing is left of trying it out");
        Check.Equal(all.Count, r.Again().Store.AllChanges().Count(c => c.Origin == "A"), "on the disk either");
        Check.Equal(0, r.Repo.Status().Conflicts.Count, "no conflicts");
        InOrder(r, "after both");
    }

    public static void TheSameWorkRecordedAgainAddsNothing()
    {
        using var r = Till();
        var start = TipOf(r, "A");
        // Blank lines at the end and code that both added: putting the two together would have doubled some of it.
        var tree = TreeWith(r, start, ("Cart.cs", Cart.Replace("return 3", "return 30")), ("New.cs", "namespace Shop;\n\n/// <summary>New.</summary>\npublic class New\n{\n    public int A() => 1;\n\n    public int B() => 2;\n}\n\n\npublic class More { }\n"), ("page.razor", "<p>\n\n    one\n</p>\n\n@code {\n    int x;\n\n    int Y() => x;\n}\n"), ("notes.txt", null));
        var one = r.Repo.RecordElsewhere("A", start, tree, "First");
        var two = r.Repo.RecordElsewhere("A", start, tree, "First");
        Check.Equal(one.Tip, two.Tip, "no commit");
        Check.Equal(0, two.Recorded!.Changes.Count + two.Clashing.Count, "and nothing recorded");
        // With a little more, only that is added.
        var three = r.Repo.RecordElsewhere("A", start, r.Repo.Git.WriteTree(With(r.Repo.Git.FilesOf(one.Tip), "Cart.cs", Cart.Replace("return 3", "return 30").Replace("return 1", "return 10"))), "Second");
        Check.Equal(FileAt(r, one.Tip, "New.cs") + FileAt(r, one.Tip, "page.razor"), FileAt(r, three.Tip, "New.cs") + FileAt(r, three.Tip, "page.razor"), "the files that are the same stay as they are");
        Check.Contains(FileAt(r, three.Tip, "Cart.cs"), "return 10;", "the rest is there");

        GitFiles With(GitFiles files, string path, string text)
        {
            var all = files.Copy();
            all.Set(path, new GitFile(r.Repo.Git.WriteBlob(System.Text.Encoding.UTF8.GetBytes(text)), GitFiles.Plain, null));
            return all;
        }
    }

    /// <summary>A virus scanner looks at files right after they were written. Only Windows refuses others meanwhile.</summary>
    public static void AFileThatIsOpenElsewhereDoesNotStopARecording()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var r = Till();
        FileStream Hold(string path, FileShare others = FileShare.None) => new(Path.Combine(r.Dir, path), FileMode.Open, FileAccess.Read, others);
        var start = TipOf(r, "A");
        var held = Hold("Cart.cs");
        var later = Task.Run(() => { Thread.Sleep(400); held.Dispose(); });
        var one = r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("Cart.cs", Cart.Replace("return 1", "return 10"))), "First");
        later.Wait();
        Check.Contains(r.Read("Cart.cs"), "return 10;", "it waits for a while");
        Check.Equal(1, one.Recorded!.Changes.Count, "recorded");

        var two = WhileHeld();
        Check.Equal(1, two.Recorded!.Changes.Count, "recorded although the file could not be written");
        Check.Equal(two.Tip, TipOf(r, "A"), "the feature has it");
        Check.Contains(string.Join("; ", r.Repo.Notes), "It is recorded all the same", "and it is said");
        r.Repo.Switch("/A");
        Check.Contains(r.Read("Cart.cs"), "return 100;", "the next command writes it");
        Check.Equal(0, r.Repo.DirtyFiles().Count, "with nothing left to record");

        Repository.ElsewhereResult WhileHeld()
        {
            using var _ = Hold("Cart.cs", FileShare.Read);
            return r.Repo.RecordElsewhere("A", one.Tip, TreeWith(r, one.Tip, ("Cart.cs", Cart.Replace("return 1", "return 100"))), "Second");
        }
    }

    public static void WorkFromElsewhereThatClashesIsNotRecorded()
    {
        using var r = Till();
        var start = TipOf(r, "A");
        Repository.ElsewhereResult Record(string intent, params (string, string?)[] files) => r.Repo.RecordElsewhere("A", start, TreeWith(r, start, files), intent);
        r.Repo.Switch("/B");
        var first = Record("First", ("Cart.cs", Cart.Replace("return 1", "return 10").Replace("return 2", "return 20")), ("notes.txt", "uno\ntwo\nthree\nfour\nfive\n"), ("logo.bin", "a\0c"), ("Same.cs", "public class Same { public int X() => 1; }\n"));

        var same = Record("Second", ("Cart.cs", Cart.Replace("return 1", "return 100").Replace("return 3", "return 30")));
        Check.True(same.Recorded == null && TipOf(r, "A") == first.Tip && same.Tip == first.Tip, "nothing is recorded");
        Check.Equal("Cart.cs", string.Join(",", same.Clashing), "it says where");
        var text = FileAt(r, same.Together!, "Cart.cs");
        Check.True(text.Contains("<<<<<<< in the feature now\n") && text.Contains(">>>>>>> this work\n") && text.Contains("return 10;") && text.Contains("return 100;"), "both are marked:\n" + text);
        Check.True(text.Contains("return 20;") && text.Contains("return 30;"), "what doesn't clash is put together");

        // Settled, it goes on what the feature has now.
        var settled = r.Repo.RecordElsewhere("A", same.Tip, TreeWith(r, same.Tip, ("Cart.cs", Cart.Replace("return 1", "return 110").Replace("return 2", "return 20").Replace("return 3", "return 30"))), "Second");
        Check.Equal(first.Tip, r.Repo.Git.Commit(settled.Tip).Parents.Single(), "after the first");
        r.Repo.Switch("/A");
        Check.True(r.Read("Cart.cs").Contains("return 110;"), "as it was settled");
        r.Repo.Switch("/B");

        Check.Equal("notes.txt", string.Join(",", Record("Text", ("notes.txt", "eins\ntwo\nthree\nfour\nfive\n")).Clashing), "lines of a text");
        var logo = Record("Logo", ("logo.bin", "a\0d"));
        Check.Equal("logo.bin a\0d", string.Join(",", logo.Clashing) + " " + System.Text.Encoding.UTF8.GetString(r.Repo.Git.FilesOf(logo.Together!).Get("logo.bin")!.Read!()), "a file that is no text stays as the work has it");
        var twin = Record("Same", ("Same.cs", "public class Same { public int X() => 2; }\n"));
        Check.True(twin.Recorded == null ? twin.Clashing.Contains("Same.cs") : FileAt(r, twin.Tip, "Same.cs").Contains("=> 2"), "two new files of one name");
    }

    public static void WorkFromElsewhereDoesNotLoseWhatTheOtherSideRemovedOrChanged()
    {
        using var r = Till();
        var start = TipOf(r, "A");
        Repository.ElsewhereResult Record(string feature, string intent, params (string, string?)[] files) => r.Repo.RecordElsewhere(feature, start, TreeWith(r, start, files), intent);
        r.Repo.Switch("/B");
        // One changes what the other has removed.
        Record("A", "Remove", ("Cart.cs", Cart.Replace(Ship, "")), ("notes.txt", null));
        var changed = Record("A", "Change", ("Cart.cs", Cart.Replace("return 2", "return 20")), ("notes.txt", "one\ntwo\nthree\nfour\nfive\nsix\n"));
        Check.Equal("Cart.cs,notes.txt", string.Join(",", changed.Clashing), "changed here, removed there");
        Check.True(FileAt(r, changed.Together!, "Cart.cs").Contains("return 20;") && FileAt(r, changed.Together!, "Cart.cs").Contains("<<<<<<<"), "marked line by line");
        Check.True(FileAt(r, changed.Together!, "notes.txt").Contains("six"), "the file is there to decide about");
        // And the other way round.
        Record("B", "Change", ("Cart.cs", Cart.Replace("return 2", "return 20")), ("notes.txt", "one\ntwo\nthree\nfour\nfive\nsix\n"));
        var removed = Record("B", "Remove", ("Cart.cs", Cart.Replace(Ship, "")), ("notes.txt", null));
        Check.Equal("Cart.cs,notes.txt", string.Join(",", removed.Clashing), "removed here, changed there");
        Check.True(FileAt(r, removed.Together!, "Cart.cs").Contains("return 20;"), "with what the other has");
    }

    public static void WorkFromElsewhereLeavesEditsInTheFolderAlone()
    {
        using var r = Till();
        var start = TipOf(r, "A");
        r.Write("notes.txt", "mine\n");
        Check.Throws<CgException>(() => r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("notes.txt", "theirs\n")), "Same file"), "unrecorded edits in notes.txt");
        Check.Equal(start, TipOf(r, "A"), "nothing is recorded");
        r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("Cart.cs", Cart.Replace("return 1", "return 10"))), "Another file");
        Check.Equal("mine\n", r.Read("notes.txt"), "still there");
        Check.True(r.Read("Cart.cs").Contains("return 10;"), "beside the new work");
        Check.Equal("notes.txt", string.Join(",", r.Repo.DirtyFiles()), "and still to be recorded");
        // The same edit in both is no reason to refuse.
        Check.True(r.Repo.RecordElsewhere("A", TipOf(r, "A"), TreeWith(r, TipOf(r, "A"), ("notes.txt", r.Read("notes.txt"))), "Same edit").Recorded?.Changes.Count > 0, "the same edit is recorded");
        Check.Equal("", string.Join(",", r.Repo.DirtyFiles()), "and it is no edit any more");
        r.Write("notes.txt", "mine again\n");
        r.Record("By hand");
        Check.True(r.Read("Cart.cs").Contains("return 10;"), "which takes nothing back");
    }

    public static void WorkFromElsewhereReachesNestedFeatures()
    {
        using var r = Till();
        r.Feature("A/Sub", switchTo: false);
        var (sub, start) = (TipOf(r, "A/Sub"), TipOf(r, "A"));
        r.Repo.RecordElsewhere("A", start, TreeWith(r, start, ("Cart.cs", Cart.Replace("return 1", "return 10"))), "In the parent");
        Check.True(FileAt(r, TipOf(r, "A/Sub"), "Cart.cs").Contains("return 10;"), "a nested feature gets it");
        r.Repo.RecordElsewhere("A/Sub", sub, TreeWith(r, sub, ("Cart.cs", Cart.Replace("return 3", "return 30"))), "In the nested one");
        var text = FileAt(r, TipOf(r, "A/Sub"), "Cart.cs");
        Check.True(text.Contains("return 10;") && text.Contains("return 30;"), "both");
        Check.True(!FileAt(r, TipOf(r, "A"), "Cart.cs").Contains("return 30;"), "the parent doesn't get the nested one's");
        Check.Equal("In the nested one", string.Join(",", r.Repo.Store.GetFeature("A/Sub").Changes.Select(r.Repo.Store.GetChange).Select(c => c.Intent).Distinct()), "nor is the parent's work the nested one's");
    }
}

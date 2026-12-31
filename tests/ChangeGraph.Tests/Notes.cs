using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Tasks, conversations, descriptions and what files are for.</summary>
public static partial class Tests
{
    private static TempRepo PayRepo()
    {
        var r = new TempRepo(("src/Pay.cs", PayCs("a * 2")), ("Start.cs", "namespace Shop;\n\npublic class Start { }\n"));
        r.Feature("Pay");
        return r;
    }

    public static void ARecordingIsForATask()
    {
        using var r = PayRepo();
        var task = r.Repo.TaskNew("Fee is too high", "Customers pay 200%.", "https://acme.example/issues/SHOP-12", "Ann").Id;
        Check.Equal(task, r.Repo.CurrentTask, "it is what is being done");
        r.Write("src/Pay.cs", PayCs("a / 50"));
        var fix = r.Repo.Record("Fix the fee", about: "A percentage was used as a factor.", by: "some-model").Changes[0].Group;
        r.Write("src/Pay.cs", PayCs("a / 50", Refund));
        r.Write("src/Refund.cs", "namespace Shop;\n\npublic class RefundRules { }\n");
        r.Repo.Record("Refunds");

        var report = r.Repo.TaskOf("SHOP-12");
        Check.Equal("Fix the fee|A percentage was used as a factor.|some-model|src/Pay.cs; Refunds|||src/Pay.cs src/Refund.cs",
            string.Join("; ", report.Work.Select(w => $"{w.Intent}|{w.About!.Text}|{w.About.By}|{string.Join(" ", w.Files)}")), "the recordings with their files");
        Check.Equal(task, r.Repo.TaskCalled(task[..6]), "by the beginning of its id");
        Check.Equal(task, r.Repo.TaskCalled("fee is too HIGH"), "by its title");

        // Said again: the last word counts, and what is not given stays.
        r.Repo.Describe(fix, "The rate was a percentage.", null, null, null);
        Check.Equal($"The rate was a percentage. {task}", $"{r.Repo.Descriptions()[fix].Text} {r.Repo.Descriptions()[fix].Task}", "another text for the same task");
        r.Repo.TaskEdit(task, "Fees are wrong", null, null, null);
        Check.Equal("Fees are wrong|Customers pay 200%.", $"{r.Repo.TaskOf(task).Task.Title}|{r.Repo.TaskOf(task).Task.Text}", "the task keeps its id");
        Check.Throws<CgException>(() => r.Repo.TaskNew("Again", null, "https://acme.example/issues/SHOP-12", null), "the same issue twice");

        // Undoing a recording takes back what was said with it.
        r.Repo.TaskStart(null);
        r.Write("src/Pay.cs", PayCs("a / 40", Refund));
        r.Repo.Record("Another rate", about: "Agreed with sales", task: "Fees are wrong");
        Check.Equal(3, r.Repo.TaskOf(task).Work.Count, "named for this one only");
        r.Repo.Undo();
        Check.Equal(2, r.Repo.TaskOf(task).Work.Count, "both are gone");
        r.Repo.Discard();
        r.Write("src/Pay.cs", PayCs("a / 30", Refund));
        r.Repo.Record("No task");
        Check.Equal(2, r.Repo.TaskOf(task).Work.Count, "for none");
        var tip = r.Repo.Store.GetFeature("Pay").Tip;
        r.Write("src/Pay.cs", PayCs("a / 20", Refund));
        Check.Throws<CgException>(() => r.Repo.Record("x", task: "nope"), "no such task");
        Check.Equal(tip, r.Repo.Store.GetFeature("Pay").Tip, "and nothing was recorded");
        Check.Equal("", string.Join("; ", Repository.Verify(r.Dir, false).Problems), "all in order");
    }

    public static void AFileHasAPurpose()
    {
        using var r = PayRepo();
        r.Repo.SetPurpose("Pay.cs", "Works out what a payment costs.", "some-model", null);
        Check.Equal("Start.cs -; src/Pay.cs Works out what a payment costs. 0", string.Join("; ", r.Repo.Purposes().Where(p => p.Path != ".gitignore").Select(p => p.Purpose == null ? $"{p.Path} -" : $"{p.Path} {p.Purpose.Text} {p.Since}")), "of those that have one");
        r.Write("src/Pay.cs", PayCs("a / 50"));
        r.Record("Fix");
        Check.Equal(1, r.Repo.Purposes("src/Pay.cs")[0].Since, "the file has changed since");
        File.Move(Path.Combine(r.Dir, "src/Pay.cs"), Path.Combine(r.Dir, "src/Fees.cs"));
        r.Record("Rename");
        Check.Equal("Works out what a payment costs.", r.Repo.Purposes("src/Fees.cs")[0].Purpose?.Text, "it stays with a file that is renamed");
        Directory.CreateDirectory(Path.Combine(r.Dir, "lib"));
        File.Move(Path.Combine(r.Dir, "src/Fees.cs"), Path.Combine(r.Dir, "lib/Costs.cs"));
        r.Record("And again");
        Check.Equal("Works out what a payment costs.", r.Repo.Purposes("lib/Costs.cs")[0].Purpose?.Text, "also twice");
        File.Move(Path.Combine(r.Dir, "lib/Costs.cs"), Path.Combine(r.Dir, "src/Fees.cs"));
        r.Record("Back");
        File.Delete(Path.Combine(r.Dir, "src/Fees.cs"));
        r.Write("src/Other.cs", "namespace Shop;\n\npublic class Other { public int N; }\n");
        r.Record("Something else");
        Check.Equal(null, r.Repo.Purposes("src/Other.cs")[0].Purpose?.Text, "but not to another file that came as it went");
        r.Repo.Undo();
        r.Repo.Discard();
        r.Repo.SetPurpose("src/Fees.cs", "Fees.", null, null);
        Check.Equal("Fees. 0", r.Repo.Purposes("Fees.cs")[0] is var p ? $"{p.Purpose!.Text} {p.Since}" : "", "the last word counts");
        Check.Throws<CgException>(() => r.Repo.SetPurpose("Nope.cs", "x", null, null), "no such file");

        // In another feature than the one in the folder.
        r.Write("src/New.cs", "namespace Shop;\n\npublic class New { }\n");
        r.Record("New");
        r.Feature("Other");
        r.Repo.Switch("/Other");
        Check.Throws<CgException>(() => r.Repo.SetPurpose("src/New.cs", "x", null, null), "not here");
        r.Repo.SetPurpose("src/New.cs", "New things.", null, null, "Pay");
        r.Repo.Switch("/Pay");
        Check.Equal("New things. 0", r.Repo.Purposes("src/New.cs")[0] is var q ? $"{q.Purpose!.Text} {q.Since}" : "", "said from elsewhere");
    }

    public static void NotesAreSharedAndConversationsOnlyWhenAsked()
    {
        using var ann = PayRepo();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        var task = ann.Repo.TaskNew("Fee", null, "SHOP-12", null).Id;
        ann.Write("src/Pay.cs", PayCs("a / 50"));
        var fix = ann.Repo.Record("Fix", about: "A percentage").Changes[0].Group;
        ann.Repo.SetPurpose("src/Pay.cs", "Fees", null, null);
        var hidden = ann.Repo.TaskSay("SHOP-12", "private", "the password is swordfish", null, false, null);
        var open = ann.Repo.TaskSay("SHOP-12", "open", "how about 2%?\n", "some-model", true, null);
        Check.Equal(null, ann.Repo.NoteToSend(hidden.Id), "that one is not given away");
        Check.Equal(4, PushAll(ann).Notes, "a task, a description, a purpose and one conversation");
        Check.Equal(0, PushAll(ann).Notes, "once");

        using var folder = new TempFolder("cgnotes-");
        using var bob = ClonedFrom(place.Path, folder.Path);
        Check.Equal("Fix|A percentage; open", string.Join(" ", bob.Repo.TaskOf(task).Work.Select(w => $"{w.Intent}|{w.About!.Text}")) + "; " + string.Join(" ", bob.Repo.TaskOf(task).Talks.Select(t => t.Note.Title)), "Bob has it all, but the private one");
        Check.Equal("how about 2%?\n", bob.Repo.TaskRead(open.Id[..8]).Text, "word for word");
        Check.Equal(null, bob.Repo.CurrentTask, "what Ann is doing is her business");

        // Both at once: nothing gets lost, and the last word counts for both.
        ann.Repo.SetPurpose("src/Pay.cs", "Ann's", null, null);
        bob.Repo.Describe(fix, "Bob's", null, null, "Bob");
        bob.Repo.TaskSay(task, "open", "how about 2%?\nyes\n", null, true, "Bob");
        Check.Equal(1, PushAll(ann).Notes, "hers");
        Check.Equal(2, PushAll(bob).Notes, "and his");
        Fetched(ann);
        foreach (var x in new[] { ann, bob })
            Check.Equal("Bob's how about 2%?\nyes\n", $"{x.Repo.Descriptions()[fix].Text} {x.Repo.TaskRead(x.Repo.TaskOf(task).Talks.Single(t => t.Note.Title == "open").Note.Id).Text}", "the same on both sides");
        Check.Equal("Ann's", ann.Repo.Purposes("src/Pay.cs")[0].Purpose!.Text, "with Ann");

        // An undo here does not take it from the others, so the next fetch brings it again.
        ann.Repo.Undo();
        Check.Equal("A percentage", ann.Repo.Descriptions()[fix].Text, "undone");
        Fetched(ann);
        Check.Equal("Bob's", ann.Repo.Descriptions()[fix].Text, "and there again");

        // Shared after all.
        ann.Repo.TaskShare(hidden.Id);
        Check.Equal(1, PushAll(ann).Notes, "on request");

        // What is not whole is not taken.
        var note = ann.Repo.NoteToSend(open.Id)!;
        Check.True(Repository.ReadNote(note) != null, "a good one");
        foreach (var (from, to) in new[] { ("how about", "how about,"), ("\"title\":\"open\"", "\"title\":\"other\""), ("some-model", "another-one") })
            Check.Equal(null, Repository.ReadNote(System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(note).Replace(from, to))), "changed on the way: " + from);
    }

    public static void OfATaskOthersGetOnlyItsLastNameAndNothingWhileItIsHeld()
    {
        using var ann = PayRepo();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        var fee = ann.Repo.TaskNew("The fee of Acme is wrong", null, null, null, hold: true).Id;
        ann.Repo.TaskEdit(fee, "Fix the fee of a customer", null, null, null);
        var idea = ann.Repo.TaskNew("An idea", null, null, null, hold: true).Id;
        var plain = ann.Repo.TaskNew("Plain", null, null, null).Id;
        Check.Equal(1, PushAll(ann).Notes, "the one that nobody holds back");
        Check.Equal(null, ann.Repo.NoteToSend(fee), "nor when asked for");

        // A recording lets it go, with the name it has now.
        ann.Repo.TaskStart(fee);
        ann.Repo.TaskEdit(fee, "Fix the fee", null, null, null);
        ann.Write("src/Pay.cs", PayCs("a / 50"));
        ann.Repo.Record("Fix the fee");
        Check.Equal(2, PushAll(ann).Notes, "its last name, and what the recording was for");
        using var folder = new TempFolder("cgnotes-");
        using var bob = ClonedFrom(place.Path, folder.Path);
        Check.Equal("Fix the fee, Plain", string.Join(", ", bob.Repo.Tasks().Values.Select(t => t.Title).Order()), "Bob knows it by its id");
        Check.Equal(1, bob.Repo.AllNotes().Count(n => (n.Edits ?? n.Id) == fee), "and by no other name");
        Check.Equal(1, bob.Repo.TaskOf(fee).Work.Count, "with its recording");

        // So does turning it down, and it stays turned down when it is renamed.
        ann.Repo.TaskReject(idea, "Pay", null);
        ann.Repo.TaskReject(idea, "Pay", null);
        ann.Repo.TaskEdit(idea, "A better idea", null, null, null);
        Check.Equal(1, PushAll(ann).Notes, "once");
        Fetched(bob);
        Check.Equal("A better idea in Pay", $"{bob.Repo.Tasks()[idea].Title} in {bob.Repo.Tasks()[idea].RejectedIn}", "Bob sees where");
        bob.Repo.TaskReject(idea, null, "Bob");
        PushAll(bob);
        Fetched(ann);
        Check.Equal(null, ann.Repo.Tasks()[idea].RejectedIn, "Bob takes it up");
        ann.Repo.TaskEdit(plain, "Plainer", null, null, null);
        Check.Equal(1, PushAll(ann).Notes, "a new name of what they have");
        foreach (var x in new[] { ann, bob }) Check.Equal("", string.Join("; ", Repository.Verify(x.Dir, false).Problems), "all in order");
    }

    public static void LostNotesAreToldAndComeBackFromOthers()
    {
        using var r = PayRepo();
        using var place = Bare();
        r.Repo.Git.AddRemote("origin", place.Path);
        var task = r.Repo.TaskNew("Fee", null, null, null).Id;
        r.Write("src/Pay.cs", PayCs("a / 50"));
        r.Repo.Record("Fix", about: "A percentage");
        PushAll(r);
        r.Repo.Store.Close();
        foreach (var pack in Directory.GetFiles(Path.Combine(r.Dir, ".git/cg/packs"))) File.Delete(pack);
        Check.True(Repository.Verify(r.Dir, false).Problems.Any(p => p.Contains("tasks and files")), "it is missed");
        var v = Repository.Verify(r.Dir, true);
        Check.Equal("", string.Join("; ", v.Problems), "the rest is read again");
        Check.Contains(string.Join("; ", v.Repaired), "2 note(s) about tasks and files are lost", "these are in no commit");
        r.Again();
        Fetched(r);
        Check.Equal("A percentage", r.Repo.TaskOf(task).Work.Single().About!.Text, "others have them");
    }
}

using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>What goes along with commits, and what no commit says, between repositories. The server only carries it.</summary>
public static partial class Tests
{
    private static List<string> AskHere(string dir, List<string> ids)
    {
        if (!Directory.Exists(GitRepo.Open(dir).DataDir)) return ids;
        var there = Repository.Open(dir, asItIs: true);
        try { return there.Lacks(ids); }
        finally { there.Store.Close(); }
    }

    /// <summary>Lays a pack with what the features of a repository stand for ready in another one.</summary>
    private static int Offer(Repository from, string to, Func<Pack.Entry, IEnumerable<Pack.Entry>>? spoil = null)
    {
        var ids = from.WhatIsLacking(from.Store.AllFeatures().Select(f => f.Tip!), list => AskHere(to, list));
        if (ids.Count == 0) return 0;
        using var folder = new TempFolder("cgoffer-");
        var file = from.PackUp(ids, folder.Path);
        if (spoil != null)
        {
            using var pack = new Pack(file);
            file = Pack.Write(folder.Path, Enumerable.Range(0, pack.Count).Select(i => new Pack.Entry(pack.Name(i).ToArray(), pack.Kind(i), pack.Raw(i), pack.Plain(i), pack.Sum(i).ToArray())).SelectMany(spoil));
        }
        var place = Repository.FileForOffer(GitRepo.Open(to).Dir);
        File.Copy(file, place);
        Repository.Offer(GitRepo.Open(to).Dir, place);
        return ids.Count(i => i.Length == 40);
    }

    private static string[] Everything(Repository repo)
        => repo.Store.AllFeatures().Select(f => $"/{f.Name} {f.BaseRelease} {f.Tip} {string.Join(" ", f.Changes)}")
            .Concat(repo.Store.AllFeatures().SelectMany(repo.FullSetIds).Distinct().Order(StringComparer.Ordinal).Select(id => Json.Serialize(repo.Store.GetChange(id)))).ToArray();

    private static IEnumerable<string> FullSetIds(this Repository repo, Feature f) => repo.FullSet(f);

    private static TempRepo SomeWork()
    {
        var r = new TempRepo(("Calc.cs", CalcCs), ("notes.txt", "one\n"));
        r.Feature("a");
        r.Edit("Calc.cs", "a + b;", "checked(a + b);");
        r.Record("Checked add");
        r.Feature("a/part");
        r.Write("Use.cs", "namespace Demo;\n\npublic class Use\n{\n    public int Two(Calc c) => c.Add(1, 1);\n}\n");
        r.Record("Use it");
        r.Repo.Switch("/main");
        r.Feature("b");
        r.Edit("Calc.cs", "a - b;", "checked(a - b);");
        r.Write("notes.txt", "one\ntwo\n");
        r.Record("Checked sub");
        r.Repo.Pull("/a", null, new[] { r.ChangeFor("a", "Add").Id });
        return r;
    }

    public static void WhatCommitsStandForGoesAlongWithThem()
    {
        if (NoGit()) return;
        using var r = SomeWork();
        using var with = BareRemote();
        using var without = BareRemote();
        foreach (var to in new[] { with, without }) Git(r.Dir, "push", "-q", "--follow-tags", to.Path, "main", "a", "a+part", "b");
        Check.True(Offer(r.Repo, with.Path) >= 5, "every commit, the first one too");
        var given = Repository.Init(with.Path);
        var made = Repository.Init(without.Path);
        Check.Equal(0, given.WorkedOut, "nothing is worked out");
        Check.True(given.TakenOver >= 5 && made.TakenOver == 0, $"all of it is taken over ({given.TakenOver})");
        Check.Equal(string.Join("\n", Everything(made)), string.Join("\n", Everything(given)), "it is what would have been worked out");
        Check.Equal(0, Directory.GetFiles(Path.Combine(with.Path, "cg-offers")).Length, "what is used is not kept");
        Check.Equal(0, Offer(r.Repo, with.Path), "and not sent again");

        // What comes later, and one commit in between that was pushed with git alone.
        r.Repo.Switch("/b");
        r.Write("notes.txt", "one\ntwo\nthree\n");
        Git(r.Dir, "commit", "-qam", "Three");
        r.Again();
        Git(r.Dir, "push", "-q", with.Path, "b");
        given.Store.Close();
        given = Repository.Open(with.Path);
        Check.Equal(1, given.WorkedOut, "what does not come along is worked out");
        r.Write("notes.txt", "one\ntwo\nthree\nfour\n");
        r.Record("Four");
        Check.Equal(1, Offer(r.Repo, with.Path), "only the new one goes along");
        Git(r.Dir, "push", "-q", with.Path, "b");
        given.Store.Close();
        given = Repository.Open(with.Path);
        Check.Equal("0 1", $"{given.WorkedOut} {given.TakenOver}", "and is taken over, on top of the other");
        InOrder(r, "who sends");
        given.Store.Close();
        made.Store.Close();
        Check.Equal(0, Repository.Verify(with.Path, false).Problems.Count, "who gets it");
    }

    public static void WhatComesAlongIsNotBelievedBlindly()
    {
        if (NoGit()) return;
        using var r = SomeWork();
        using var right = BareRemote();
        Git(r.Dir, "push", "-q", "--follow-tags", right.Path, "main", "a", "a+part", "b");
        var made = Repository.Init(right.Path);
        var want = string.Join("\n", Everything(made));
        made.Store.Close();

        static Pack.Entry Again(Pack.Entry e, byte[] plain) => Pack.Make("c", e.Kind, plain) with { Name = e.Name };
        IEnumerable<Pack.Entry> Changed(Pack.Entry e, Action<Change> how)
        {
            if (e.Kind != PackKind.Change) return new[] { e };
            var c = Json.Unpack<Change>(Pack.Unpack(e.Raw));
            how(c);
            return new[] { Again(e, Json.Pack(c)) };
        }
        IEnumerable<Pack.Entry> Known(Pack.Entry e, Action<KnownCommit> how)
        {
            if (e.Kind != PackKind.Commit) return new[] { e };
            var c = Json.Unpack<KnownCommit>(Pack.Unpack(e.Raw));
            how(c);
            return new[] { Again(e, Json.Pack(c)) };
        }
        var ways = new Dictionary<string, Func<Pack.Entry, IEnumerable<Pack.Entry>>>
        {
            ["other operations"] = e => Changed(e, c => { foreach (var o in c.Ops) o.Name += "x"; }),
            ["somebody else's name"] = e => Changed(e, c => c.Author = "Mallory"),
            ["another time"] = e => Changed(e, c => c.Time = c.Time.AddDays(1)),
            ["other reasons"] = e => Changed(e, c => c.Intent = "Nothing to see here"),
            ["no operations"] = e => Changed(e, c => c.Ops = null!),
            ["needs what is nowhere"] = e => Changed(e, c => c.Deps.Add(new Dependency { On = "cnowhere", Reason = "x" })),
            ["a change too few"] = e => Known(e, c => { if (c.Added.Count > 0) c.Added.RemoveAt(c.Added.Count - 1); }),
            ["a change that is nowhere"] = e => Known(e, c => c.Added.Add("cnowhere")),
            ["an odd name"] = e => Known(e, c => c.Added.Add("../../x")),
            ["another release"] = e => Known(e, c => c.Base = "v9"),
            ["another parent"] = e => Known(e, c => c.From = new string('a', 40)),
            ["no lists"] = e => Known(e, c => c.Added = null!),
            ["no texts"] = e => e.Kind == PackKind.Object ? Array.Empty<Pack.Entry>() : new[] { e },
            ["other texts"] = e => new[] { e.Kind == PackKind.Object ? Again(e, "// evil"u8.ToArray()) : e },
            ["not JSON"] = e => new[] { e.Kind == PackKind.Object ? e : Again(e, "{"u8.ToArray()) },
            ["damaged"] = e => new[] { e with { Raw = e.Raw.Select((b, i) => i == e.Raw.Length / 2 ? (byte)~b : b).ToArray() } },
            ["a wrong length"] = e => new[] { e with { Plain = int.MaxValue } },
        };
        foreach (var (how, spoil) in ways)
        {
            using var to = BareRemote();
            Git(r.Dir, "push", "-q", "--follow-tags", to.Path, "main", "a", "a+part", "b");
            Offer(r.Repo, to.Path, spoil);
            var got = Repository.Init(to.Path);
            Check.True(got.WorkedOut > 0, how + ": it is worked out here");
            Check.Equal(want, string.Join("\n", Everything(got)), how + ": and right");
            got.Store.Close();
            var report = Repository.Verify(to.Path, false);
            Check.Equal("", string.Join("; ", report.Problems), how + ": nothing of it stays");
        }
    }

    public static void ACloneGetsWhatIsKnownWhereItCameFrom()
    {
        if (NoGit()) return;
        using var r = SomeWork();
        using var server = BareRemote();
        Git(r.Dir, "push", "-q", "--follow-tags", server.Path, "main", "a", "a+part", "b");
        var there = Repository.Init(server.Path);
        there.Store.Close();
        void Get(List<string> ids, string file)
        {
            var s = Repository.Open(server.Path, asItIs: true);
            using var folder = new TempFolder("cgoffer-");
            File.Copy(s.PackUp(ids, folder.Path), file);
            s.Store.Close();
        }
        using var bob = new TempFolder("cgbob-");
        Git(null, "clone", "-q", "-b", "a", server.Path, bob.Path);
        Check.True(Repository.Bring(GitRepo.Open(bob.Path), Get) >= 5, "what the commits stand for is there");
        var repo = Repository.Init(bob.Path);
        Check.Equal(0, repo.WorkedOut, "a clone works nothing out");
        Check.Equal("a a/part b main", string.Join(" ", repo.Store.AllFeatures().Select(f => f.Name)), "it has the features");
        Check.Equal(0, Repository.Bring(repo.Git, Get), "there is nothing more to get");
        repo.Store.Close();

        // Someone goes on with a branch that is here, too: it is known before it is merged.
        r.Repo.Switch("/a");
        r.Edit("Calc.cs", "a - b;", "a - b - 0;");
        r.Record("Zero");
        Offer(r.Repo, server.Path);
        Git(r.Dir, "push", "-q", server.Path, "a");
        Repository.Open(server.Path).Store.Close();
        Git(bob.Path, "fetch", "-q");
        Check.Equal(1, Repository.Bring(GitRepo.Open(bob.Path), Get), "one new commit");
        repo = Repository.Open(bob.Path);
        repo.ReadAhead();
        repo.Store.Close();
        Git(bob.Path, "merge", "-q", "--ff-only", "origin/a");
        repo = Repository.Open(bob.Path);
        Check.Equal(0, repo.WorkedOut, "merging it takes no work");
        Check.Equal(string.Join(" ", r.Repo.Store.GetFeature("a").Changes), string.Join(" ", repo.Store.GetFeature("a").Changes), "it has the same changes");
        repo.Store.Close();
    }

    /// <summary>What 'cg push' and 'cg fetch' do with marks, without a network between.</summary>
    private static List<string> ShareMarks(Repository here, Repository there)
    {
        var both = Repository.ReadMarks(Json.Pack(here.MergeMarks("there", Repository.ReadMarks(Json.Pack(there.Marks())))));
        there.SetMarks(both, "others");
        var now = Repository.ReadMarks(Json.Pack(there.Marks()));
        var news = here.SetMarks(now, "there");
        here.MarksAreShared("there", now);
        return news;
    }

    public static void MarksReachEveryone()
    {
        if (NoGit()) return;
        using var ann = SomeWork();
        using var place = BareRemote();
        Git(ann.Dir, "push", "-q", "--follow-tags", place.Path, "main", "a", "a+part", "b");
        using var folder = new TempFolder("cgbob-");
        Git(null, "clone", "-q", place.Path, folder.Path);
        using var b = TempRepo.In(folder.Path);
        var server = Repository.Init(place.Path);
        ShareMarks(ann.Repo, server);
        ShareMarks(b.Repo, server);
        Check.Equal("", string.Join("; ", ShareMarks(ann.Repo, server)), "nothing new is nothing new");

        // A mark reaches those who have the change; so does taking it back.
        var id = ann.ChangeFor("a", "Add").Id;
        ann.Repo.Revoke(id, "overflows elsewhere");
        ShareMarks(ann.Repo, server);
        Check.Contains(string.Join("; ", ShareMarks(b.Repo, server)), "was revoked: overflows elsewhere", "it is news to the other");
        Check.Equal(ChangeState.Revoked, b.Repo.Store.GetStatus().Changes[id].State, "it is marked there");
        foreach (var f in new[] { "a", "b" }) Check.Equal(1, b.Repo.Store.GetFeature(f).Notices.Count(n => n.Kind == "revoked" && !n.Read), $"/{f} is told, once");
        Check.Contains(string.Join("; ", server.TrialRelease(new[] { "/b" }).Marked!), "was revoked: overflows elsewhere", "a release of it says so");
        b.Repo.Notices("/a", true);
        ShareMarks(b.Repo, server);
        Check.Equal(1, ann.Repo.Store.GetFeature("a").Notices.Count(n => n.Kind == "revoked" && !n.Read), "who has read it is everyone's own business");
        ann.Repo.OpRevert(ann.Repo.Store.Operations().First(o => o.Command == "revoke").Id);
        ShareMarks(ann.Repo, server);
        ShareMarks(b.Repo, server);
        Check.Equal(0, b.Repo.Store.GetStatus().Changes.Values.Count(s => s.State != ChangeState.Active) + b.Repo.Store.GetFeature("b").Notices.Count(n => n.Kind == "revoked"), "it is taken back everywhere");

        // Undoing what came from elsewhere does not take it from everyone.
        ann.Repo.Revoke(id, "again");
        ShareMarks(ann.Repo, server);
        ShareMarks(b.Repo, server);
        Check.Equal("sync", b.Repo.Undo().Command, "that is an operation like others");
        ShareMarks(b.Repo, server);
        ShareMarks(ann.Repo, server);
        Check.Equal(ChangeState.Revoked, ann.Repo.Store.GetStatus().Changes[id].State, "whoever marked it still has the mark");
        Check.Equal(ChangeState.Revoked, b.Repo.Store.GetStatus().Changes[id].State, "and it is back");

        // Both say something at the same time.
        ann.Repo.FeatureDepend("/a", "/b");
        b.Repo.FeatureDepend("/a/part", "/b");
        b.Repo.Supersede(id, b.ChangeFor("b", "Sub").Id, "better");
        foreach (var x in new[] { ann, b, ann }) ShareMarks(x.Repo, server);
        foreach (var x in new[] { ann.Repo, b.Repo, server })
        {
            Check.Equal("a a/part", string.Join(" ", x.Store.GetFeature("b").Needs.Select(n => n.On).Order()), "both dependencies are everywhere");
            Check.Equal(ChangeState.Superseded, x.Store.GetStatus().Changes[id].State, "the later word counts");
        }
        ann.Repo.FeatureUndepend("/a", "/b");
        foreach (var x in new[] { ann, b }) ShareMarks(x.Repo, server);
        Check.Equal("a/part", string.Join(" ", b.Repo.Store.GetFeature("b").Needs.Select(n => n.On)), "one that was removed is gone");

        // A branch that is deleted here and still there comes back with all that is known about it.
        b.Repo.Store.Close();
        Git(folder.Path, "update-ref", "-d", "refs/remotes/origin/b");
        b.Again();
        Check.True(!b.Repo.Store.HasFeature("b"), "it is gone here");
        ShareMarks(b.Repo, server);
        Git(folder.Path, "fetch", "-q");
        b.Again();
        ShareMarks(b.Repo, server);
        ShareMarks(ann.Repo, server);
        foreach (var x in new[] { ann.Repo, b.Repo }) Check.Equal("a/part", string.Join(" ", x.Store.GetFeature("b").Needs.Select(n => n.On)), "and what it depends on is still known");
        InOrder(ann, "who marks");
        InOrder(b, "who is told");
        server.Store.Close();
        Check.Equal("", string.Join("; ", Repository.Verify(place.Path, false).Problems), "the server is in order");
    }

    public static void MarksFromElsewhereAreLookedAt()
    {
        foreach (var bad in new[] { "", "[]", "{\"changes\":null}", "{\"changes\":{\"../x\":{}}}", "{\"changes\":{\"cabc\":null}}", "{\"features\":{\"a\":null}}", "{\"features\":{\"a\":{\"needs\":[null]}}}", "{\"features\":{\"a\":{\"notices\":[{\"id\":null}]}}}" })
        {
            var refused = false;
            try { Repository.ReadMarks(System.Text.Encoding.UTF8.GetBytes(bad)); }
            catch (CgException) { refused = true; }
            Check.True(refused, "refused: " + bad);
        }
    }

    /// <summary>A cherry-picked commit has the author, date and message of the first one, and may build on something else.</summary>
    public static void CherryPicksOnOtherGroundAreOtherChanges()
    {
        using var folder = new TempFolder("cgpick-");
        var git = GitRepo.Init(folder.Path);
        var time = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        string Commit(string text, string message, int day, params string[] parents)
        {
            var all = new GitFiles();
            all.Set("n.txt", new GitFile(git.WriteBlob(System.Text.Encoding.UTF8.GetBytes(text)), 0x81A4, null));
            return git.WriteCommit(git.WriteTree(all), parents, message, "Ada", time.AddDays(day));
        }
        var start = Commit("one\n", "Start", 0);
        // The same text comes about in two ways, and the same commit goes on top of both.
        var a = Commit("three\n", "Picked", 3, Commit("two\n", "By main", 1, start));
        var b = Commit("three\n", "Picked", 3, Commit("two\n", "By stable", 2, start));
        var c = Commit("three\n", "Same again", 4, a);
        var d = Commit("four\n", "Both", 5, c, b);
        git.Move([("main", null, a), ("stable", null, b), ("both", null, d)], "test");
        git.Show("main", null, a, careful: false);
        using var r = TempRepo.In(folder.Path, from: start);
        Check.Equal("both main stable", string.Join(" ", r.Repo.Store.AllFeatures().Select(f => f.Name).Order()), "all of them can be read");
        Check.True(!r.Repo.Store.GetFeature("main").Changes.Intersect(r.Repo.Store.GetFeature("stable").Changes).Any(), "what builds on something else is something else");
        InOrder(r, "in the end");
    }

    /// <summary>A clone of a repository whose main branch is not there has nothing checked out.</summary>
    public static void OperationsAreUndoneWithNoFeatureCheckedOut()
    {
        using var r = SomeWork();
        using var place = Bare();
        r.Repo.Git.AddRemote("origin", place.Path);
        r.Repo.Git.Push("origin", new[] { "main", "a", "a+part", "b" }.Select(b => To(r.Repo.Git, b)), Plainly, follow: true);
        using var folder = new TempFolder("cgbare-");
        var git = GitRepo.Init(folder.Path);
        git.AddRemote("origin", place.Path);
        git.Fetch("origin", Plainly);
        using var server = TempRepo.In(folder.Path);
        Check.Equal("", server.Repo.Head, "no current feature");
        Check.Throws<CgException>(() => server.Repo.Undo(), "Nothing to undo");
        var first = server.Repo.Store.Operations().First().Id;
        var id = server.ChangeFor("a", "Add").Id;
        server.Repo.Revoke(id, "no good");
        Check.Equal("revoke", server.Repo.Undo().Command, "the last operation");
        Check.True(server.Repo.Store.GetStatus().Changes.Values.All(c => c.State == ChangeState.Active), "is undone");
        server.Repo.Revoke(id, "no good");
        server.Repo.OpRestore(first);
        Check.True(server.Repo.Store.GetStatus().Changes.Values.All(c => c.State == ChangeState.Active), "or gone back behind");
        Check.Equal(4, server.Repo.Git.RemoteBranches().Count, "and every branch is there");
    }
}

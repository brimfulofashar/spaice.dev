using System.Text;
using ChangeGraph.Engine;
using ChangeGraph.Git;
using ChangeGraph.Git.Transfer;
using ChangeGraph.Model;
using ChangeGraph.Share;
using ChangeGraph.Storage;

namespace ChangeGraph.Tests;

/// <summary>What cg knows, kept in a place that only stores git's own objects, such as GitHub.</summary>
public static partial class Tests
{
    private static HiddenData Kept(TempRepo r, bool toPush = true, bool anew = false) => HiddenData.Of(r.Repo.Git, "origin", toPush, anew)!;

    private static string? There(string place) => Lokad.Git.Repository.Open(place).FindReference(GitRepo.HiddenRef)?.Id?.ToString();

    /// <summary>What 'cg push' does, with all features.</summary>
    private static HiddenData.Sent PushAll(TempRepo r, bool force = false)
    {
        var tips = r.Repo.Store.AllFeatures().Where(f => !f.Remote).ToList();
        string? there = null;
        var moved = r.Repo.Git.Push("origin", tips.Select(f => ("refs/heads/" + f.Branch, f.Tip)), Plainly, force, follow: true, hidden: id => there = id);
        Check.True(moved.All(m => m.No == null), "pushed: " + moved.FirstOrDefault(m => m.No != null)?.No);
        return Kept(r).Send(r.Repo, tips.Select(f => f.Tip!), Plainly, there);
    }

    /// <summary>What 'cg fetch' does.</summary>
    private static (string News, string? Trouble) Fetched(TempRepo r)
    {
        var data = Kept(r, toPush: false);
        r.Repo.Git.Fetch("origin", Plainly, hidden: data.Look);
        r.Again();
        r.Repo.ReadAhead();
        return (data.Trouble == null ? string.Join("; ", data.TakeMarks(r.Repo)) : "", data.Trouble);
    }

    /// <summary>What 'cg clone' does.</summary>
    private static TempRepo ClonedFrom(string place, string dir)
    {
        var (git, _) = GitRepo.Clone(place, dir, _ => Plainly);
        var data = HiddenData.Of(git, "origin", toPush: false, anew: true)!;
        data.Refresh(Plainly);
        var r = TempRepo.In(dir);
        data.TakeMarks(r.Repo);
        return r;
    }

    public static void WhatCgKnowsIsKeptWhereOnlyGitIs()
    {
        using var ann = SomeWork();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        var id = ann.ChangeFor("a", "Add").Id;
        ann.Repo.Revoke(id, "overflows");
        var sent = PushAll(ann);
        Check.True(sent is { No: null, Marks: true, Commits: > 4 }, "all of it is sent");
        Check.True(PushAll(ann) is { Commits: 0, Marks: false, No: null }, "once");
        Check.Equal("", string.Join(" ", GitRepo.Open(place.Path).Branches().Keys.Where(b => b.Contains("cg")).Concat(ann.Repo.Git.RemoteBranches().Keys.Where(b => b.Contains("data")))), "it is no branch");
        Check.Equal(null, Lokad.Git.Repository.Open(ann.Dir).FindReference(GitRepo.HiddenRef)?.Id?.ToString(), "and nothing here");

        using var folder = new TempFolder("cgclone-");
        using var bob = ClonedFrom(place.Path, folder.Path);
        Check.Equal(0, bob.Repo.WorkedOut, "nothing is worked out again");
        Check.Equal(string.Join("\n", Everything(ann.Repo).Where(l => !l.StartsWith('/'))), string.Join("\n", Everything(bob.Repo).Where(l => !l.StartsWith('/'))), "it is the same");
        Check.Equal(ChangeState.Revoked, bob.Repo.Store.GetStatus().Changes[id].State, "with the marks");

        // To and fro, both at once.
        bob.Repo.Switch("/b");
        ann.Repo.Switch("/a");
        bob.Write("notes.txt", "one\ntwo\nthree\n");
        bob.Record("By Bob");
        ann.Write("notes.txt", "one, by Ann\n");
        ann.Record("By Ann");
        bob.Repo.FeatureDepend("/a", "/b");
        ann.Repo.OpRevert(ann.Repo.Store.Operations().First(o => o.Command == "revoke").Id);
        // Bob has not seen the last push of Ann when he pushes.
        var other = Kept(bob);
        var hers = PushAll(ann);
        Check.True(hers is { Commits: 2, Marks: true, No: null }, "Ann, with the feature in hers that follows: " + hers);
        bob.Repo.Git.Push("origin", new[] { To(bob.Repo.Git, "b") }, Plainly);
        Check.True(other.Send(bob.Repo, new[] { bob.Repo.Git.Branches()["b"] }, Plainly, null) is { Commits: 1, No: null }, "Bob, who was slower");
        Check.True(bob.Repo.Store.GetStatus().Changes.GetValueOrDefault(id)?.State is null or ChangeState.Active, "it is no longer marked for him");
        var (news, trouble) = Fetched(ann);
        Check.Equal(null, trouble, "no trouble");
        Check.Contains(news, "/b depends on /a", "nor is what he said lost");
        Check.Equal(0, ann.Repo.WorkedOut, "his commit is not worked out again");
        Check.True(ann.Repo.Store.KnowsCommit(ann.Repo.Git.RemoteBranches()["origin/b"]), "but known");
        InOrder(ann, "Ann");
        InOrder(bob, "Bob");
        if (GitIsThere)
        {
            Git(place.Path, "fsck", "--strict");
            using var plain = new TempFolder("cgplain-");
            Git(null, "clone", "-q", "file://" + place.Path.Replace('\\', '/'), plain.Path);
            Check.True(!Git(plain.Path, "cat-file", "--batch-all-objects", "--batch-check").Contains(There(place.Path)!), "whoever uses git does not get it");
        }
    }

    public static void KeptPacksArePutTogether()
    {
        using var r = SomeWork();
        using var place = Bare();
        r.Repo.Git.AddRemote("origin", place.Path);
        PushAll(r);
        r.Repo.Switch("/b");
        var many = HiddenData.Many;
        try
        {
            HiddenData.Many = 6;
            for (var i = 0; i < 14; i++)
            {
                r.Write("notes.txt", $"line {i}\n");
                r.Record("No " + i);
                Check.True(PushAll(r) is { Commits: 1, No: null }, "each is sent");
            }
        }
        finally { HiddenData.Many = many; }
        var packs = 0;
        r.Repo.Git.Look("origin", Plainly, new(null, (_, files, _) => packs = files.Keys.Count(f => f.EndsWith(".pack")), _ => { }));
        Check.True(packs is > 0 and <= 6, $"there are never many ({packs})");
        using var folder = new TempFolder("cgclone-");
        using var other = ClonedFrom(place.Path, folder.Path);
        Check.Equal(0, other.Repo.WorkedOut, "and all is in them");
        InOrder(other, "the clone");
    }

    public static void KeptDataIsNotTrusted()
    {
        using var ann = SomeWork();
        using var place = Bare();
        ann.Repo.Git.AddRemote("origin", place.Path);
        PushAll(ann);
        var good = new Dictionary<string, byte[]>();
        void Read() => ann.Repo.Git.Look("origin", Plainly, new(null, (_, files, open) =>
        {
            good.Clear();
            foreach (var (name, id) in files) { using var s = open(id); if (s == null || files.Keys.Any(f => f.StartsWith(name + "/"))) continue; var b = new MemoryStream(); s.CopyTo(b); good[name] = b.ToArray(); }
        }, _ => { }));
        Read();
        var expected = string.Join("\n", Everything(ann.Repo).Where(l => !l.StartsWith('/')));
        void Put(IEnumerable<KeyValuePair<string, byte[]>> files) => Check.True(ann.Repo.Git.PutHidden("origin", Plainly, There(place.Path), files.Select(f => new HiddenFile(f.Key, null, Bytes: f.Value)).ToList()).Commit != null, "somebody can write anything there");
        void Same(string what, bool marks = false)
        {
            using var folder = new TempFolder("cgclone-");
            using var r = ClonedFrom(place.Path, folder.Path);
            Check.Equal(expected, string.Join("\n", Everything(r.Repo).Where(l => !l.StartsWith('/'))), what);
            InOrder(r, what);
        }

        var pack = good.Keys.First(f => f.EndsWith(".pack"));
        byte[] With(int at) { var b = good[pack].ToArray(); b[at] ^= 1; return b; }
        Put(good.Select(f => f.Key == pack ? new(pack, With(40)) : f));
        Same("a text is damaged");
        Put(good.Select(f => f.Key == pack ? new(pack, With(f.Value.Length - 100)) : f));
        Same("the index is damaged");
        Put(good.Select(f => f.Key == pack ? new(pack, "no pack"u8.ToArray()) : f));
        Same("it is something else");
        Put(good.Where(f => f.Key != pack));
        Same("it is not there");
        Put(good.Select(f => f.Key == "marks.json" ? new("marks.json", "{\"changes\":{\"../x\":null}}"u8.ToArray()) : f));
        Same("the marks are nonsense");
        Put(new Dictionary<string, byte[]> { ["x/y/z/deep/er"] = "x"u8.ToArray(), ["start"] = "nonsense"u8.ToArray() });
        Same("all of it is");
        Check.True(PushAll(ann) is { No: null, Commits: > 4 }, "whoever has it puts it right");
        Same("then");

        // Another history: nothing is mixed.
        Put(good.Select(f => f.Key == "start" ? new("start", Encoding.ASCII.GetBytes(new string('a', 40))) : f));
        Check.Contains(PushAll(ann).No ?? "", "starts at another commit", "it is not written over");

        // It is no reason for a fetch to fail, whatever it is.
        var repo = Lokad.Git.Repository.Open(place.Path);
        var blob = repo.WriteObject(Lokad.Git.GitObjectKind.Blob, "no commit"u8.ToArray());
        repo.UpdateReferences([new Lokad.Git.GitReferenceUpdate(GitRepo.HiddenRef, repo.FindReference(GitRepo.HiddenRef)!.Value, new Lokad.Git.GitReferenceValue(blob))], new Lokad.Git.GitIdentity("x", "x", DateTimeOffset.Now), "x");
        Check.True(Fetched(ann).Trouble != null, "it says so");
        Check.True(ann.Repo.Git.RemoteBranches().ContainsKey("origin/b"), "and the branches are there");

        // Whoever does not want it.
        ann.Repo.Git.Set("cg", "share", "false");
        Check.True(HiddenData.Of(GitRepo.Open(ann.Dir), "origin", true) == null, "nothing is kept elsewhere");
    }
}

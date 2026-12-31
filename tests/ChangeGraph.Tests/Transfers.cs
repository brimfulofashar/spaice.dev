using System.Net;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Git.Transfer;
using VersionControl.Share;
using VersionControl.Storage;

namespace ChangeGraph.Tests;

/// <summary>Clone, fetch and push, without git and with it at the other end.</summary>
public static partial class Tests
{
    private static readonly TransferWays Plainly = new();

    private static (string Ref, string? To) To(GitRepo git, string branch) => ("refs/heads/" + branch, git.Branches()[branch]);

    private static string Names(string dir)
    {
        var git = GitRepo.Open(dir);
        return string.Join("\n", git.Branches().Select(b => $"{b.Key} {b.Value}").Concat(git.TagIds().Select(t => $"tag {t.Key} {t.Value}")).Order(StringComparer.Ordinal));
    }

    /// <summary>A repository without files to push to, made without git.</summary>
    private static TempFolder Bare()
    {
        var folder = new TempFolder("cgbare-");
        GitRepo.Init(folder.Path, bare: true);
        return folder;
    }

    public static void ClonesFetchesAndPushesWithoutGit()
    {
        using var r = SomeWork();
        using var there = Bare();
        var git = r.Repo.Git;
        git.AddRemote("origin", there.Path);
        Check.Throws<CgException>(() => git.AddRemote("origin", there.Path), "already");
        var sent = git.Push("origin", new[] { "main", "a", "a+part", "b" }.Select(b => To(git, b)), Plainly, follow: true);
        Check.Equal(5, sent.Count(m => m is { No: null, From: null }), "four branches, and the tag of the first release along with them");
        Check.Equal(Names(r.Dir), Names(there.Path), "all of it is there");
        Check.Equal(0, git.Push("origin", new[] { To(git, "main") }, Plainly, follow: true).Count, "nothing is pushed twice");
        Check.Equal(git.Branches()["b"], git.RemoteBranches()["origin/b"], "what is there now is known here");

        using var other = new TempFolder("cgclone-");
        var (clone, branch) = GitRepo.Clone(there.Path, other.Path, _ => Plainly);
        Check.Equal("main", branch, "the branch that is checked out");
        Check.Equal(0, clone.FilesOnDisk(out var edited).Count - git.FilesOf(git.Branches()["main"]).Count, "its files are there");
        Check.Equal(0, edited.Count, "as they were");
        Check.Equal(string.Join(" ", git.Branches().Where(b => b.Key != "latest").Select(b => b.Value).Order()), string.Join(" ", clone.RemoteBranches().Values.Order()), "with every branch");
        var mine = Repository.Init(other.Path);
        Check.Equal(string.Join("\n", Everything(r.Repo).Where(l => !l.StartsWith('/'))), string.Join("\n", Everything(mine).Where(l => !l.StartsWith('/'))), "and it means the same");
        mine.Store.Close();

        // One more commit is all that travels, and a tag on something old that nobody has seen.
        git.Move(new[] { ("refs/tags/old", (string?)null, (string?)git.WriteTag("old", git.Branches()["main"], "Of old")) }, "test");
        r.Repo.Switch("/b");
        r.Write("notes.txt", "one\ntwo\nthree\n");
        r.Record("Three");
        git = r.Repo.Git;
        git.Push("origin", new[] { To(git, "b") }, Plainly, follow: true);
        long came = 0;
        var (moved, _) = clone.Fetch("origin", new TransferWays(Progress: n => came = n));
        Check.Equal("origin/b, old", string.Join(", ", moved.Select(m => m.Name)), "what is new");
        Check.True(came is > 0 and < 1500, $"only what is missing comes ({came} bytes)");
        Check.Equal(0, clone.Fetch("origin", Plainly).Moved.Count, "and once");

        // Somebody else was faster.
        r.Repo.Undo();
        r.Again();
        git = r.Repo.Git;
        Check.Equal(GitRepo.NotHere, git.Push("origin", new[] { To(git, "b") }, Plainly).Single().No, "what is there is not lost by accident");
        Check.True(git.Push("origin", new[] { To(git, "b") }, Plainly, force: true).Single() is { No: null, Forced: true }, "but on purpose");
        Check.True(clone.Fetch("origin", Plainly).Moved.Single().Forced, "whoever fetches is told");
        Check.True(git.Push("origin", new[] { ("refs/heads/b", (string?)null) }, Plainly).Single() is { No: null, To: null }, "a branch can be removed");
        Check.True(!git.RemoteBranches().ContainsKey("origin/b"), "here, too");
        Check.Equal(0, clone.Fetch("origin", Plainly).Moved.Count, "others keep it");
        Check.Equal("origin/b", clone.Fetch("origin", Plainly, prune: true).Moved.Single().Name, "until they say so");
        Check.True(git.Push("origin", new[] { ("refs/heads/main", (string?)null) }, Plainly).Single().No != null, "not the one that is checked out there");
        // A name in the place of a folder of names.
        git.Push("origin", new (string, string?)[] { ("refs/heads/x", git.Branches()["main"]) }, Plainly);
        clone.Fetch("origin", Plainly);
        git.Push("origin", new[] { ("refs/heads/x", (string?)null) }, Plainly);
        git.Push("origin", new[] { ("refs/heads/x/y", (string?)git.Branches()["main"]) }, Plainly);
        clone.Fetch("origin", Plainly);
        Check.True(clone.RemoteBranches().ContainsKey("origin/x/y") && !clone.RemoteBranches().ContainsKey("origin/x"), "gives way");
        clone.RemoveRemote("origin");
        Check.Equal("0 0", $"{clone.RemoteNames().Count} {clone.RemoteBranches().Count}", "a remote can be forgotten");
        InOrder(r, "in the end");
    }

    public static void BringsTogetherWhatTwoDidOnOneFeature()
    {
        using var r = SomeWork();
        using var there = Bare();
        r.Repo.Git.AddRemote("origin", there.Path);
        r.Repo.Git.Push("origin", new[] { "main", "a", "a+part", "b" }.Select(b => To(r.Repo.Git, b)), Plainly, follow: true);
        using var folder = new TempFolder("cgclone-");
        GitRepo.Clone(there.Path, folder.Path, _ => Plainly);
        using var o = TempRepo.In(folder.Path);
        o.Repo.Switch("/b");
        r.Repo.Switch("/b");

        void Push(TempRepo from) { var m = from.Repo.Git.Push("origin", new[] { To(from.Repo.Git, "b") }, Plainly); Check.True(m.All(x => x.No == null), "pushed: " + m.FirstOrDefault()?.No); }
        Repository.JoinResult? Bring(TempRepo to)
        {
            to.Repo.Git.Fetch("origin", Plainly);
            to.Again();
            return to.Repo.Behind("origin").Where(b => b.Feature.Name == "b").Select(b => to.Repo.Join("b", b.Tip, "origin")).FirstOrDefault();
        }

        IEnumerable<string> Of(TempRepo x) => x.Repo.FullSet(x.Repo.Store.GetFeature("b")).Order(StringComparer.Ordinal).Prepend(x.Repo.Git.Branches()["b"]);

        // Nothing of one's own: it is just moved on.
        o.Write("notes.txt", "one\ntwo\nthree\n");
        o.Record("Three");
        Push(o);
        Check.True(Bring(r) is { Moved: true, Changes: 1 }, "the branch follows");
        Check.Equal(o.Repo.Git.Branches()["b"], r.Repo.Git.Branches()["b"], "to the same commit");
        Check.Equal("one\ntwo\nthree\n", r.Read("notes.txt"), "and so does the folder");
        Check.True(Bring(r) == null, "once");

        // Both went on: one has taken something out, the other builds on the rest.
        var sub = r.ChangeFor("b", "Sub").Id;
        r.Repo.Withdraw(sub, reason: "Not now");
        o.Write("More.cs", "namespace Demo;\n\npublic class More\n{\n    public int Three(Calc c) => c.Add(1, 2);\n}\n");
        o.Record("More");
        Push(o);
        Check.True(Bring(r) is { Moved: false, Changes: 4 or 3, Conflicts.Count: 0, Kept.Count: 0 }, "what is new comes in");
        Check.True(File.Exists(Path.Combine(r.Dir, "More.cs")), "with its file");
        Check.True(r.Read("Calc.cs").Contains("a - b;"), "what was taken out stays out");
        Check.Equal(2, r.Repo.Git.Commit(r.Repo.Git.HeadCommit!).Parents.Count, "for git it is a merge");
        Push(r);
        Check.True(Bring(o) is { Moved: true }, "the other one just follows");
        Check.Equal(string.Join("\n", Of(r)), string.Join("\n", Of(o)), "and reads the merge as the same changes");
        Check.Equal(r.Read("Calc.cs"), o.Read("Calc.cs"), "with the same files");

        // Both changed the same line.
        r.Write("notes.txt", "one\ntwo\nmine\n");
        r.Record("Mine");
        o.Write("notes.txt", "one\ntwo\nyours\n");
        o.Record("Yours");
        Push(o);
        r.Write("Calc.cs", r.Read("Calc.cs") + "// edited\n");
        r.Repo.Git.Fetch("origin", Plainly);
        r.Again();
        Check.Throws<CgException>(() => r.Repo.Join("b", r.Repo.Git.RemoteBranches()["origin/b"], "origin"), "unrecorded edits");
        r.Repo.Discard();
        Check.Equal("notes.txt", string.Join(",", Bring(r)!.Conflicts), "it is told where");
        Check.True(r.Read("notes.txt").Contains("mine") && r.Read("notes.txt").Contains("yours") && r.Read("notes.txt").Contains("<<<<<<<"), "both are in the file");
        r.Write("notes.txt", "one\ntwo\nours\n");
        r.Record("Ours");
        Push(r);
        Check.True(Bring(o) is { Moved: true, Conflicts.Count: 0 }, "settled for both");
        Check.Equal("one\ntwo\nours\n", o.Read("notes.txt"), "in the same way");
        InOrder(r, "one");
        InOrder(o, "the other");
    }

    public static void WhatIsPushedIsLookedAt()
    {
        using var r = SomeWork();
        using var there = Bare();
        var git = r.Repo.Git;
        var service = new GitService(there.Path, new HashSet<string> { "refs/heads/latest" });
        git.AddRemote("origin", there.Path);
        git.Push("origin", new[] { To(git, "main") }, Plainly);
        var before = Names(there.Path);
        var (main, b) = (git.Branches()["main"], git.Branches()["b"]);
        const string zero = "0000000000000000000000000000000000000000";

        string Answer(string orders, byte[]? pack, string can = "report-status")
        {
            var ask = new MemoryStream();
            var lines = new PacketWriter(ask);
            var first = true;
            foreach (var l in orders.Split('\n')) { lines.Line(l + (first ? "\0" + can : "")); first = false; }
            lines.Flush();
            if (pack != null) ask.Write(pack);
            ask.Position = 0;
            using var answer = service.Take(ask);
            var to = new MemoryStream();
            answer.CopyTo(to).GetAwaiter().GetResult();
            return System.Text.Encoding.UTF8.GetString(to.ToArray());
        }
        // The whole of b, and the same without its last commit's files.
        byte[] Pack(Func<string, bool> with)
        {
            var lib = GitStore.Open(r.Dir);
            using var read = new ObjectReader(lib);
            var ids = Selection.Lacking(read, new[] { ObjectId.Parse(b) }, new[] { ObjectId.Parse(main) }).Where(i => with(i.ToString())).ToHashSet();
            using var file = Packing.Write(lib, read, ids);
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return bytes;
        }
        var whole = Pack(_ => true);
        Check.Contains(Answer($"{zero} {b} refs/heads/b", Pack(i => i != git.Commit(b).Tree)), "ng refs/heads/b", "an object is missing");
        Check.Contains(Answer($"{zero} {b} refs/heads/b", whole[..(whole.Length / 2)]), "ng refs/heads/b", "half a pack");
        var spoilt = whole.ToArray();
        spoilt[whole.Length / 2] ^= 1;
        Check.Contains(Answer($"{zero} {b} refs/heads/b", spoilt), "ng refs/heads/b", "a bit is wrong");
        Check.Contains(Answer($"{zero} {b} refs/heads/b", null), "ng refs/heads/b", "no pack at all");
        Check.Equal(before, Names(there.Path), "none of that has moved anything");
        Check.Equal(0, Directory.GetDirectories(Path.Combine(there.Path, "objects"), "incoming-*").Length, "or left something behind");
        Check.Contains(Answer($"{zero} {b} refs/heads/latest", whole), "ng refs/heads/latest", "this one only releases move");
        Check.Contains(Answer($"{zero} {b} refs/heads/../../x", whole), "ng refs/heads/../../x", "no name that leads elsewhere");
        Check.Contains(Answer($"{zero} {b} refs/heads/b.lock", whole), "ng refs/heads/b.lock", "or that git does not take");
        Check.Contains(Answer($"{zero} {b} HEAD", whole), "ng HEAD", "or that is no branch or tag");
        Check.Contains(Answer($"{zero} {git.Commit(b).Tree} refs/heads/tree", whole), "ng refs/heads/tree", "a branch is a commit");
        Check.Contains(Answer($"{b} {b} refs/heads/main", whole), "ng refs/heads/main", "it is not what they think it is");
        Check.Contains(Answer($"{zero} {b} refs/heads/one\n{zero} {b} refs/heads/latest", whole, "report-status atomic"), "ng refs/heads/one", "all or nothing");
        Check.Equal(before, Names(there.Path), "still nothing has moved");
        Check.Contains(Answer($"{zero} {b} refs/heads/one\n{zero} {b} refs/heads/latest", whole), "ok refs/heads/one", "each for itself");

        // A folder in git with a name that would write into .git of whoever checks it out.
        var evil = GitStore.Open(r.Dir);
        var file_ = ObjectId.Parse(git.WriteBlob("x"u8.ToArray()));
        foreach (var name in new[] { "..", ".git", ".GIT", "a/b" })
        {
            var raw = new MemoryStream();
            raw.Write(System.Text.Encoding.ASCII.GetBytes($"100644 {name}\0"));
            raw.Write(Convert.FromHexString(file_.ToString()));
            Check.Throws<Exception>(() =>
            {
                var tree = evil.WriteObject(GitObjectKind.Tree, raw.ToArray());
                using var read = new ObjectReader(evil);
                using var pack = Packing.Write(evil, read, new HashSet<ObjectId> { tree, file_ });
                Packing.TakeIn(GitStore.Open(there.Path), pack);
            }, "");
        }
        // Asking for something that is not there.
        using var no = service.Send(new MemoryStream("0011command=fetch0001"u8.ToArray().Concat(System.Text.Encoding.ASCII.GetBytes($"0032want {zero[..39]}1\n0009done\n0000")).ToArray()), "version=2");
        var said = new MemoryStream();
        no.CopyTo(said).GetAwaiter().GetResult();
        Check.Contains(System.Text.Encoding.UTF8.GetString(said.ToArray()), "ERR", "it says so");
    }

    public static void ManyPacksBecomeOne()
    {
        using var r = SomeWork();
        using var there = Bare();
        var git = r.Repo.Git;
        git.AddRemote("origin", there.Path);
        for (var i = 0; i < 35; i++)
        {
            var commit = git.WriteCommit(git.Commit(git.Branches()["main"]).Tree, new[] { git.Branches().GetValueOrDefault("many") ?? git.Branches()["main"] }, "No " + i);
            git.Move(new[] { ("many", git.Branches().GetValueOrDefault("many"), (string?)commit) }, "test");
            git.Push("origin", new[] { To(git, "many") }, Plainly);
        }
        var bare = GitRepo.Open(there.Path);
        var packs = Path.Combine(there.Path, "objects", "pack");
        var reader = GitRepo.Open(there.Path); // somebody who is reading meanwhile
        reader.History(reader.Branches()["many"]);
        Check.Equal(35, Directory.GetFiles(packs, "*.pack").Length, "each push brings one");
        Check.True(bare.Tidy() > 30, "they are put together");
        Check.True(Directory.GetFiles(packs, "*.pack").Length <= 2, "into one");
        Check.Equal(0, bare.Tidy(), "once");
        foreach (var g in new[] { bare, reader, GitRepo.Open(there.Path) }) Check.Equal(36, g.History(g.Branches()["many"]).Count, "nothing is lost");
        Check.True(git.Tidy(always: true) > 50 && Directory.GetDirectories(Path.Combine(git.Dir, "objects"), "??").Sum(d => Directory.GetFiles(d).Length) == 0, "files of their own, too");
        InOrder(r, "after that");
        if (GitIsThere) foreach (var dir in new[] { r.Dir, there.Path }) Git(dir, "fsck", "--strict");
    }

    public static void KnowsAddressesAndLogins()
    {
        using var r = new TempRepo(("a.txt", "a\n"));
        using var home = new TempFolder("cghome-");
        Directory.CreateDirectory(home.Path);
        var (git, file) = (r.Repo.Git, Path.Combine(home.Path, "logins"));
        git.AddRemote("origin", "hub:shop.git");
        git.Set("url", "insteadof", "hub:", within: "https://example.org/");
        git.Set("url", "pushinsteadof", "hub:", within: "git@example.org:");
        git = GitRepo.Open(r.Dir);
        Check.Equal("https://example.org/shop.git git@example.org:shop.git", $"{git.AddressOf("origin")} {git.AddressOf("origin", toPush: true)}", "short names are replaced");
        git.SetAddress("origin", "https://ada:secret@example.org/shop.git");
        Check.Equal("https://example.org/shop.git", git.ShownAddressOf("origin"), "no password is shown");

        File.WriteAllLines(file, new[] { "https://bob:b%40b@example.org", "https://ada:a%3Aa@example.org", "http://eve:e@example.org:81" });
        git.Set("credential", "helper", $"store --file={file.Replace('\\', '/')}");
        git = GitRepo.Open(r.Dir);
        Check.Equal(1, git.Configuration.Count(s => s is { Section: "credential", Name: "helper" }), "no helper of the person who runs this is asked");
        var logins = new Logins(git);
        // What comes back is not printed, whatever it is.
        Check.True(logins.Get("https://example.org/shop.git") == "bob:b@b", "the first one");
        Check.True(logins.Get("https://ada@example.org/shop.git") == "ada:a:a", "the one of a user");
        Check.True(logins.Get("http://example.org:81/x") == "eve:e", "of a server");
        logins.Told("https://example.org/shop.git", "bob:b@b", right: false);
        logins.Told("https://ada@example.org/shop.git", "ada:a:a", right: true);
        Check.Equal("https://ada:a%3Aa@example.org http://eve:e@example.org:81", string.Join(" ", File.ReadAllLines(file)), "one that is wrong is forgotten, the others stay");

        // A helper that gives short-lived tokens, as GitHub's gh does, wants to hear that we know about them.
        if (!OperatingSystem.IsWindows())
        {
            var helper = Path.Combine(home.Path, "helper.sh");
            File.WriteAllText(helper, "asked=$(cat)\ncase \"$asked\" in *'capability[]=authtype'*) printf 'capability[]=authtype\\nauthtype=Basic\\ncredential=Z2g6dG9rZW4=\\nephemeral=1\\n';; *) echo old >&2;; esac\n");
            git.Set("credential", "helper", $"!sh '{helper}'");
            Check.True(new Logins(GitRepo.Open(r.Dir)).Get("https://example.org/shop.git") == "gh:token", "a token that does not last");
        }

        // How git writes settings down.
        var said = new List<GitConfigEntry>();
        GitConfigReader.Parse(string.Join('\n', "[url \"https://a.example/x]\\\"y\"] ; remark", "  insteadOf = \"a b\"  # why", "\tPushInsteadOf=c\\\\d", "[core]", "  longpaths", "  sshCommand = ssh -i \"C:/my keys/id\" \\", "-v"), said);
        Check.Equal("url|https://a.example/x]\"y|insteadof|a b, url|https://a.example/x]\"y|pushinsteadof|c\\d, core||longpaths|yes, core||sshcommand|ssh -i C:/my keys/id -v", string.Join(", ", said.Select(s => $"{s.Section}|{s.Subsection}|{s.Name}|{s.Value ?? "yes"}")), "settings");
        Check.Equal("ssh|-i|my keys/id||x", string.Join("|", Command.Words("ssh  -i 'my keys/id' \"\" x")), "words of a command");
    }

    /// <summary>A server that refuses says why, and so do we; what it says cannot steer the terminal.</summary>
    public static void TellsWhyAServerRefuses()
    {
        using var r = new TempRepo(("a.txt", "a\n"));
        using var listen = new HttpListener();
        var port = 40000 + Environment.ProcessId % 20000;
        listen.Prefixes.Add($"http://127.0.0.1:{port}/");
        listen.Start();
        (string Kind, string Text) answer = default;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await listen.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                c.Response.StatusCode = 403;
                c.Response.ContentType = answer.Kind;
                c.Response.Close(System.Text.Encoding.UTF8.GetBytes(answer.Text), false);
            }
        });
        var at = $"http://127.0.0.1:{port}/shop.git";
        r.Repo.Git.AddRemote("origin", at);
        foreach (var (kind, text, said) in new[]
        {
            ("text/plain", "only  readers\u001b[2J\nhere\n", ": only readers [2J here"),
            ("application/x-git-upload-pack-advertisement", "ERR only branches\n", ": only branches"),
            ("application/x-git-upload-pack-advertisement", "0015ERR only branches\n", ": only branches"),
            ("application/x-git-upload-pack-advertisement", "something else", ""),
            ("text/html", "<p>no</p>", ""),
            ("text/plain", "", ""),
        })
        {
            answer = (kind, text);
            var told = "";
            try { r.Repo.Git.Fetch("origin", new TransferWays()); } catch (CgException e) { told = e.Message; }
            Check.Equal($"{at} does not let you do this{said}", told, $"{kind} {text.Length}");
        }
        listen.Stop();
    }

    /// <summary>Real git talks to this server side, in the ways of today and of before 2018.</summary>
    public static void GitItselfClonesFetchesAndPushes()
    {
        if (NoGit()) return;
        using var r = SomeWork();
        using var there = Bare();
        using var folder = new TempFolder("cgwork-");
        Directory.CreateDirectory(folder.Path);
        var port = 20000 + Environment.ProcessId % 20000;
        using var listen = new HttpListener();
        listen.Prefixes.Add($"http://127.0.0.1:{port}/");
        listen.Start();
        var service = new GitService(there.Path);
        var serving = Task.Run(async () =>
        {
            while (true)
            {
                HttpListenerContext c;
                try { c = await listen.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }
                var (name, protocol) = (c.Request.Url!.Segments[^1], c.Request.Headers["Git-Protocol"]);
                if (name == "refs")
                {
                    var asked = c.Request.QueryString["service"]!;
                    c.Response.ContentType = $"application/x-{asked}-advertisement";
                    await c.Response.OutputStream.WriteAsync(service.Greeting(asked, protocol, http: true));
                }
                else
                {
                    var body = new MemoryStream();
                    await (c.Request.Headers["Content-Encoding"] == "gzip" ? new System.IO.Compression.GZipStream(c.Request.InputStream, System.IO.Compression.CompressionMode.Decompress) : c.Request.InputStream).CopyToAsync(body);
                    body.Position = 0;
                    c.Response.ContentType = $"application/x-{name}-result";
                    using var answer = name == GitService.Upload ? service.Send(body, protocol) : service.Take(body);
                    await answer.CopyTo(c.Response.OutputStream);
                }
                c.Response.Close();
            }
        });
        var at = $"http://127.0.0.1:{port}/shop.git";
        Git(r.Dir, "push", "-q", "--follow-tags", at, "main", "a", "a+part", "b");
        Check.Equal(Names(r.Dir), Names(there.Path), "git pushes");
        foreach (var version in new[] { "0", "2" })
        {
            var to = Path.Combine(folder.Path, "v" + version);
            string G(params string[] args) => Git(to, new[] { "-c", "protocol.version=" + version }.Concat(args).ToArray()).Trim();
            Git(folder.Path, "-c", "protocol.version=" + version, "clone", "-q", at, to);
            G("fsck", "--strict");
            Check.Equal(r.Repo.Git.Branches()["b"], G("rev-parse", "origin/b"), "git clones");
            r.Repo.Switch("/b");
            r.Write("notes.txt", "version " + version + "\n");
            r.Record("For version " + version);
            Git(r.Dir, "push", "-q", at, "b");
            G("fetch", "-q");
            Check.Equal(r.Repo.Git.Branches()["b"], G("rev-parse", "origin/b"), "git fetches");
            var part = to + "part";
            Git(folder.Path, "-c", "protocol.version=" + version, "clone", "-q", "--depth", "1", "-b", "b", at, part);
            Check.Equal("1", Git(part, "rev-list", "--count", "HEAD").Trim(), "a part of the history");
            Git(part, "-c", "protocol.version=" + version, "fetch", "-q", "--unshallow");
            Check.Equal(G("rev-list", "--count", "origin/b"), Git(part, "rev-list", "--count", "HEAD").Trim(), "and then all of it");
            Git(part, "fsck", "--strict");
        }
        listen.Stop();
        serving.Wait(1000);
        if (OperatingSystem.IsWindows()) return;

        // And the other way round: git's own server side, behind something that looks like ssh.
        var ssh = Path.Combine(folder.Path, "ssh.sh");
        File.WriteAllText(ssh, "#!/bin/sh\n[ \"$1\" = old ] && unset GIT_PROTOCOL\nfor last; do :; done\nexec sh -c \"$last\"\n");
        File.SetUnixFileMode(ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        foreach (var how in new[] { "new", "old" })
        {
            var to = Path.Combine(folder.Path, how);
            Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", $"'{ssh}' {how}");
            try
            {
                var (clone, _) = GitRepo.Clone("git@example.org:" + there.Path, to, _ => Plainly);
                Git(to, "fsck", "--strict");
                Check.Equal("", Git(to, "status", "--porcelain").Trim(), "git finds the clone clean");
                Check.Equal(Names(there.Path).Split('\n').Length - 1, clone.RemoteBranches().Count + clone.TagIds().Count - 1, "with everything");
                var commit = clone.WriteCommit(clone.Commit(clone.HeadCommit!).Tree, new[] { clone.HeadCommit! }, "By " + how);
                Check.True(clone.Push("origin", new[] { ("refs/heads/by-" + how, (string?)commit) }, Plainly).Single().No == null, "cg pushes to git");
                Check.Equal(commit, Git(there.Path, "rev-parse", "by-" + how).Trim(), "it is there");
                Check.Equal(0, clone.Push("origin", new[] { ("refs/heads/by-" + how, (string?)commit) }, Plainly).Count, "and not sent again");
            }
            finally { Environment.SetEnvironmentVariable("GIT_SSH_COMMAND", null); }
        }
        Git(there.Path, "fsck", "--strict");
    }
}

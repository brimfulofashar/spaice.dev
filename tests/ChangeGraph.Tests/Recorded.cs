using VersionControl.Resolve;
using VersionControl.Syntax;

namespace ChangeGraph.Tests;

/// <summary>
/// What a project's tests show of its code. RecordedSample is a small one with a test, seen.json what running that shows, and
/// lib/alike.js has the same names once more, so that nothing is settled by there being only one of them.
/// </summary>
public static partial class Tests
{
    private static string RecordedSample => Path.Combine(AppContext.BaseDirectory, "RecordedSample");

    private static Dictionary<string, string> RecordedFiles => VersionControl.Git.Folder.Read(RecordedSample).Where(f => f.Key.StartsWith("lib/")).ToDictionary(f => f.Key, f => f.Value);

    public static void WhatTheTestsShowedSettlesWhatIsUsed()
    {
        string Told(CodeCache? cache)
        {
            var map = CodeMap.Of(RecordedFiles, LanguageRegistry.Default, cache: cache);
            return string.Join("\n", map.Links.Where(l => !l.Sure).Select(l => $"{l.FromFile}:{l.Line} guess {l.To.Label}").Concat(map.Loose.Select(l => $"{l.FromFile}:{l.Line} open {l.Name}")).Distinct().Order(StringComparer.Ordinal));
        }
        Check.Equal(true, Told(null).Split('\n').Length > 15, "without it, much is open");
        Check.Equal("", Told(new CodeCache("none", Path.Combine(RecordedSample, "seen.json"))), "with it, nothing is");
    }

    public static void TheCodeGraphIsRightWithWhatTheTestsShowed()
    {
        for (var i = 0; i < 4; i++)
        {
            var seed = Random.Shared.Next();
            using var folder = new TempFolder("cggraph-");
            var tally = GraphCheck.Run(RecordedFiles, 15, new Random(seed), folder.Path, simple: i == 0, new CodeCache(Path.Combine(folder.Path, "code"), Path.Combine(RecordedSample, "seen.json")));
            Check.Equal(null, tally.Wrong, $"seed {seed}");
        }
    }

    public static void RunningTheTestsNotesWhatFunctionsAreGiven()
    {
        var node = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => d.Length > 0 && (File.Exists(Path.Combine(d, "node")) || File.Exists(Path.Combine(d, "node.exe"))));
        if (!node) { Console.WriteLine("      (not tried: Node isn't on this computer)"); return; }

        using var r = new TempRepo(VersionControl.Git.Folder.Read(RecordedSample).Where(f => f.Key != "seen.json").Select(f => (f.Key, f.Value)).ToArray());
        string[] Code() => Directory.GetFiles(r.Dir, "*.*js", SearchOption.AllDirectories).Where(f => !f.Contains(".git")).Order(StringComparer.Ordinal).Select(File.ReadAllText).ToArray();
        var code = Code();
        using var recorder = TestRecorder.For(r.Dir)!;
        var start = new System.Diagnostics.ProcessStartInfo("node", "--test") { WorkingDirectory = r.Dir, RedirectStandardOutput = true };
        foreach (var (name, value) in recorder.Environment) start.Environment[name] = value;
        using (var run = System.Diagnostics.Process.Start(start)!)
        {
            var said = run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            Check.Equal(0, run.ExitCode, "the tests pass all the same: " + said);
        }
        Check.Equal(true, code.SequenceEqual(Code()), "the files are as they were");
        Check.Equal(true, recorder.Keep(r.Repo.Git), "it is all new");
        Check.Equal(false, recorder.Keep(r.Repo.Git), "and then it isn't");
        Check.Equal(File.ReadAllText(Path.Combine(RecordedSample, "seen.json")), File.ReadAllText(Path.Combine(r.Repo.Git.DataDir, SeenTypes.FileName)), "what was noted");
        Check.Equal("", Git(r.Dir, "status", "--porcelain").Trim(), "git has nothing to do with it");
    }

    public static void AProjectWithoutJavaScriptHasNothingToRecord()
    {
        using var r = new TempRepo(("Pay.cs", "class Pay;\n"));
        Check.Equal(true, TestRecorder.For(r.Dir) is null, "nothing of it runs in Node");
    }
}

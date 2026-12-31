// Runs all tests of the app and of ChangeGraph, in several programs at once: dotnet run tests/all.cs
//
// In one program the app's tests take turns, since they share its one window thread, and need over eight minutes. Here each
// class gets a program of its own, and ChangeGraph's tests are shared out over several. Only what fails is shown. Words after -- run only the classes whose names have one of them:
// dotnet run tests/all.cs -- CheckTests TogetherTests
#:property ManagePackageVersionsCentrally=false
#:property PublishAot=false

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

var began = Stopwatch.StartNew();
var tests = Path.GetDirectoryName(Here())!;
var (app, graph) = (Path.Combine(tests, "spaice.dev.App.Tests"), Path.Combine(tests, "ChangeGraph.Tests"));

// One after the other: they build the same projects.
foreach (var project in new[] { app, graph })
    if (await Run("dotnet", ["build", project, "-v", "q", "-clp:ErrorsOnly"]) is { Code: not 0 } broken)
    {
        Console.WriteLine(broken.Said);
        return 1;
    }

string Program(string project) => Path.Combine(project, "bin", "Debug", "net10.0", Path.GetFileName(project) + (OperatingSystem.IsWindows() ? ".exe" : ""));

var listed = await Run(Program(app), ["-list", "classes", "-noLogo"]);
var classes = listed.Said.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(l => Regex.IsMatch(l, @"^spaice\.dev\.App\.Tests\.\w+$")).ToList();
if (classes.Count == 0)
{
    Console.WriteLine("No tests were found:\n" + listed.Said);
    return 1;
}
// The longest first, so that none of them is left over at the end.
string[] longest = ["ChangeGraph", "LargeProjectTests", "HandOverTests", "TaskCheckTests"];
const int parts = 8;
var jobs = classes.Select(c => (Name: c[(c.LastIndexOf('.') + 1)..], Program: Program(app), Args: new[] { "-class", c, "-noLogo", "-noColor" }))
    .Concat(Enumerable.Range(1, parts).Select(n => (Name: $"ChangeGraph {n}", Program: Program(graph), Args: new[] { "part", $"{n}", $"{parts}" }))).ToList();
jobs = jobs.OrderBy(j => Array.IndexOf(longest, j.Name.Split(' ')[0]) is >= 0 and var at ? at : longest.Length).ToList();
if (args.Length > 0) jobs = jobs.Where(j => args.Any(a => j.Name.Contains(a, StringComparison.OrdinalIgnoreCase))).ToList();

var failed = new ConcurrentBag<string>();
var took = new ConcurrentBag<(string Name, double Seconds)>();
// More at once take longer, however many cores there are: the tests write thousands of files, and a virus scanner looks at each.
await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 3, 1, 8) }, async (job, _) =>
{
    var watch = Stopwatch.StartNew();
    var (code, said) = await Run(job.Program, job.Args);
    took.Add((job.Name, watch.Elapsed.TotalSeconds));
    if (code == 0) return;
    failed.Add(job.Name);
    lock (failed) Console.WriteLine($"---------- {job.Name}\n{said.Trim()}\n");
});
Console.WriteLine($"{jobs.Count - failed.Count} of {jobs.Count} pass, in {began.Elapsed.TotalSeconds:0} seconds. The slowest: {string.Join(", ", took.OrderByDescending(t => t.Seconds).Take(3).Select(t => $"{t.Name} ({t.Seconds:0} s)"))}.");
if (!failed.IsEmpty) Console.WriteLine($"Failed: {string.Join(", ", failed.Order())}");
return failed.IsEmpty && jobs.Count > 0 ? 0 : 1;

async Task<(int Code, string Said)> Run(string program, string[] with)
{
    var start = new ProcessStartInfo(program) { WorkingDirectory = Path.GetDirectoryName(tests)!, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var a in with) start.ArgumentList.Add(a);
    using var process = Process.Start(start)!;
    var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
    await process.WaitForExitAsync();
    return (process.ExitCode, await output + await errors);
}

static string Here([CallerFilePath] string path = "") => path;

// Takes a feature out and runs all tests without it: dotnet run tests/without.cs -- src/Components/Tasks/Plan
//
// That is how to see that nothing else needs it: its folder goes, in a copy of this one, and with it those of the features that
// say they use it. What is left has to build and pass as it is. Tests elsewhere that name something of it go too, and are
// said. Features that agents can't run without, such as Tasks.Runs, aren't for this: MissingComponentTests opens the window
// without each. The copy stays in the temporary folder when something fails, to look at. Words after the folder run only the
// test classes whose names have one of them.
#:property ManagePackageVersionsCentrally=false
#:property PublishAot=false

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Here())!, ".."));
var folder = args.Length > 0 ? Path.GetFullPath(args[0], root) : "";
if (!folder.StartsWith(Path.Combine(root, "src", "Components") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.GetFiles(folder, "*.csproj").Length != 1)
{
    Console.WriteLine("Say which feature: dotnet run tests/without.cs -- src/Components/Tasks/Plan");
    return 1;
}

var copy = Path.Combine(Path.GetTempPath(), "spaice.dev-without", Guid.NewGuid().ToString("N")[..8]);
// Those that use it, and those that use them, go with it.
var projects = Directory.GetFiles(Path.Combine(root, "src", "Components"), "*.csproj", SearchOption.AllDirectories)
    .ToDictionary(p => Path.GetFileNameWithoutExtension(p)["spaice.dev.".Length..], p => (Folder: Path.GetDirectoryName(p)!, Uses: Regex.Match(File.ReadAllText(p), "<Uses>(.*)</Uses>").Groups[1].Value.Split(';')));
var gone = new HashSet<string> { projects.First(p => p.Value.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)).Key };
while (projects.Where(p => p.Value.Uses.Any(gone.Contains)).Select(p => gone.Add(p.Key)).ToList().Contains(true)) { }
var folders = gone.Select(g => projects[g].Folder + Path.DirectorySeparatorChar).ToList();
bool IsGone(string file) => folders.Any(d => file.StartsWith(d, StringComparison.OrdinalIgnoreCase));

// What is in git, and what is new and not ignored: as it is now, committed or not.
var files = await Said("git", ["ls-files", "--cached", "--others", "--exclude-standard", "-z"]);
var left = files.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(f => Path.GetFullPath(f, root))
    .Where(File.Exists).ToList();
// What the tests may name: the types that are gone, and what those features' tests call them.
IEnumerable<string> Names(string file) => Regex.Matches(File.ReadAllText(file), Path.GetFileName(file) == "Parts.cs" ? @"public \w+ (\w+) =>" : @"^public (?:\w+ )*?(?:class|record struct|record|enum|interface) (\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value);
var names = left.Where(f => IsGone(f) && f.EndsWith(".cs")).SelectMany(Names).ToHashSet();
bool NamesIt(string file) => Regex.IsMatch(Regex.Replace(File.ReadAllText(file), @"//[^\n]*|""[^""\n]*""", ""), $@"(?<!using [\w.]*)\b({string.Join('|', names)})\b");
var tests = new List<string>();
// Tests that use one of those go as well, but not for a part of a class whose other parts stay.
while (names.Count > 0 && left.Where(f => !IsGone(f) && !tests.Contains(f) && f.EndsWith("Tests.cs") && NamesIt(f)).ToList() is { Count: > 0 } more)
{
    tests.AddRange(more);
    names.UnionWith(more.Where(f => !File.ReadAllText(f).Contains(" partial class ")).SelectMany(Names));
}
left.RemoveAll(f => IsGone(f) || tests.Contains(f));
// A module with no feature left has no namespace to use.
var modules = projects.Keys.Except(gone).Select(n => n.Split('.')[0]).ToHashSet();
var none = gone.Select(n => n.Split('.')[0]).Where(m => !modules.Contains(m)).ToHashSet();
Parallel.ForEach(left, f =>
{
    var to = Path.Combine(copy, Path.GetRelativePath(root, f));
    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
    File.Copy(f, to);
});
if (none.Count > 0)
    foreach (var f in Directory.GetFiles(copy, "*.cs", SearchOption.AllDirectories))
        if (File.ReadAllText(f) is var text && Regex.Replace(text, $@"^using spaice\.dev\.({string.Join('|', none)});\n", "", RegexOptions.Multiline) is var less && less != text) File.WriteAllText(f, less);
Console.WriteLine($"Without {string.Join(", ", gone)}, in {copy}");
if (tests.Count > 0) Console.WriteLine($"Without the tests that name something of it: {string.Join(", ", tests.Select(Path.GetFileNameWithoutExtension))}");

using var run = Process.Start(new ProcessStartInfo("dotnet", ["run", "tests/all.cs", "--", .. args.Skip(1)]) { WorkingDirectory = copy })!;
await run.WaitForExitAsync();
if (run.ExitCode == 0) Directory.Delete(copy, recursive: true);
return run.ExitCode;

async Task<string> Said(string program, string[] with)
{
    using var process = Process.Start(new ProcessStartInfo(program, with) { WorkingDirectory = root, RedirectStandardOutput = true })!;
    var said = await process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync();
    return said;
}

static string Here([CallerFilePath] string path = "") => path;

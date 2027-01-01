using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// Keeps the modules apart, each a folder of the app: what one may use, how large a file may be, and that what a module
/// adds is found. A new module needs nothing here.
/// </summary>
public class ModuleTests
{
    /// <summary>From the bottom up: a module may use those before it. One that isn't here is new: it may use all of these, and no other module may use it.</summary>
    private static readonly string[] Modules = ["Model", "Base", "Frame", "Agents", "Changes", "Tasks", "Checks", "Shipping", "Features", "Projects", "Chat"];

    /// <summary>Folders that aren't modules. VersionControl is a project of its own, which can't use the app.</summary>
    private static readonly string[] Others = ["Assets", "Controls", "Styles", "generated", "VersionControl", "bin", "obj"];

    private static readonly string App = Path.GetFullPath(Path.Combine(Here(), "../../src/spaice.dev.App"));

    private static string Here([CallerFilePath] string file = "") => Path.GetDirectoryName(file)!;

    /// <summary>The app's own source files, each with its module; "" for those of the app itself, which puts the modules together.</summary>
    private static List<(string Module, string Name, string Text)> Files()
        => new DirectoryInfo(App).GetDirectories().Where(d => !Others.Contains(d.Name)).Append(new DirectoryInfo(App))
            .SelectMany(d => d.GetFiles("*", d.FullName == App ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories)
                .Where(f => f.Extension is ".cs" or ".razor" && f.Name != "_Imports.razor")
                .Select(f => (d.FullName == App ? "" : d.Name, f.Name, File.ReadAllText(f.FullName)))).ToList();

    private static bool MayUse(string module, string other)
    {
        if (module == other || module == "") return true;
        var (at, below) = (Array.IndexOf(Modules, module), Array.IndexOf(Modules, other));
        return below >= 0 && (at < 0 || below < at);
    }

    [Fact]
    public void A_module_uses_only_those_below_it()
    {
        var files = Files();
        Assert.Subset(files.Select(f => f.Module).ToHashSet(), Modules.ToHashSet());

        // C# says which modules it uses at the top of the file. Pages see all of them, and the app's own classes need no
        // using anywhere: those are looked for by name.
        var named = files.SelectMany(f => Regex.Matches(f.Text, @"^public (?:\w+ )*?(?:class|record struct|record|enum|interface) (\w+)", RegexOptions.Multiline)
                .Select(m => (f.Module, Type: m.Groups[1].Value)).Concat(f.Name.EndsWith(".razor") ? [(f.Module, Type: f.Name[..^6])] : []))
            .DistinctBy(x => x.Type).ToDictionary(x => x.Type, x => x.Module);
        var wrong = new List<string>();
        foreach (var (module, name, text) in files)
        {
            foreach (Match use in Regex.Matches(text, @"^@?using (?:static )?spaice\.dev\.App\.(\w+)", RegexOptions.Multiline))
                if (!Others.Contains(use.Groups[1].Value) && !MayUse(module, use.Groups[1].Value)) wrong.Add($"{module}/{name} uses {use.Groups[1].Value}");
            var code = Regex.Replace(text, @"@\*.*?\*@|//[^\n]*|""[^""\n@]*""", " ", RegexOptions.Singleline);
            foreach (Match use in Regex.Matches(code, @"(?<![\w.])([A-Z]\w+)(?=[.<>?\s])"))
                if (named.TryGetValue(use.Value, out var other) && (other == "" || name.EndsWith(".razor")) && !MayUse(module, other)) wrong.Add($"{module}/{name} uses {use.Value} of {(other == "" ? "the app" : other)}");
        }
        Assert.Empty(wrong.Distinct());
    }

    /// <summary>The components' source files, each with the folder of its blade and its own.</summary>
    private static List<(string Blade, string Component, string Name, string Text)> ComponentFiles()
        => Directory.GetFiles(Path.Combine(App, "../Components"), "*.csproj", SearchOption.AllDirectories).Select(p => new FileInfo(p).Directory!)
            .SelectMany(d => d.GetFiles().Where(f => f.Extension is ".cs" or ".razor").Select(f => (d.Parent!.Name, d.Name, f.Name, File.ReadAllText(f.FullName)))).ToList();

    /// <summary>
    /// That a component refers to no other is seen to by the build (src/Components/Directory.Build.targets). This is about the
    /// core: a component may use the logic of the module its folder is named after and of those below it. The core has no
    /// pages to show but the shared ones in Frame: what belongs to a blade is a component.
    /// </summary>
    [Fact]
    public void A_component_uses_only_its_own_module_and_those_below_it()
    {
        var files = ComponentFiles();
        Assert.NotEmpty(files);
        Assert.Empty(Files().Where(f => f.Name.EndsWith(".razor") && f.Module is not ("" or "Frame")).Select(f => $"{f.Module}/{f.Name} should be a component"));
        // Pages see most modules without a using: what they use is looked for by its name.
        var named = Files().Where(f => f.Module != "").SelectMany(f => Regex.Matches(f.Text, @"^public (?:\w+ )*?(?:class|record struct|record|enum|interface) (\w+)", RegexOptions.Multiline).Select(m => (f.Module, Type: m.Groups[1].Value)))
            .DistinctBy(x => x.Type).ToDictionary(x => x.Type, x => x.Module);
        var wrong = new List<string>();
        foreach (var (blade, component, name, text) in files)
        {
            wrong.AddRange(Regex.Matches(text, @"^@?using (?:static )?spaice\.dev\.App\.(\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value)
                .Where(module => !Others.Contains(module) && !MayUse(blade, module)).Select(module => $"{blade}/{component}/{name} uses {module}"));
            wrong.AddRange(Regex.Matches(text, @"^@inject (\w+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value)
                .Where(type => named.TryGetValue(type, out var module) && !MayUse(blade, module)).Select(type => $"{blade}/{component}/{name} uses {type} of {named[type]}"));
        }
        Assert.Empty(wrong.Distinct());
    }

    [Fact]
    public void No_file_of_the_app_is_longer_than_600_lines()
        => Assert.Empty(Files().Select(f => (f.Name, f.Text)).Concat(ComponentFiles().Select(f => (f.Name, f.Text))).Select(f => (f.Name, Lines: f.Text.Count(c => c == '\n'))).Where(f => f.Lines > 600));

    [AvaloniaFact]
    public void What_a_module_adds_is_found()
    {
        using var app = new AppHarness();
        var types = app.Store.App.Get<Layout>().Components.Values.Select(c => c.Assembly).Append(typeof(Spaice).Assembly).SelectMany(a => a.GetTypes()).ToList();

        // Two parts that need each other can't be made.
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        app.Store.App.AddTo(services);
        Assert.Equal(app.Store.App.Parts.Count + 2, services.Count);

        // Only parts are asked by the hooks.
        Assert.Empty(types.Where(t => t is { IsClass: true, IsAbstract: false } && t.IsAssignableTo(typeof(IHook))).Except(app.Store.App.Parts));

    }

    [AvaloniaFact]
    public void Every_command_has_a_name_of_its_own_and_says_what_it_does()
    {
        using var app = new AppHarness();
        var commands = app.Store.App.Get<CommandList>().All;
        Assert.Empty(commands.GroupBy(c => c.Name).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.All(commands, c => Assert.False(string.IsNullOrWhiteSpace(c.Help), c.Name));
    }

    /// <summary>When a run ends its feature is checked first, then a change it was asked for is handed over, and a plan goes on last.</summary>
    [AvaloniaFact]
    public void What_follows_a_run_comes_in_its_order()
    {
        using var app = new AppHarness();
        var order = app.Store.App.Get<Hooks>().Of<IFollowsTasks>().Select(x => x.GetType()).ToList();
        Assert.True(order.IndexOf(typeof(Checks.FeatureChecks)) < order.IndexOf(typeof(Tasks.HandOvers)));
        Assert.Equal(typeof(Tasks.Plans), order[^1]);
    }
}

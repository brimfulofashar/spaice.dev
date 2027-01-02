using System.Runtime.CompilerServices;
using spaice.dev.App.Frame;
using spaice.dev.Features;
using spaice.dev.Projects;
using spaice.dev.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// Takes out each feature in turn, and with it those that rely on it, and uses the rest of the window. They are found by their
/// projects, so a new one needs nothing here, unless it acts on messages. They are shared out over a few classes, which run at the same time.
/// </summary>
public abstract class MissingComponentTests
{
    /// <summary>A message for each component that acts on any.</summary>
    private static readonly Dictionary<string, string> Asked = new()
    {
        ["Chat.Prompt"] = WindowMessages.FocusPrompt,
        ["Features.Role"] = RoleMessages.Edit,
        ["Features.Tree"] = FeatureMessages.AddSubfeature,
        ["Projects.Dialog"] = ProjectMessages.EditSettings,
        ["Projects.List"] = ProjectMessages.Remove,
        ["Tasks.Tree"] = TaskMessages.AddSubtask,
    };

    /// <summary>Every feature there is a project of, by the name it has in layout.json.</summary>
    public static IReadOnlyList<string> There { get; } = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Here())!, "../../../src/Components"), "*.csproj", SearchOption.AllDirectories)
        .Select(p => Path.GetFileNameWithoutExtension(p)["spaice.dev.".Length..]).Order(StringComparer.Ordinal).ToList();

    private static string Here([CallerFilePath] string file = "") => file;

    /// <summary>The components of some blades. As object[]: with xunit's own rows, the headless runner found no cases, and said nothing.</summary>
    public static IEnumerable<object[]> Of(string blades) => There.Where(c => blades.Split(' ').Contains(c.Split('.')[0])).Select(c => new object[] { c });

    /// <summary>The components there are, with a stand-in for one of them, or without it.</summary>
    public static Layout With(string component, Type? instead = null)
    {
        return instead is null ? new Layout(without: [component]) : new Layout(instead: new Dictionary<string, Type> { [component] = instead });
    }

    /// <summary>What it takes to work on a task: without one of these there is only the window to look at.</summary>
    private static readonly string[] ForWork = ["Projects.Setup", "Features.Edits", "Tasks.Runs", "Tasks.Recording", "Tasks.Notes"];

    /// <summary>No component stopped, or is missed by another. Says what the window says of it.</summary>
    private static void NothingIsBroken(AppHarness app)
        => Assert.Empty(app.All<TextBlock>().Where(t => t.Text?.Contains(" isn't here") == true || t.Text?.Contains(" stopped working") == true).Select(t => $"{t.Text} {ToolTip.GetTip(t)}"));

    protected static void Check(string component)
    {
        var layout = With(component);
        var works = ForWork.All(layout.Features.ContainsKey);
        using var app = new AppHarness(seed: works, layout: layout);
        app.Click(app.All<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("Switch to") == true));
        // Nobody counts on it, so nothing says that it's gone. Those that rely on it are gone with it.
        NothingIsBroken(app);
        app.Screenshot("93-without-" + component);

        if (!works) return;
        // The others and the commands go on, also about features.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        Assert.NotEmpty(app.Texts("Add a banner to the home page"));
        app.NewFeature("Checkout", app.RootNode);
        app.Prompt("Make checkout blue", () => app.Write("css/checkout.css", ".checkout { background: navy; }\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Pump();
        Assert.Equal("Checkout", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Feature);
        NothingIsBroken(app);

        // What the missing one would have done says so.
        if (!Asked.TryGetValue(component, out var message)) return;
        app.Store.App.Get<Messages>().Send(message);
        Assert.Contains("isn't here", app.Store.Notices.Problem!.Text);
    }
}

public class MissingInChatTests : MissingComponentTests
{
    [AvaloniaTheory]
    [MemberData(nameof(Of), "Chat Checks")]
    public void The_rest_of_the_window_works(string component) => Check(component);
}

public class MissingInChangesTests : MissingComponentTests
{
    [AvaloniaTheory]
    [MemberData(nameof(Of), "Changes Shipping")]
    public void The_rest_of_the_window_works(string component) => Check(component);
}

public class MissingInFeaturesTests : MissingComponentTests
{
    [AvaloniaTheory]
    [MemberData(nameof(Of), "Features Projects")]
    public void The_rest_of_the_window_works(string component) => Check(component);
}

public class MissingInTasksTests : MissingComponentTests
{
    [AvaloniaTheory]
    [MemberData(nameof(Of), "Tasks")]
    public void The_rest_of_the_window_works(string component) => Check(component);

    /// <summary>A component in a folder that none of these classes is about would go untested.</summary>
    [Fact]
    public void Every_component_is_taken_out_by_one_of_these()
    {
        var taken = typeof(MissingComponentTests).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(MissingComponentTests)))
            .SelectMany(t => t.GetMethod(nameof(The_rest_of_the_window_works))!.GetCustomAttributes(typeof(MemberDataAttribute), false).Cast<MemberDataAttribute>())
            .SelectMany(x => Of((string)x.Arguments.Single()!)).Select(x => (string)x[0]).ToList();
        Assert.Equal(There, taken.Order(StringComparer.Ordinal));
    }
}

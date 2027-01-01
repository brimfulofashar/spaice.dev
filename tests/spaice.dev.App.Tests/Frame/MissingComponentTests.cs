using System.Runtime.CompilerServices;
using spaice.dev.App.Chat;
using spaice.dev.App.Features;
using spaice.dev.App.Frame;
using spaice.dev.App.Projects;
using spaice.dev.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// Takes out each component in turn and uses the rest of the window. The components are found by their projects, so a new one
/// needs nothing here, unless it acts on messages. They are shared out over a few classes, which run at the same time.
/// </summary>
public abstract class MissingComponentTests
{
    /// <summary>The components that show only when they are asked for, so that nothing is missed before.</summary>
    private static readonly string[] Hidden = ["Features.Role", "Projects.Dialog", "Tasks.Work"];

    /// <summary>A message for each component that acts on any.</summary>
    private static readonly Dictionary<string, string> Asked = new()
    {
        ["Chat.Prompt"] = ChatMessages.FocusPrompt,
        ["Features.Role"] = FeatureMessages.EditRole,
        ["Features.Tree"] = FeatureMessages.AddSubfeature,
        ["Projects.Dialog"] = ProjectMessages.EditSettings,
        ["Projects.List"] = ProjectMessages.Remove,
        ["Tasks.Tree"] = TaskMessages.AddSubtask,
    };

    /// <summary>Every component there is a project of, by the name it has in layout.json.</summary>
    public static IReadOnlyList<string> There { get; } = Directory.GetFiles(Path.Combine(Path.GetDirectoryName(Here())!, "../../../src/Components"), "*.csproj", SearchOption.AllDirectories)
        .Select(p => Path.GetFileNameWithoutExtension(p)["spaice.dev.".Length..]).Order(StringComparer.Ordinal).ToList();

    private static string Here([CallerFilePath] string file = "") => file;

    /// <summary>The components of some blades. As object[]: with xunit's own rows, the headless runner found no cases, and said nothing.</summary>
    public static IEnumerable<object[]> Of(string blades) => There.Where(c => blades.Split(' ').Contains(c.Split('.')[0])).Select(c => new object[] { c });

    /// <summary>The components there are, with a stand-in for one of them, or without it.</summary>
    public static Layout With(string component, Type? instead = null)
    {
        var usual = new Layout();
        return new Layout(null, name => name == component ? instead : usual.Find(name));
    }

    protected static void Check(string component)
    {
        using var app = new AppHarness(layout: With(component));
        app.Click(app.All<Button>().First(b => b.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(b)?.StartsWith("Switch to") == true));
        Assert.Equal(!Hidden.Contains(component), app.Texts(component + " isn't here.").Any());
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text?.Contains(" stopped working") == true);
        app.Screenshot("93-without-" + component);

        // The others and the commands go on, also about features.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        Assert.NotEmpty(app.Texts("Add a banner to the home page"));
        app.NewFeature("Checkout", app.RootNode);
        app.Prompt("Make checkout blue", () => app.Write("css/checkout.css", ".checkout { background: navy; }\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Pump();
        Assert.Equal("Checkout", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Feature);
        Assert.DoesNotContain(app.All<TextBlock>(), t => t.Text?.Contains(" stopped working") == true);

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

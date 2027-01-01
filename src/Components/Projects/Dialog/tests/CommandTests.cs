using spaice.dev.App.Frame;
using spaice.dev.Features;
using spaice.dev.Projects;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

public class CommandTests
{
    [Fact]
    public void Suggestions_follow_the_line_being_typed_and_leave_out_what_is_there()
    {
        Assert.Equal(["npm run build", "npm run lint", "npm run dev"], CommandCatalog.Suggest("dotnet build\nnpm r"));
        Assert.DoesNotContain("dotnet build", CommandCatalog.Suggest("dotnet build\ndotnet b"));
        Assert.Contains("npm test", CommandCatalog.Suggest("test"));   // containing it, after those starting with it
        Assert.Empty(CommandCatalog.Suggest("dotnet build\n"));
        Assert.Equal("dotnet build\nnpm run build", CommandCatalog.Complete("dotnet build\nnpm r", "npm run build"));
        Assert.Equal("a\nb", CommandCatalog.With("a\n\nb\n", "c", false));
        Assert.Equal("a\nb\nc", CommandCatalog.With("a\r\nb", "c", true));
        Assert.All(CommandCatalog.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Tip)));
    }

    [AvaloniaFact]
    public void Popular_commands_are_tick_boxes_with_hints_and_the_field_suggests_as_you_type()
    {
        using var app = new AppHarness(seed: false);
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Pump();
        var f = app.Store.ProjectForms.PForm!;

        // One button beside the label opens a flyout: a tree of tools, each with its popular commands.
        Button Popular() => app.Named("Popular commands");
        Button Tick(string key) => app.Named("Tick " + key);
        bool Shows(string key) => app.All<Button>().Any(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Tick " + key && b.IsEffectivelyVisible);
        Assert.False(Shows(".NET"));   // closed until asked for
        app.Screenshot("18-commands-closed");

        app.MouseClick(Popular());
        Assert.All(CommandCatalog.PopularGroups, g => Assert.True(Shows(g.Key), g.Key));
        Assert.False(Shows("dotnet build"));   // the tools start folded when none of theirs is ticked
        app.MouseClick(Tick(".NET"));   // a tool's box ticks all its commands
        Assert.Equal(CommandCatalog.All.Where(c => c.Popular && c.Group == ".NET").Select(c => c.Command), CommandCatalog.Lines(f.Commands));
        app.MouseClick(Tick(".NET"));   // and, when all are ticked, unticks them
        Assert.Equal("", f.Commands);

        var tree = app.All<TreeView>().Single(t => t.Classes.Contains("cmds"));
        foreach (var item in tree.GetVisualDescendants().OfType<TreeViewItem>().Where(i => i.DataContext is TreeItem { Key: ".NET" or "Git" }))
            item.IsExpanded = true;
        app.Pump();
        app.MouseClick(Tick("dotnet build"));
        app.MouseClick(Tick("dotnet test"));
        app.MouseClick(Tick("git status"));
        Assert.Equal("dotnet build\ndotnet test\ngit status", f.Commands);
        Assert.Contains("check tick part", string.Join(" ", Tick(".NET").Classes));   // some of .NET's: half ticked
        var row = Tick("dotnet test").GetVisualAncestors().OfType<DockPanel>().First();
        Assert.Equal("Run the solution's tests.", ToolTip.GetTip(row));
        app.Screenshot("19-commands-open");
        app.MouseClick(Tick("dotnet test"));
        Assert.Equal("dotnet build\ngit status", f.Commands);
        Assert.NotEmpty(app.Texts("Popular commands  2  ▾"));

        app.PressKey(Key.Escape, PhysicalKey.Escape);   // Esc closes the flyout, not the dialog
        Assert.False(Shows(".NET"));
        Assert.NotNull(app.Store.ProjectForms.PForm);
        app.MouseClick(Popular());
        Assert.True(Shows("dotnet build"));   // a tool with ticked commands opens unfolded
        app.MouseClick(Popular());   // its button closes it
        Assert.False(Shows(".NET"));
        app.MouseClick(Popular());
        app.MouseClick(app.All<TextBlock>().First(t => t.Text == "Name"));   // so does a click elsewhere
        Assert.False(Shows(".NET"));
        Assert.NotNull(app.Store.ProjectForms.PForm);

        // Typing in the field: suggestions for the line being typed; Down and Enter pick one.
        var field = app.All<AutoCompleteBox>().Single(b => b.Classes.Contains("commands"));
        Assert.Equal("dotnet build\ngit status", field.Text);
        var input = field.GetVisualDescendants().OfType<TextBox>().First();
        input.Focus();
        input.CaretIndex = input.Text!.Length;
        app.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        app.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        app.Window.KeyTextInput("npm r");
        for (var i = 0; i < 20 && !field.IsDropDownOpen; i++) { app.Pump(); Thread.Sleep(20); }
        Assert.True(field.IsDropDownOpen, "the suggestions open");
        Assert.Equal(["npm run build", "npm run lint", "npm run dev"], field.ItemsSource!.Cast<object>().Concat(GetView(field)).Select(o => o.ToString()!).Distinct().Where(s => s.StartsWith("npm run")));
        app.Screenshot("16-suggest");
        app.Window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        app.Window.KeyReleaseQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
        app.Window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        app.Window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        app.Pump();
        Assert.Equal("dotnet build\ngit status\nnpm run build", f.Commands.Replace("\r\n", "\n"));
        app.MouseClick(Popular());
        Assert.Contains("on", Tick("npm run build").Classes);   // Node opens unfolded, with it ticked
        app.Screenshot("17-commands");
    }

    private static IEnumerable<object> GetView(AutoCompleteBox box)
        => typeof(AutoCompleteBox).GetField("_view", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(box) as IEnumerable<object> ?? [];
}

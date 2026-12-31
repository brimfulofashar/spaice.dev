using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// The prompt, for people who'd rather type: /commands answer in the stream and pick in the blades, the agent's own
/// commands pass through, and !commands run only what the project allows.
/// </summary>
public class PromptTests
{
    static string LastOut(AppHarness app) => app.Store.CommandLog.Shell.Last(l => l.Who is "out" or "err").Text;

    static TextBox Box(AppHarness app) => app.Prompt()!;

    [Fact]
    public void A_command_line_splits_into_its_name_and_arguments()
    {
        Assert.Equal(("cd", "Banner"), SpaiceCommand.Split("/CD  Banner "));
        Assert.Equal(("ls", ""), SpaiceCommand.Split("/ls"));
        Assert.Equal(["dotnet", "test", "--filter", "Name~Banner closes"], PlainCommand.Split("dotnet test --filter \"Name~Banner closes\""));
        Assert.All(Parts.SlashCommands.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Help)));
        Assert.Equal(Parts.SlashCommands.All.Count, Parts.SlashCommands.All.Select(c => c.Name).Distinct().Count());
    }

    [Fact]
    public void The_agents_slash_commands_come_from_its_first_event()
    {
        var events = ClaudeCodeAgent.Parse("""{"type":"system","subtype":"init","session_id":"s-1","slash_commands":["compact","/review","init"]}""").ToList();
        Assert.Equal(new AgentEvent("session", "s-1"), events[0]);
        Assert.Equal(new AgentEvent("commands", "compact\n/review\ninit"), events[1]);
    }

    [AvaloniaFact]
    public void Cd_ls_and_task_move_around_and_answer_in_the_stream_and_the_blades()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("/cd /")!);
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);
        app.Wait(app.Store.PromptLine.Submit("/cd banner")!);   // names ignore case
        Assert.Equal(app.BannerNode, app.Store.Data.U.Node);
        Assert.EndsWith(":/Banner", app.Store.PromptLine.PromptPath);

        app.Wait(app.Store.PromptLine.Submit("/ls")!);
        var ls = LastOut(app);
        Assert.Contains("1 ✔ Add a banner to the home page", ls);
        Assert.Contains("2 ✔ Let visitors close the banner", ls);

        app.Wait(app.Store.PromptLine.Submit("/task 2")!);
        Assert.Equal(app.Close.Id, app.Store.Data.U.Task);
        app.Wait(app.Store.PromptLine.Submit("/task add a")!);   // or by the start of its title
        Assert.Equal(app.Banner.Id, app.Store.Data.U.Task);

        app.Wait(app.Store.PromptLine.Submit("/cd ..")!);   // out of the task, then out of its feature
        Assert.Equal((app.BannerNode, null), (app.Store.Data.U.Node, app.Store.Data.U.Task));
        app.Wait(app.Store.PromptLine.Submit("/cd ..")!);
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);
        app.Wait(app.Store.PromptLine.Submit("/cd Nowhere")!);
        Assert.Equal("err", app.Store.CommandLog.Shell[^1].Who);
        Assert.Contains("Here: Banner", app.Store.CommandLog.Shell[^1].Text);
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);

        // What was typed shows in the stream, as a shell would.
        app.Pump();
        Assert.NotEmpty(app.Texts("› /cd Nowhere"));
        Assert.Equal(["/cd /", "/cd banner", "/ls", "/task 2", "/task add a", "/cd ..", "/cd Nowhere"], app.Store.Data.U.History);
    }

    [AvaloniaFact]
    public void Log_diff_and_why_read_the_tasks_files()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("/log")!);
        var log = LastOut(app);
        Assert.Contains("css/banner.css", log);
        Assert.Contains("index.html", log);

        var first = log.Contains("1 A css/banner.css") ? "css/banner.css" : "index.html";
        app.Wait(app.Store.PromptLine.Submit("/diff 1")!);
        Assert.Equal(first, app.Store.Data.U.File);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Who == "diff" && l.Text.Contains("+ "));

        app.Wait(app.Store.PromptLine.Submit("/diff index.html")!);
        Assert.Equal("index.html", app.Store.Data.U.File);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Who == "diff" && l.Text.Contains("+   <div class=\"banner\">Half price on Fridays</div>"));

        app.Wait(app.Store.PromptLine.Submit("/why")!);
        Assert.Contains("Added a gold banner above the heading", LastOut(app));
    }

    [AvaloniaFact]
    public void Plain_text_goes_to_the_agent_and_its_own_commands_pass_through()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Wait(app.Store.PromptLine.Submit("Make the banner red")!);
        Assert.Equal("Make the banner red", app.Agent.Prompts[^1].Prompt);
        var asked = app.Agent.Prompts.Count;

        // The agent listed its commands: they go to it as the task's next prompt, and win over spaice's of the same name.
        app.Store.AgentTurns.SetAgentCommands("/compact\n/review\nhelp");
        app.Wait(app.Store.PromptLine.Submit("/compact")!);
        Assert.Equal("/compact", app.Agent.Prompts[^1].Prompt);
        app.Wait(app.Store.PromptLine.Submit("/help")!);
        Assert.Equal("/help", app.Agent.Prompts[^1].Prompt);
        Assert.Equal(asked + 2, app.Agent.Prompts.Count);

        // spaice's stays reachable; a name neither has is refused, not sent.
        app.Wait(app.Store.PromptLine.Submit("/spaice:help")!);
        Assert.Contains("/cd", LastOut(app));
        app.Wait(app.Store.PromptLine.Submit("/nope")!);
        Assert.Equal("err", app.Store.CommandLog.Shell[^1].Who);
        Assert.Equal(asked + 2, app.Agent.Prompts.Count);

        // Completion says whose each command is.
        var c = app.Store.Completion.Suggest("/c");
        Assert.Contains(c, s => s.Label == "/compact" && s.From == "agent");
        Assert.Contains(c, s => s.Label.StartsWith("/cd") && s.From == "spaice");
        Assert.Contains(app.Store.Completion.Suggest("/he"), s => s.Insert == "/spaice:help " && s.From == "spaice");
    }

    [AvaloniaFact]
    public void A_bang_runs_only_the_projects_allowed_commands()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("!")!);
        Assert.Equal("Allowed here: dotnet run, npm start", LastOut(app));
        app.Project.Commands = ["dotnet build", "npm test"];

        app.Wait(app.Store.PromptLine.Submit("!del index.html")!);
        Assert.Contains("isn't one of the project's allowed commands", LastOut(app));
        app.Wait(app.Store.PromptLine.Submit("!dotnet build & del index.html")!);
        Assert.StartsWith("One plain command only", LastOut(app));
        Assert.True(File.Exists(Path.Combine(app.Folder, "index.html")));

        app.Wait(app.Store.PromptLine.Submit("!dotnet build --version")!);
        Assert.Null(app.Store.AllowedCommands.CommandRunning);
        Assert.Matches(@"\d+\.\d+", app.Store.CommandLog.Shell.Last(l => l.Who == "out").Text);
    }

    [AvaloniaFact]
    public void The_box_keeps_a_history_and_completes_commands()
    {
        using var app = new AppHarness();
        var box = Box(app);
        box.Focus();
        app.Pump();

        app.Window.KeyTextInput("/ls");
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("", box.Text ?? "");
        Assert.Contains(app.Store.CommandLog.Shell, l => l is { Who: "cmd", Text: "/ls" });

        app.Window.KeyTextInput("/cd");
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("/cd", box.Text);
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("/ls", box.Text);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.Equal("", box.Text ?? "");

        // Ctrl+R finds the newest entry with what's typed.
        app.Window.KeyTextInput("l");
        app.PressKey(Key.R, PhysicalKey.R, RawInputModifiers.Control);
        Assert.Equal("/ls", box.Text);
        box.Text = "";
        app.Pump();

        // Tab completes as far as the commands agree, and the list says what each does.
        app.Window.KeyTextInput("/diffv");
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("/diffview [inline | side | whole | changes]") == true);
        app.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.Equal("/diffview ", box.Text);
        Assert.Equal("/peek ", app.Store.Completion.Complete("/pee"));
        Assert.Equal("/pe", app.Store.Completion.Complete("/pe"));   // /peek and /period
        Assert.Equal("/cd /Banner/", app.Store.Completion.Complete("/cd /B"));
    }

    [AvaloniaFact]
    public void The_completion_list_is_chosen_from_with_the_keyboard()
    {
        using var app = new AppHarness();
        var box = Box(app);
        box.Focus();
        app.Pump();
        Button Chosen() => app.All<Button>().Single(b => b.Classes.Contains("sugg") && b.Classes.Contains("on"));
        string Label(Button b) => b.GetVisualDescendants().OfType<TextBlock>().Last().Text!;

        // "/p" offers /peek, /plan, /publish, /push; ↓ chooses the first, ↓ ↓ the third, ↑ goes back one.
        app.Window.KeyTextInput("/p");
        app.Pump();
        var offered = app.Store.Completion.Suggest("/p");
        Assert.Equal(offered.Count, app.All<Button>().Count(b => b.Classes.Contains("sugg")));
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("on") && b.Classes.Contains("sugg"));
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        Assert.StartsWith(offered[0].Label, Label(Chosen()));
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.StartsWith(offered[1].Label, Label(Chosen()));
        app.Screenshot("44-completion-pick");
        Assert.Equal("/p", box.Text);   // choosing doesn't touch the box, or the history

        // Enter takes the chosen one instead of sending; the list then offers its arguments.
        var asked = app.Store.CommandLog.Shell.Count;
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal(offered[1].Insert, box.Text);
        Assert.Equal(asked, app.Store.CommandLog.Shell.Count);
        Assert.True(box.IsFocused);

        // ↑ from nothing chosen wraps to the last; Tab takes it.
        box.Text = "/diffv";
        app.Pump();
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        app.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.Equal("/diffview ", box.Text);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("/diffview side", box.Text);

        // Esc hides the list until the text changes; Enter then sends what's typed.
        app.PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("sugg"));
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("/diffview side", app.Store.CommandLog.Shell.Last(l => l.Who == "cmd").Text);

        // A click takes an entry too, and the keyboard stays in the box.
        app.Window.KeyTextInput("/he");
        app.Pump();
        app.MouseClick(app.All<Button>().First(b => b.Classes.Contains("sugg")));
        Assert.Equal("/help ", box.Text);
        Assert.True(box.IsFocused);
    }

    [AvaloniaFact]
    public void Clicks_show_the_command_they_stand_for()
    {
        using var app = new AppHarness();
        app.Click(app.ButtonWithText("Task"));
        Assert.Null(app.Store.Data.U.Task);
        Assert.Equal("/new", app.Store.CommandLog.Shell.Last(l => l.Who == "cmd").Text);
    }
}

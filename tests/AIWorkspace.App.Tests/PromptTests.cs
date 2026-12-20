using AIWorkspace.App.Services;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>
/// The prompt, for people who'd rather type: /commands answer in the stream and pick in the blades, the agent's own
/// commands pass through, !commands run only what the project allows, and Ctrl+. switches to the prompt view.
/// </summary>
public class PromptTests
{
    static string LastOut(AppHarness app) => app.Store.Shell.Last(l => l.Who is "out" or "err").Text;

    static TextBox Box(AppHarness app) => app.All<TextBox>().Single(t => t.Classes.Contains("chat-in"));

    [Fact]
    public void A_command_line_splits_into_its_name_and_arguments()
    {
        Assert.Equal(("cd", "main/Banner"), SpaiceCommands.Split("/CD  main/Banner "));
        Assert.Equal(("ls", ""), SpaiceCommands.Split("/ls"));
        Assert.Equal(["dotnet", "test", "--filter", "Name~Banner closes"], WorkspaceStore.SplitArgs("dotnet test --filter \"Name~Banner closes\""));
        Assert.All(SpaiceCommands.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Help)));
        Assert.Equal(SpaiceCommands.All.Count, SpaiceCommands.All.Select(c => c.Name).Distinct().Count());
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
        app.Wait(app.Store.Submit("/cd /")!);
        Assert.Equal(app.RootNode, app.Store.U.Node);
        app.Wait(app.Store.Submit("/cd banner")!);   // names ignore case
        Assert.Equal(app.BannerNode, app.Store.U.Node);
        Assert.EndsWith(":/main/Banner", app.Store.PromptPath);

        app.Wait(app.Store.Submit("/ls")!);
        var ls = LastOut(app);
        Assert.Contains("1 ✓ Add a banner to the home page", ls);
        Assert.Contains("2 ✓ Let visitors close the banner", ls);

        app.Wait(app.Store.Submit("/task 2")!);
        Assert.Equal(app.Close.Id, app.Store.U.Task);
        app.Wait(app.Store.Submit("/task add a")!);   // or by the start of its title
        Assert.Equal(app.Banner.Id, app.Store.U.Task);

        app.Wait(app.Store.Submit("/cd ..")!);
        Assert.Equal(app.RootNode, app.Store.U.Node);
        app.Wait(app.Store.Submit("/cd Nowhere")!);
        Assert.Equal("err", app.Store.Shell[^1].Who);
        Assert.Contains("Here: Banner", app.Store.Shell[^1].Text);
        Assert.Equal(app.RootNode, app.Store.U.Node);

        // What was typed shows in the stream, as a shell would.
        app.Pump();
        Assert.NotEmpty(app.Texts("› /cd banner"));
        Assert.Equal(["/cd /", "/cd banner", "/ls", "/task 2", "/task add a", "/cd ..", "/cd Nowhere"], app.Store.U.History);
    }

    [AvaloniaFact]
    public void Log_diff_and_why_read_the_tasks_files()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.Submit("/log")!);
        var log = LastOut(app);
        Assert.Contains("css/banner.css", log);
        Assert.Contains("index.html", log);

        var first = log.Contains("1 A css/banner.css") ? "css/banner.css" : "index.html";
        app.Wait(app.Store.Submit("/diff 1")!);
        Assert.Equal(first, app.Store.U.File);
        Assert.Contains(app.Store.Shell, l => l.Who == "diff" && l.Text.Contains("+ "));

        app.Wait(app.Store.Submit("/diff index.html")!);
        Assert.Equal("index.html", app.Store.U.File);
        Assert.Contains(app.Store.Shell, l => l.Who == "diff" && l.Text.Contains("+   <div class=\"banner\">Half price on Fridays</div>"));

        app.Wait(app.Store.Submit("/why")!);
        Assert.Contains("Added a gold banner above the heading", LastOut(app));
    }

    [AvaloniaFact]
    public void Plain_text_goes_to_the_agent_and_its_own_commands_pass_through()
    {
        using var app = new AppHarness();
        app.Store.SelectNode(app.BannerNode);
        app.Wait(app.Store.Submit("Make the banner red")!);
        Assert.Equal("Make the banner red", app.Agent.Prompts[^1].Prompt);
        var asked = app.Agent.Prompts.Count;

        // The agent listed its commands: they go to it as the task's next prompt, and win over spaice's of the same name.
        app.Store.SetAgentCommands("/compact\n/review\nhelp");
        app.Wait(app.Store.Submit("/compact")!);
        Assert.Equal("/compact", app.Agent.Prompts[^1].Prompt);
        app.Wait(app.Store.Submit("/help")!);
        Assert.Equal("/help", app.Agent.Prompts[^1].Prompt);
        Assert.Equal(asked + 2, app.Agent.Prompts.Count);

        // spaice's stays reachable; a name neither has is refused, not sent.
        app.Wait(app.Store.Submit("/spaice:help")!);
        Assert.Contains("/cd", LastOut(app));
        app.Wait(app.Store.Submit("/nope")!);
        Assert.Equal("err", app.Store.Shell[^1].Who);
        Assert.Equal(asked + 2, app.Agent.Prompts.Count);

        // Completion says whose each command is.
        var c = app.Store.Suggest("/c");
        Assert.Contains(c, s => s.Label == "/compact" && s.From == "agent");
        Assert.Contains(c, s => s.Label.StartsWith("/cd") && s.From == "spaice");
        Assert.Contains(app.Store.Suggest("/he"), s => s.Insert == "/spaice:help " && s.From == "spaice");
    }

    [AvaloniaFact]
    public void A_bang_runs_only_the_projects_allowed_commands()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.Submit("!")!);
        Assert.Equal("Allowed here: dotnet build, npm test", LastOut(app));

        app.Wait(app.Store.Submit("!del index.html")!);
        Assert.Contains("isn't one of the project's allowed commands", LastOut(app));
        app.Wait(app.Store.Submit("!dotnet build & del index.html")!);
        Assert.StartsWith("One plain command only", LastOut(app));
        Assert.True(File.Exists(Path.Combine(app.Folder, "index.html")));

        app.Wait(app.Store.Submit("!dotnet build --version")!);
        Assert.Null(app.Store.CommandRunning);
        Assert.Matches(@"\d+\.\d+", app.Store.Shell.Last(l => l.Who == "out").Text);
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
        Assert.Contains(app.Store.Shell, l => l is { Who: "cmd", Text: "/ls" });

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
        app.Window.KeyTextInput("/vi");
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("/view [prompt | blades]") == true);
        app.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.Equal("/view ", box.Text);
        Assert.Equal("/peek ", app.Store.Complete("/pee"));
        Assert.Equal("/pe", app.Store.Complete("/pe"));   // /peek and /period
        Assert.Equal("/cd /main/Banner/", app.Store.Complete("/cd /main/B"));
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
        var offered = app.Store.Suggest("/p");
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
        var asked = app.Store.Shell.Count;
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal(offered[1].Insert, box.Text);
        Assert.Equal(asked, app.Store.Shell.Count);
        Assert.True(box.IsFocused);

        // ↑ from nothing chosen wraps to the last; Tab takes it.
        box.Text = "/vi";
        app.Pump();
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        app.PressKey(Key.Tab, PhysicalKey.Tab);
        Assert.Equal("/view ", box.Text);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown);
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("/view blades", box.Text);

        // Esc hides the list until the text changes; Enter then sends what's typed.
        app.PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("sugg"));
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("/view blades", app.Store.Shell.Last(l => l.Who == "cmd").Text);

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
        Assert.Null(app.Store.U.Task);
        Assert.Equal("/new", app.Store.Shell.Last(l => l.Who == "cmd").Text);
    }

    [AvaloniaFact]
    public void Ctrl_period_switches_to_the_prompt_view_and_back_keeping_the_task_and_the_draft()
    {
        using var app = new AppHarness();
        var task = app.Store.U.Task;
        Box(app).Focus();
        app.Pump();
        app.Window.KeyTextInput("half typed");
        app.Pump();

        app.PressKey(Key.OemPeriod, PhysicalKey.Period, RawInputModifiers.Control);
        Assert.True(app.Store.PromptView);
        // The chat fills the window: one prompt, the blades folded to a rail, the same task and draft.
        Assert.Equal("half typed", Box(app).Text);
        Assert.Equal(task, app.Store.U.Task);
        Assert.Empty(app.All<TreeView>());
        Assert.Equal(5, app.All<Button>().Count(b => b.Classes.Contains("railbtn")));
        app.Screenshot("40-prompt-view");

        // Alt+4 slides Changes out over the stream; Esc folds it.
        app.PressKey(Key.D4, PhysicalKey.Digit4, RawInputModifiers.Alt);
        Assert.Equal(Blade.Changes, app.Store.Peek);
        Assert.Single(app.All<Border>(), b => b.Classes.Contains("peek"));
        Assert.NotEmpty(app.Texts("Changes"));
        app.Screenshot("41-prompt-view-peek");
        Box(app).Focus();
        app.Pump();
        app.PressKey(Key.Escape, PhysicalKey.Escape);
        Assert.Null(app.Store.Peek);
        Assert.DoesNotContain(app.All<Border>(), b => b.Classes.Contains("peek"));

        // /diff answers in the stream and slides out Context, where the diff is drawn.
        app.Wait(app.Store.Submit("/diff index.html")!);
        app.Pump();
        Assert.Equal(Blade.Context, app.Store.Peek);
        app.Screenshot("42-prompt-view-diff");
        app.Wait(app.Store.Submit("/ls")!);
        app.Store.ClosePeek();
        app.Screenshot("43-prompt-view-stream");

        // Back: every blade, the same task and the draft.
        app.PressKey(Key.OemPeriod, PhysicalKey.Period, RawInputModifiers.Control);
        Assert.False(app.Store.PromptView);
        Assert.Null(app.Store.Peek);
        Assert.Equal(task, app.Store.U.Task);
        Assert.NotEmpty(app.All<TreeView>());
        Assert.Equal("half typed", Box(app).Text);

        // The view is kept with the workspace.
        app.Wait(app.Store.Submit("/view prompt")!);
        Assert.Contains("\"view\":\"prompt\"", File.ReadAllText(app.DataFile).Replace(" ", ""));
    }
}

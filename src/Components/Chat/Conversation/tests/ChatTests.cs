using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>
/// The chat's places: everything said or typed belongs to a task, a feature or the project, and the chat shows the place
/// it is in with what is below it. The nearer, the more of it.
/// </summary>
public class ChatTests
{
    static void Run(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    /// <summary>What a chat shows, a line per block: how deep, whose, and its texts.</summary>
    static List<string> Shown(AppHarness app, bool taskOnly = false)
        => app.Store.Conversation.Chat(taskOnly).Blocks.Select(b => $"{(b.Feature is { } f ? f + " " : "")}{b.Depth} {b.Task?.Title ?? "-"}: "
            + string.Join(" | ", b.Entries.Select(e => e.Message?.Text ?? e.Line!.Text + (e.Answer is { } a ? " => " + a.Text.Split('\n')[0] : "")))).ToList();

    /// <summary>The texts in the Chat blade, as drawn.</summary>
    static List<string> Drawn(AppHarness app)
        => app.All<Border>().First(b => b.Classes.Contains("chat")).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();

    /// <summary>Banner/Colours, with a task of two prompts in it; leaves that task open.</summary>
    static WorkTask Colours(AppHarness app)
    {
        app.NewFeature("Colours", app.BannerNode);
        app.Prompt("Make the banner red", () => app.Write("css/banner.css", app.Read("css/banner.css").Replace("gold", "red")), "It is red now.");
        app.Prompt("A darker red", () => app.Write("css/banner.css", app.Read("css/banner.css").Replace("red", "darkred")), "Darker.");
        app.Done(app.Store.Data.U.Task!);
        app.Pump();
        return app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
    }

    [AvaloniaFact]
    public void A_task_shows_all_of_itself_a_feature_its_tasks_in_short_and_main_only_that_they_happened()
    {
        using var app = new AppHarness();
        var colours = Colours(app);
        var own = Assert.Single(app.Store.Conversation.Chat().Blocks);
        Assert.Equal((0, colours), (own.Depth, own.Task));
        Assert.Equal(colours.Messages, own.Entries.Where(e => e.Message is not null).Select(e => e.Message));
        app.Screenshot("60-chat-task");

        // In the feature: each task's prompts, answers and recording, not the agent's steps; the sub-feature's as a line.
        Run(app, "/cd /Banner");
        Assert.Equal([
            "1 Add a banner to the home page: Add a banner to the home page | Added a gold banner above the heading, styled in css/banner.css. | Recorded 3 changes to 2 files in /Banner.",
            "1 Let visitors close the banner: Let visitors close the banner | Added a close button and js/banner.js to remove the banner. | Recorded 3 changes to 2 files in /Banner.",
            "/Banner/Colours 2 Make the banner red: Make the banner red | A darker red",
            "0 -: /cd /Banner",
        ], Shown(app).Select(l => System.Text.RegularExpressions.Regex.Replace(l, "Recorded [0-9]+ change", "Recorded 3 change")));
        var first = app.Store.Conversation.Chat().Blocks[0];
        Assert.Equal(1, first.Steps);
        Assert.Equal(2, app.Store.Conversation.Chat().Blocks[2].Prompts);
        var drawn = Drawn(app);
        Assert.Contains("[✔] Add a banner to the home page", drawn);
        Assert.Contains("Added a gold banner above the heading, styled in css/banner.css.", drawn);
        Assert.DoesNotContain("Edit index.html", drawn);
        Assert.Contains("/Banner/Colours", drawn);
        Assert.Contains(drawn, t => t.StartsWith("2 prompts · 1 file · "));
        Assert.DoesNotContain("It is red now.", drawn);
        app.Screenshot("61-chat-feature");

        // On main, the features' tasks are a line each; a question asked there shows with its answer.
        Run(app, "/cd /");
        app.Prompt("How does the banner close?", () => { }, "With a button.");
        Run(app, "/cd ..");
        Assert.Equal(["/Banner 2 Add a banner to the home page", "2 Let visitors close the banner", "/Banner/Colours 3 Make the banner red", "/main 1 How does the banner close?", "0 -"],
            Shown(app).Select(l => l[..l.IndexOf(':')]));
        Assert.Contains("With a button.", Drawn(app));
        app.Screenshot("62-chat-main");
    }

    [AvaloniaFact]
    public void Work_keeps_its_order_so_going_back_to_a_task_adds_a_block_at_the_end()
    {
        using var app = new AppHarness();
        Run(app, "/task Add a banner");
        Run(app, "/reopen");
        app.Prompt("Make it wider", () => app.Write("css/banner.css", app.Read("css/banner.css") + ".wide { width: 100%; }\n"), "Wider.");
        Run(app, "/cd ..");
        var blocks = app.Store.Conversation.Chat().Blocks.Where(b => b.Task is not null).ToList();
        Assert.Equal([app.Banner, app.Close, app.Banner], blocks.Select(b => b.Task));
        Assert.Equal([false, true, true], blocks.Select(b => b.Newest));
        Assert.Equal(["Make it wider", "Wider."], blocks[^1].Entries.Where(e => e.Message is not null).Select(e => e.Message!.Text));
        Assert.Contains(Drawn(app), t => t.StartsWith("edits not recorded yet · 1 step · "));
    }

    [AvaloniaFact]
    public void A_command_stays_where_it_was_typed_and_one_that_moves_you_shows_where_you_arrive()
    {
        using var app = new AppHarness();
        app.NewFeature("Menu");
        Run(app, "/ls");
        Assert.Contains("› /ls", Drawn(app));

        // Not in another feature, nor in a task; there, only how you came.
        Run(app, "/cd /Banner");
        Assert.DoesNotContain("› /ls", Drawn(app));
        Assert.Contains("› /cd /Banner", Drawn(app));
        Run(app, "/task Let visitors");
        Assert.DoesNotContain("› /cd /Banner", Drawn(app));
        Run(app, "/why");   // no file is picked by a title typed here, or it says why: either way it answers
        var answered = Drawn(app);
        Assert.Contains("› /why", answered);

        // From the feature, a task's command shows with its answer on the same line, and moves don't show at all.
        Run(app, "/cd ..");
        Assert.Equal(app.BannerNode, app.Store.Data.U.Node);
        Assert.Null(app.Store.Data.U.Task);
        Assert.Contains(Drawn(app), t => t.StartsWith("› /why   "));
        Assert.DoesNotContain(Drawn(app), t => t.StartsWith("› /task"));
        // Of several ways in, the last.
        Run(app, "/cd /Menu");
        Run(app, "/cd /Banner");
        Assert.DoesNotContain("› /cd ..", Drawn(app));
        Assert.Single(Drawn(app), "› /cd /Banner");
        Run(app, "/cd /Menu");
        Assert.Contains("› /ls", Drawn(app));

        // /clear takes away what this place shows, and leaves the others.
        Run(app, "/clear");
        Assert.DoesNotContain(Drawn(app), t => t.StartsWith("› "));
        Run(app, "/cd /Banner; /task Let visitors");
        Assert.Contains("› /why", Drawn(app));
    }

    [AvaloniaFact]
    public void An_answer_that_comes_late_goes_where_the_command_was_given()
    {
        using var app = new AppHarness();
        app.Project.Commands = ["dotnet build"];
        var there = app.Store.Places.Place;
        var work = app.Store.PromptLine.Submit("!dotnet build --version")!;
        Assert.NotNull(app.Store.AllowedCommands.CommandRunning);
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Wait(work);
        var line = app.Store.CommandLog.Shell.Last(l => l.Who == "out");
        Assert.Matches(@"\d+\.\d+", line.Text);
        Assert.Equal(there, line.At);
        // The next line is where the user is again.
        Run(app, "/ls");
        Assert.Equal(new Place(app.Project.Id, app.RootNode, null), app.Store.CommandLog.Shell[^1].At);
    }

    [AvaloniaFact]
    public void A_task_is_the_last_step_of_the_path()
    {
        using var app = new AppHarness();
        var colours = Colours(app);
        Run(app, "/task sub Check the contrast");
        var sub = app.Store.Data.D.Tasks.Single(t => t.Title == "Check the contrast");
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(sub.Id);   // picked in the list of the feature above, which stays picked
        Assert.Equal(app.BannerNode, app.Store.Data.U.Node);
        Assert.EndsWith(":/Banner/Colours › Make the banner red › Check the contrast", app.Store.PromptLine.PromptPath);

        // What acts on "this feature" means the one the prompt names, not the one picked in the tree.
        Run(app, "/feature");
        Assert.StartsWith("/Banner/Colours", app.Store.CommandLog.Shell[^1].Text);
        // Two steps leave the tasks, the third the feature: from there Colours is a step down.
        Assert.Contains("../../../Colours/", app.Store.Completion.Suggest("/cd ../../../").Select(s => s.Label));

        Run(app, "/cd ..");
        Assert.Equal(colours.Id, app.Store.Data.U.Task);
        Run(app, "/cd .");
        Assert.Equal(colours.Id, app.Store.Data.U.Task);
        Run(app, "/cd ..");
        Assert.Equal((colours.Node, null), (app.Store.Data.U.Node, app.Store.Data.U.Task));
        Run(app, "/cd ..");
        Assert.Equal(app.BannerNode, app.Store.Data.U.Node);

        // Naming the feature a task is in leaves the task, and more steps go on from it.
        app.Store.Navigation.SelectTask(app.Banner.Id);
        Run(app, "/cd /Banner");
        Assert.Null(app.Store.Data.U.Task);
        app.Store.Navigation.SelectTask(sub.Id);
        Run(app, "/cd ../../..");
        Assert.Equal((app.BannerNode, null), (app.Store.Data.U.Node, app.Store.Data.U.Task));
        app.Store.Navigation.SelectTask(sub.Id);
        Run(app, "/new");
        Assert.Equal((colours.Node, null), (app.Store.Data.U.Node, app.Store.Data.U.Task));
    }

    [AvaloniaFact]
    public void Each_place_keeps_its_own_draft()
    {
        using var app = new AppHarness();
        var box = app.Prompt()!;
        box.Focus();
        app.Pump();
        app.Window.KeyTextInput("Make it blue");
        app.Pump();
        app.Store.Navigation.SelectTask(app.Close.Id);
        app.Pump();
        Assert.Equal("", box.Text ?? "");
        app.Window.KeyTextInput("Use an icon");
        app.Pump();
        app.Store.Navigation.SelectTask(app.Banner.Id);
        app.Pump();
        Assert.Equal("Make it blue", box.Text);
        app.Store.Navigation.SelectTask(app.Close.Id);
        app.Pump();
        Assert.Equal("Use an icon", box.Text);

        // It goes along when the feature is renamed, and is gone once sent.
        app.Wait(app.Store.PromptLine.Submit("/feature rename Offer")!);
        app.Pump();
        Assert.Equal("Use an icon", box.Text);
        box.Text = "/ls";
        app.Pump();
        app.PressKey(Key.Enter, PhysicalKey.Enter);
        Assert.Equal("", box.Text ?? "");
        // What was typed before is offered everywhere.
        app.Store.Navigation.SelectTask(app.Banner.Id);
        app.Store.Navigation.ClearTask();
        app.Pump();
        app.PressKey(Key.Up, PhysicalKey.ArrowUp);
        Assert.Equal("/ls", box.Text);
    }

    [AvaloniaFact]
    public void A_title_goes_to_the_task_and_the_path_in_the_head_goes_back_up()
    {
        using var app = new AppHarness();
        var colours = Colours(app);
        Run(app, "/cd /Banner");
        Button Goto(string text) => app.All<Button>().First(b => b.Classes.Contains("goto") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));

        app.MouseClick(Goto("[✔] Let visitors close the banner"));
        Assert.Equal(app.Close.Id, app.Store.Data.U.Task);
        Assert.Equal("/task Let visitors close the banner", app.Store.CommandLog.Shell[^1].Text);
        Assert.Equal(app.Store.Places.Place, app.Store.CommandLog.Shell[^1].At);

        app.MouseClick(Goto("/Banner"));
        Assert.Equal((app.BannerNode, null), (app.Store.Data.U.Node, app.Store.Data.U.Task));
        app.MouseClick(Goto("/Banner/Colours"));
        Assert.Equal(colours.Node, app.Store.Data.U.Node);
        app.MouseClick(Goto(app.Project.Name));
        Assert.Equal(app.RootNode, app.Store.Data.U.Node);
        Assert.Equal("3 tasks, all done", app.Store.Conversation.PlaceStatus());
    }

    [AvaloniaFact]
    public void The_chat_under_the_tasks_is_the_picked_tasks_only()
    {
        using var app = new AppHarness();
        Assert.Equal(Shown(app), Shown(app, taskOnly: true));
        Run(app, "/cd ..");
        Assert.Equal(["0 -: /cd .."], Shown(app, taskOnly: true));
        Assert.Contains(Shown(app), l => l.StartsWith("1 Add a banner"));

        // A box ticked for a task that isn't open says so in that task.
        app.Store.CommandLog.Echo("/reopen", app.Close);
        Assert.Equal(app.Close.Id, app.Store.CommandLog.Shell[^1].At.Task);
    }

    [AvaloniaFact]
    public void A_long_history_starts_with_its_newest_part_and_more_shows_the_rest()
    {
        using var app = new AppHarness();
        for (var i = 0; i < 70; i++)
            app.Store.Data.D.Tasks.Add(new WorkTask { Id = "x" + i, Node = app.BannerNode, Title = "Old " + i, Done = true, Time = 1_000 + i,
                Messages = [new Message { Who = "you", Text = "Old " + i, Time = 1_000 + i }, new Message { Who = "claude", Text = "Did " + i, Time = 1_000 + i }] });
        app.Store.Navigation.SelectNode(app.BannerNode);
        Run(app, "/clear");
        var view = app.Store.Conversation.Chat();
        Assert.Equal((30, 42), (view.Blocks.Count, view.Earlier));
        Assert.Equal(app.Close, view.Blocks[^1].Task);
        app.Screenshot("63-chat-earlier");

        app.Click(app.ButtonWithText("42 earlier"));
        Assert.Equal((60, 12, view.Stamp), (app.Store.Conversation.Chat().Blocks.Count, app.Store.Conversation.Chat().Earlier, app.Store.Conversation.Chat().Stamp));
        Run(app, "/more");
        Assert.Equal(0, app.Store.Conversation.Chat().Earlier);
        Assert.DoesNotContain(app.Store.CommandLog.Shell, l => l.Text == "/more");
        Run(app, "/more");
        Assert.Equal("There's nothing earlier here.", app.Store.CommandLog.Shell[^1].Text);

        // Elsewhere and back, it starts with the newest again.
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Store.Conversation.ShowEarlier();
        app.Store.Navigation.SelectNode(app.BannerNode);
        Assert.True(app.Store.Conversation.Chat().Earlier > 0);
    }
}

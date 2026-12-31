using spaice.dev.App.Agents;
using spaice.dev.App.Checks;
using spaice.dev.App.Model;
using spaice.dev.App.Shipping;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using static spaice.dev.App.Tests.TogetherTests;

namespace spaice.dev.App.Tests;

/// <summary>An agent finds out which of the features should change that don't pass together, and once the user agrees, they are fixed there and built again.</summary>
public class TogetherFixTests
{
    private const string Blue = """
        {"cause":"The banner lies over the hours while it is gold.","parts":[
          {"feature":"/Banner","name":"Make the banner blue","work":"Set the banner's background to blue in css/banner.css.","uses":[]}]}
        """;

    /// <summary>The shop with Banner and Hours ticked, and built together: they don't pass.</summary>
    private static AppHarness Failing()
    {
        var app = Shop();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Picks.ToggleCheck(Hours(app));
        Says(app, "/build");
        Assert.Equal(CheckState.Failed, State(app));
        return app;
    }

    private static TogetherFix Fix(AppHarness app) => app.Store.App.Get<TogetherFix>();

    private static List<WorkTask> Fixes(AppHarness app) => app.Store.Data.D.Tasks.Where(t => t.Mends is not null).ToList();

    private static List<AgentRequest> Asked(AppHarness app) => app.Agent.Requests.Where(r => r.Schema == TogetherFix.Schema).ToList();

    /// <summary>Waits for the tasks begun, and for what is built again.</summary>
    private static void Settle(AppHarness app)
    {
        app.Wait(app.Store.Activity.GoingOn);
        app.WaitForAgent();
        app.Wait(app.Store.FeatureChecks.Checking);
        app.Wait(app.Store.Activity.GoingOn);
        app.Wait(app.Store.RepositoryNotes.Keeping);
        app.Pump();
    }

    private static bool Offers(AppHarness app, string button) => app.All<Button>().Any(b => b.IsEffectivelyVisible && Labels(b).Contains(button));

    private static IEnumerable<string?> Labels(Button b) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(b).OfType<TextBlock>().Select(t => t.Text);

    [AvaloniaFact]
    public void An_agent_finds_where_to_fix_it_and_they_are_built_again_once_that_is_done()
    {
        using var app = Failing();
        app.Agent.Fix = Blue;
        var tasks = app.Store.Data.D.Tasks.Count;
        app.Pump();
        app.Click(app.ButtonWithText("Ask Claude Code to fix it"));
        app.WaitForAgent();
        app.Pump();

        // It only read, in the folder that has them together, and knew what was built and how that failed.
        var asked = Assert.Single(Asked(app));
        Assert.Equal((AgentMode.ReadOnly, Together(app).FolderOf(app.Project)), (asked.Mode, asked.Folder));
        Assert.Contains($"“{Command}” ended with code 4", asked.Prompt);
        Assert.Contains("the banner hides the hours", asked.Prompt);
        Assert.Contains("- /Banner: ", asked.Prompt);
        Assert.Contains("css/banner.css", asked.Prompt);
        Assert.Contains("Done there, newest first: Add the opening hours", asked.Prompt);

        // What it found is shown, and nothing is made before the user agrees.
        Assert.Equal(tasks, app.Store.Data.D.Tasks.Count);
        Assert.True(Shows(app, "The banner lies over the hours while it is gold.") && Shows(app, "Set the banner's background to blue"));
        Assert.False(Offers(app, "Ask Claude Code to fix it"));
        app.Screenshot("89-together-fix");

        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: blue;\n}\n"); return "It is blue now."; };
        app.Click(app.ButtonWithText("Go ahead"));
        Settle(app);
        var fix = Assert.Single(Fixes(app));
        Assert.Equal((app.BannerNode, "Make the banner blue", false), (fix.Node, fix.Title, fix.Done));   // the user looks at it first
        Assert.Equal(fix.Id, app.Store.Data.U.Task);
        var sent = app.Agent.Prompts[^1];
        Assert.StartsWith("Set the banner's background to blue in css/banner.css.", sent.Prompt);
        Assert.Contains("Why it doesn't: The banner lies over the hours", sent.Prompt);
        Assert.Contains("the banner hides the hours", sent.Prompt);
        // It may read them together. The chat, which others may get to read, doesn't name that folder.
        Assert.Contains(Together(app).FolderOf(app.Project), sent.Others);
        Assert.Contains(Together(app).FolderOf(app.Project), sent.System);
        Assert.DoesNotContain(fix.Messages, m => m.Text.Contains(Together(app).FolderOf(app.Project)));
        Assert.True(Shows(app, "“Make the banner blue” in /Banner is to fix it. Mark it as done, and they are built together again."));

        app.Done(fix.Id);
        Settle(app);
        Assert.Equal(CheckState.Passed, State(app));
        Assert.Contains(fix.Messages, m => m.Who == "note" && m.Text == $"Built /Banner and /Hours together again: {Command} passes.");
        Assert.Equal(["Banner", "Hours"], app.Project.Together!.Ticked);
        Assert.Equal("The ticked features didn't fail together as they are now, so there is nothing to fix. /build builds them.", Says(app, "/build fix"));
    }

    [AvaloniaFact]
    public void The_user_picks_another_feature_or_drops_it()
    {
        using var app = Failing();
        app.Agent.Fix = Blue;
        Assert.Contains("There is no fix to answer", Says(app, "/build go"));
        Assert.Contains("There is no fix to answer", Says(app, "/build move 1 Hours"));
        Assert.Equal("There is no fix to drop.", Says(app, "/build cancel"));
        var said = Says(app, "/build fix");
        Assert.Contains("1. /Banner: Set the banner's background to blue", said);
        Assert.Contains("/build go starts it", said);
        Says(app, "/build fix");
        Assert.Single(Asked(app));   // what waits for an answer is said again, not looked for again

        Assert.Contains("/build move <1–1> <feature>", Says(app, "/build move 2 Hours"));
        Assert.Contains("/Nowhere isn't one of the features that were built together: /Banner, /Hours.", Says(app, "/build move 1 /Nowhere"));
        app.Pump();
        var box = app.All<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Fix it in, for /Banner");
        box.SelectedIndex = 1;
        app.Pump();
        Assert.Equal("Hours", app.Project.Together!.Fix.Single().Feature);

        // Saved, as it is: it can be answered after the app was closed.
        using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(app.DataFile)))
            Assert.Equal("Hours", saved.RootElement.GetProperty("projects")[0].GetProperty("together").GetProperty("fix")[0].GetProperty("feature").GetString());

        Assert.Equal("Dropped: nothing was changed.", Says(app, "/build cancel"));
        Assert.Empty(Fixes(app));
        app.Pump();
        Assert.True(Offers(app, "Ask Claude Code to fix it"));

        Says(app, "/build fix");
        app.Pump();
        Says(app, "/build move 1 hours");
        app.Pump();
        Assert.Equal(1, app.All<ComboBox>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Fix it in, for /Hours").SelectedIndex);
        Says(app, "/build go");
        Settle(app);
        Assert.Equal(Hours(app), Assert.Single(Fixes(app)).Node);
    }

    [AvaloniaFact]
    public void A_fix_in_two_features_is_built_when_both_are_done_and_says_what_would_be_tied_together()
    {
        using var app = Failing();
        app.Agent.Fix = """
            {"cause":"Both are at the top.","parts":[
              {"feature":"/Hours","name":"Move the hours down","work":"Put the hours below the banner.","uses":["/Banner"]},
              {"feature":"/Banner","name":"Make the banner lower","work":"Give the banner a height.","uses":["/Banner","/Elsewhere"]}]}
            """;
        Assert.Contains("/Hours would use /Banner from then on: they are always released together.", Says(app, "/build fix"));
        app.Pump();
        Assert.True(Shows(app, "/Hours would use /Banner from then on"));
        app.Agent.Work = _ => { app.Write(app.Agent.At!.Length > 0 && File.Exists(Path.Combine(app.Agent.At, "hours.html")) ? "hours.html" : "css/banner.css", "/* gold still */\n"); return "Done."; };
        Says(app, "/build go");
        Settle(app);
        Assert.Equal(["Hours", "Banner"], Fixes(app).Select(t => t.Feature));
        Assert.Contains("Banner", app.Store.Solutions.Sol(app.Project.Id)!.UsesOf()["Hours"]);
        Assert.Contains("- /Banner: Give the banner a height.", app.Agent.Prompts.Single(r => r.Prompt.StartsWith("Put the hours")).Prompt);

        var (first, second) = (Fixes(app)[0], Fixes(app)[1]);
        var before = app.Project.Together!.Id;
        app.Done(first.Id);
        Settle(app);
        Assert.Equal(before, app.Project.Together!.Id);   // the other is still open
        app.Done(second.Id);
        Settle(app);
        Assert.NotEqual(before, app.Project.Together!.Id);
        Assert.Equal(CheckState.Failed, State(app));
        Assert.Contains(first.Messages, m => m.Who == "error" && m.Text.EndsWith("the banner hides the hours"));

        // It is told, and can be looked into again.
        Assert.Equal($"“{Command}” doesn't pass with /Banner and /Hours together.", app.Store.Notices.Problem!.Text);
        Assert.Equal("Ask Claude Code to fix it", app.Store.Notices.Problem.ActionLabel);
        app.Store.Notices.SolveProblem();
        app.WaitForAgent();
        Assert.Equal(2, Asked(app).Count);
    }

    [AvaloniaFact]
    public void One_part_rejected_leaves_the_other_to_be_built()
    {
        using var app = Failing();
        app.Agent.Fix = Blue.Replace("}]}", "},{\"feature\":\"Hours\",\"name\":\"Move the hours\",\"work\":\"Move them.\"}]}");
        app.Agent.Work = r => { if (r.Prompt.StartsWith("Set")) app.Write("css/banner.css", ".banner {\n  background: blue;\n}\n"); return "Done."; };
        Says(app, "/build fix");
        Says(app, "/build go");
        Settle(app);
        var (banner, hours) = (Fixes(app)[0], Fixes(app)[1]);
        app.Done(banner.Id);
        Settle(app);
        Assert.NotEqual(CheckState.Passed, State(app));
        app.Wait(app.Store.Rejecting.Reject(hours.Id));
        Settle(app);
        Assert.Equal(CheckState.Passed, State(app));
        Assert.Contains(banner.Messages, m => m.Text.StartsWith("Built /Banner and /Hours together again"));
        Assert.DoesNotContain(hours.Messages, m => m.Text.StartsWith("Built "));
    }

    [AvaloniaFact]
    public void What_is_not_for_an_agent_to_fix_makes_no_task()
    {
        using var app = Failing();
        // The cause isn't in the code: the user is told what to do.
        Assert.Contains("A program is missing: install it.\nThat isn't for an agent to fix in the code.", Says(app, "/build fix"));
        app.Pump();
        Assert.True(Shows(app, "Not in the code") && !Offers(app, "Go ahead"));
        Assert.Contains("There is no fix to answer", Says(app, "/build go"));
        Says(app, "/build cancel");

        // An answer that says nothing, or names something else.
        app.Agent.Fix = "I couldn't decide.";
        Assert.Contains("couldn't say which of the features should change", Says(app, "/build fix"));
        app.Agent.Fix = """{"cause":"It is main.","parts":[{"feature":"main","work":"Change it."}]}""";
        Assert.Contains("couldn't say which of the features should change", Says(app, "/build fix"));
        app.Agent.Error = "It isn't signed in.";
        Assert.Contains("Claude Code couldn't find out why: It isn't signed in.", Says(app, "/build fix"));
        app.Agent.Error = null;

        // Stopped while it looks.
        app.Agent.Fix = Blue;
        app.Agent.Hold = new TaskCompletionSource();
        var looking = app.Store.PromptLine.Submit("/build fix");
        app.Pump();
        Assert.True(Shows(app, "Claude Code is looking for why they don't pass together…") && Offers(app, "Stop"));
        Assert.Contains("/build stop stops it.", Says(app, "/build"));
        Says(app, "/build stop");
        app.Wait(looking);
        app.Agent.Hold = null;
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "Stopped: nothing was changed.");
        Assert.Null(app.Project.Together!.Cause);
        Assert.Empty(Fixes(app));

        // A command that can't be run says nothing of the code.
        app.Project.Together.Code = null;
        app.Store.Data.Commit();
        app.Pump();
        Assert.False(Offers(app, "Ask Claude Code to fix it"));
        Assert.Contains("That isn't for an agent to fix", Says(app, "/build fix"));
    }

    [Fact]
    public void An_answer_is_read_strictly()
    {
        string[] features = ["Banner", "Site/Hours"];
        var (cause, parts) = TogetherFix.Parse("""
            Here it is: {"cause":" Both are gold. ","parts":[
              {"feature":"/Banner","work":"One.","uses":["/Banner","/Site/Hours"]},{"feature":"Banner","work":"Two."},
              {"feature":"/Site/Hours","work":""},{"feature":"/Other","work":"Three."}]}
            """, features)!.Value;
        Assert.Equal("Both are gold.", cause);
        var part = Assert.Single(parts);
        Assert.Equal(("Banner", "One.\nTwo."), (part.Feature, part.Work));
        Assert.Equal(["Site/Hours"], part.Uses);
        Assert.Null(TogetherFix.Parse("""{"parts":[]}""", features));
        Assert.Null(TogetherFix.Parse(null, features));
    }
}

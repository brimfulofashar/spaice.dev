using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using AIWorkspace.App.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>A feature's role (who works in it, and what they should know), and edits to files that belong to another feature.</summary>
public sealed class RoleTests
{
    private static string Said(AppHarness app) => app.Store.Conversation.Chat().Blocks[^1].Entries[^1].Line!.Text;

    private static void Type(AppHarness app, string command)
    {
        app.Wait(app.Store.PromptLine.Submit(command)!);
        app.Pump();
    }

    [AvaloniaFact]
    public void A_role_is_set_with_commands_and_used_by_new_tasks_there_and_below()
    {
        using var app = new AppHarness();
        app.NewFeature("Sale", app.BannerNode);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        Type(app, "/project effort low");
        Type(app, "/feature agent codex");
        Assert.StartsWith("/Banner: Codex, model: its default, effort: its default. New tasks there use it", Said(app));
        Type(app, "/feature model gpt-6.2-sol");
        Type(app, "/feature note Prices are kept in pence.");
        Type(app, "/feature note The banner shows on every page.");
        Type(app, "/feature purpose What is shown above the page.");
        Type(app, "/feature note prices are kept in pence.");
        Assert.Equal("That is noted already.", Said(app));
        Type(app, "/feature note");
        Assert.Equal("Notes for work in /Banner:\n  1. Prices are kept in pence.\n  2. The banner shows on every page.", Said(app));
        Type(app, "/feature");
        Assert.Contains("What is shown above the page.\nCodex, model: gpt-6.2-sol, effort: its default\n2 notes (/feature note)", Said(app));
        Assert.Equal("Codex", app.Store.Workers.CurrentAgent.Name);

        // The one below goes by it, except in what it says itself; elsewhere nothing changed.
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Banner/Sale"));
        Type(app, "/feature effort high");
        Assert.Equal("/Banner/Sale: Codex, model: gpt-6.2-sol, effort: high (as in /Banner)", Said(app));
        app.Agent.Requests.Clear();
        app.Prompt("Add a sale", () => app.Write("css/sale.css", "a {}\n"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Equal("codex", task.Agent);
        Assert.All(app.Agent.Requests, r => Assert.Equal(("gpt-6.2-sol", "high"), (r.Model, r.Effort)));   // the plan's too
        var brief = app.Agent.Prompts[0].System!;
        Assert.Contains("- (/Banner) The banner shows on every page.", brief);
        Assert.True(brief.IndexOf("shows on every page", StringComparison.Ordinal) < brief.IndexOf("kept in pence", StringComparison.Ordinal));
        app.NewFeature("Footer");
        Assert.Equal("Claude Code", app.Store.Workers.CurrentAgent.Name);

        // Wrong ones are refused, notes go away again, and a role that says nothing isn't kept.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        Type(app, "/feature agent hal");
        Assert.StartsWith("There's no agent “hal”.", Said(app));
        Type(app, "/feature effort extreme");
        Assert.StartsWith("Codex takes these efforts:", Said(app));
        Type(app, "/feature note not 1");
        Type(app, "/feature note not the banner shows on every page.");
        Assert.StartsWith("There are no notes for /Banner", Said(app));
        Type(app, "/feature note not 1");
        Assert.StartsWith("There's no such note", Said(app));
        Type(app, "/feature model default");
        Type(app, "/feature agent default");
        Assert.DoesNotContain("Banner", app.Project.Roles.Keys);
        Type(app, "/cd /");
        Type(app, "/feature agent codex");
        Assert.Contains("holds the releases", Said(app));
    }

    [AvaloniaFact]
    public void A_role_follows_its_feature_and_goes_with_it()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        Type(app, "/feature note Keep it gold.");
        Type(app, "/feature rename Ribbon");
        Assert.Equal(["Keep it gold."], app.Project.Roles["Ribbon"].Notes);
        using (var saved = System.Text.Json.JsonDocument.Parse(File.ReadAllText(app.DataFile)))
            Assert.Equal("Keep it gold.", saved.RootElement.GetProperty("projects")[0].GetProperty("roles").GetProperty("Ribbon").GetProperty("notes")[0].GetString());
        Type(app, "/feature delete; /yes");
        Assert.Empty(app.Project.Roles);
    }

    [AvaloniaFact]
    public void The_dialog_shows_the_role_and_keeps_what_is_changed()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        Type(app, "/feature note Keep it gold.");
        app.Pump();
        app.Click(app.Named("Role"));
        ComboBox Box(string name) => app.All<ComboBox>().Single(b => AutomationProperties.GetName(b) == name);
        TextBox Text(string name) => app.All<TextBox>().Single(b => AutomationProperties.GetName(b) == name);
        Assert.Equal("As usual (Claude Code)", Box("Coding agent").SelectedItem!.ToString());
        Assert.Equal("Keep it gold.", Text("Notes").Text);
        Box("Model").SelectedIndex = 2;
        app.Pump();
        Text("What it is for").Text = "What is shown above the page.";
        Text("Notes").Text = "Keep it gold.\nIt shows on every page.\n";
        app.Pump();
        app.Screenshot("92-role");
        app.Click(app.ButtonWithText("Save"));
        Assert.Null(app.Store.RoleDialogs.FeatureRoleForm);
        var role = app.Project.Roles["Banner"];
        Assert.Equal((null, "opus"), (role.Agent, role.Setups["claude"].Model));
        Assert.Equal(["Keep it gold.", "It shows on every page."], role.Notes);
        Assert.Equal("What is shown above the page.", app.Project.Purposes["Banner"]);
        var typed = app.Store.Conversation.Chat().Blocks.SelectMany(b => b.Entries).Select(e => e.Line).Where(l => l?.Who == "cmd").Select(l => l!.Text).ToList();
        Assert.Equal(["/feature role", "/feature model opus", "/feature purpose What is shown above the page.", "/feature note It shows on every page."], typed.TakeLast(4));

        // Closed without saving, nothing changes.
        app.Click(app.Named("Role"));
        Text("Notes").Text = "";
        app.Pump();
        app.Click(app.ButtonWithText("Cancel"));
        Assert.Equal(2, app.Project.Roles["Banner"].Notes.Count);
    }

    [AvaloniaFact]
    public void What_the_agent_found_is_noted_when_its_work_is_recorded()
    {
        Assert.Null(Descriptions.ParseNote("""{"files":[]}"""));
        Assert.Null(Descriptions.ParseNote("""{"files":[],"note":null}"""));
        Assert.Null(Descriptions.ParseNote("nothing"));
        Assert.Equal("Mind the gap.", Descriptions.ParseNote("""Here: {"files":[],"note":" Mind the gap. "}"""));

        using var app = new AppHarness();
        var fake = app.Agent;
        app.Store.AgentTurns.Runner = _ => new Noting(fake);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make it red", () => app.Write("css/banner.css", ".banner { background: red; }\n"));
        var t = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        app.Done(t.Id);
        Assert.Equal(["The colour is also in the logo."], app.Project.Roles["Banner"].Notes);
        Assert.Contains(t.Messages, m => m.Who == "note" && m.Text.StartsWith("Noted for later work in /Banner: The colour is also in the logo.", StringComparison.Ordinal));
        app.Store.Navigation.ClearTask();
        app.Prompt("Make it blue", () => app.Write("css/banner.css", ".banner { background: blue; }\n"));
        Assert.Contains("Notes from earlier work, for whoever works here:\n- The colour is also in the logo.", fake.Prompts[^1].System!.ReplaceLineEndings("\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("Noted already: - The colour is also in the logo.", fake.Describes[^1].Prompt);
        Assert.Single(app.Project.Roles["Banner"].Notes);   // said again, it is kept once
    }

    /// <summary>An agent that has something to say whenever it describes files.</summary>
    private sealed class Noting(FakeAgent fake) : IAgent
    {
        public async Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
        {
            var result = await fake.RunAsync(request, onEvent, cancel);
            return request.Schema == Descriptions.AboutSchema ? result with { Reply = result.Reply!.TrimEnd('}') + (result.Reply!.EndsWith("]}", StringComparison.Ordinal) ? "" : "}") + ""","note":"The colour is also in the logo."}""" } : result;
        }
    }

    // ---------- edits that belong elsewhere ----------

    private static (AppHarness App, WorkTask Task) WithStray()
    {
        var app = new AppHarness();
        app.NewFeature("Scripts");
        app.Store.FeatureMap.Assign(app.Project.Id, "js/", "Scripts");
        app.Wait(app.Store.FeatureMap.LinksRead);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Log more", () =>
        {
            app.Write("js/app.js", "function start() {\n  console.log('ready to go');\n}\n\nstart();\n");
            app.Write("css/banner.css", ".banner { background: red; }\n");
        }, "It logs more.");
        return (app, app.Store.TaskBook.Task(app.Store.Data.U.Task)!);
    }

    [AvaloniaFact]
    public void Edits_in_another_features_files_are_asked_about_and_can_be_moved_there()
    {
        var (app, t) = WithStray();
        using var _ = app;
        app.Done(t.Id);
        Assert.False(t.Done);
        Assert.Equal([("js/app.js", "Scripts")], app.Store.StrayEdits.StraysOf(t));
        Assert.Contains("“Log more” changed files that mainly belong to another feature: js/app.js (/Scripts).", app.Store.Notices.Problem!.Text);
        Assert.Equal("Move to /Scripts", app.Store.Notices.Problem.ActionLabel);
        app.Pump();
        app.Screenshot("93-strays");
        app.Click(app.All<Button>().Last(b => b.Classes.Contains("primary") && ToolTip.GetTip(b)?.ToString()?.Contains("/done move") == true));
        app.WaitForRecording();   // the move
        app.WaitForRecording();
        app.Wait(app.Store.Activity.GoingOn);
        app.Wait(app.Store.RepositoryNotes.Keeping);
        app.Pump();
        Assert.True(t.Done);
        Assert.Null(app.Store.Notices.Problem);
        var moved = app.Store.Data.D.Tasks.Single(x => x.AskedBy == t.Id);
        Assert.Equal(("Scripts", true, "Log more", "It logs more."), (moved.Feature, moved.Done, moved.Title, moved.Recordings.Single().Reply));
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.Equal(["js/app.js"], s.OwnFiles("Scripts").Keys);
        Assert.DoesNotContain("js/app.js", s.OwnFiles("Banner").Keys);
        Assert.Contains("ready to go", s.TextAt(s.SetOf("Scripts"), "js/app.js"));
        Assert.DoesNotContain("ready to go", s.TextAt(s.SetOf("Banner"), "js/app.js"));
        Assert.Contains("red", s.TextAt(s.SetOf("Banner"), "css/banner.css"));
        Assert.Contains("Scripts", s.UsesOf()["Banner"]);
    }

    [AvaloniaFact]
    public void Edits_in_another_features_files_can_stay_and_arent_asked_about_again()
    {
        var (app, t) = WithStray();
        using var _ = app;
        app.Done(t.Id);
        Assert.False(t.Done);
        Type(app, "/done here");
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.True(t.Done);
        Assert.Contains("js/app.js", app.Store.Solutions.Sol(app.Project.Id)!.OwnFiles("Banner").Keys);
        app.Store.Navigation.ClearTask();
        app.Prompt("Log less", () => app.Write("js/app.js", "start();\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.True(app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Done);
    }

    [AvaloniaFact]
    public void An_edit_to_a_file_that_has_changed_there_stays_where_it_is()
    {
        var (app, t) = WithStray();
        using var _ = app;
        app.Store.Navigation.SelectNode(Tree.NodeId(app.Project.Id, "Scripts"));
        app.Store.Navigation.ClearTask();
        app.Prompt("Start later", () => app.Write("js/app.js", "setTimeout(start, 100);\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Wait(app.Store.Reopening.ToggleDone(t.Id, "move"));
        Assert.False(t.Done);
        Assert.StartsWith("js/app.js is another file in /Scripts by now", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain(app.Store.Data.D.Tasks, x => x.AskedBy == t.Id);
        Assert.Contains("ready to go", File.ReadAllText(Path.Combine(app.FolderOf(t), "js/app.js")));
        app.Wait(app.Store.Reopening.ToggleDone(t.Id, "here"));
        Assert.True(t.Done);
    }
}

using spaice.dev.App.Model;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.Projects;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Making, opening and describing projects.</summary>
public class ProjectTests
{
    [AvaloniaFact]
    public void A_new_project_starts_from_scratch_in_a_new_folder_named_after_it()
    {
        using var app = new AppHarness(seed: false);
        var place = Path.GetDirectoryName(app.Folder)!;
        var folder = Path.Combine(place, "Bakery");

        app.Click(app.ButtonWithText("New"));
        Assert.Equal("new", app.Store.ProjectForms.PForm?.Mode);
        app.Pump();
        Assert.NotEmpty(app.Texts("New project"));
        TextBox Box(string placeholder) => app.All<TextBox>().Single(t => t.PlaceholderText == placeholder);
        Box("MyApp").Text = "Bakery";
        Box("D:\\Projects").Text = place;
        app.Pump();
        Assert.NotEmpty(app.Texts($"Makes the folder {folder}"));
        app.Screenshot("24-new-project");
        Button Primary() => app.All<Border>().Single(b => b.Classes.Contains("dialog")).GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("primary"));

        // A name that can't be a folder's is refused before anything is made.
        Box("MyApp").Text = "Bak:ery";
        app.Pump();
        app.Click(Primary());
        Assert.Contains("can't be a folder's name", app.Store.Notices.Problem?.Text);
        Assert.False(Directory.Exists(Path.Combine(place, "Bak")));
        Assert.All(["CON", "nul.txt", "COM1", "dot.", "a/b", "q?"], n => Assert.False(ProjectForms.IsFolderName(n), n));
        Assert.All(["Bakery", "my-app_2", "Shop.Web", "Console"], n => Assert.True(ProjectForms.IsFolderName(n), n));
        Assert.Equal("details", app.Store.ProjectForms.PForm?.Step);

        // Next makes the empty folder (Claude Code plans in it); Back takes it away again while it's empty.
        Box("MyApp").Text = "Bakery";
        app.Pump();
        app.Click(Primary());
        Assert.Equal("describe", app.Store.ProjectForms.PForm?.Step);
        Assert.True(Directory.Exists(folder));
        Assert.False(Directory.Exists(Path.Combine(folder, ".git")));
        app.Pump();
        Assert.NotEmpty(app.Texts($"Bakery starts in {folder}, with a git repository that ChangeGraph records its features in. Each feature branches off the project as it starts; main holds its releases. Agents build it the way spaice is built: each feature in a folder of its own that depends on the others as little as it can, kept simple (KISS, DRY, SOLID, YAGNI). Its settings can change that."));
        app.Click(app.ButtonWithText("Back"));
        Assert.False(Directory.Exists(folder));

        // Next, describe, Claude Code proposes features, create: the project is there with its repository and features.
        app.Click(Primary());
        app.Store.ProjectForms.PForm!.Description = "An online bakery.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        Assert.Equal("review", app.Store.ProjectForms.PForm?.Step);
        Assert.Equal(folder, app.Agent.Requests.Last().Folder);   // it planned in the new folder
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: true));
        var p = Assert.Single(app.Store.Data.D.Projects);
        Assert.Equal(("Bakery", folder, Ways.LikeSpaice), (p.Name, p.Folder, Ways.Of(p)));   // a new project isn't asked about
        Assert.True(Directory.Exists(Path.Combine(folder, ".git", "cg")));
        Assert.Contains("main", app.Store.Solutions.Sol(p.Id)!.Features().Select(x => x.Name));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);

        // Its name and place are where the next new project goes; that folder has files now, so the same name is refused.
        app.Click(app.ButtonWithText("New"));
        Assert.Equal(place, app.Store.ProjectForms.PForm!.Location);
        app.Store.ProjectForms.PForm.Name = "Bakery";
        app.Store.ProjectForms.SaveProjectForm();
        Assert.Contains("already in the workspace", app.Store.Notices.Problem?.Text);
        app.Store.ProjectForms.CancelProjectForm();
        Assert.True(Directory.Exists(folder));   // cancelling never takes away a folder it didn't make
    }

    [AvaloniaFact]
    public void Starts_empty_and_opening_a_folder_in_the_dialog_creates_its_repository_with_main()
    {
        using var app = new AppHarness(seed: false);
        Assert.Empty(app.Store.Data.D.Projects);
        Assert.NotEmpty(app.Texts("No solutions yet. Start a new one, open a folder on this computer, or clone one from GitHub."));
        app.Screenshot("00-empty");

        app.Click(app.ButtonWithText("Open"));
        Assert.Equal("open", app.Store.ProjectForms.PForm?.Mode);
        app.Pump();
        // The form is a dialog over the window, not part of the Projects panel.
        var dialog = Assert.Single(app.All<Border>(), b => b.Classes.Contains("dialog"));
        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Open a solution folder");
        Assert.True(dialog.Bounds.Width >= 500, $"the dialog is {dialog.Bounds.Width} wide");
        app.Screenshot("00-dialog");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Click(dialog.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("primary")));   // the dialog's Open

        // What becomes of the code there is the user's to say: nothing is picked for them.
        Assert.Equal(("way", null), (app.Store.ProjectForms.PForm?.Step, app.Store.ProjectForms.PForm?.Way));
        app.Pump();
        Assert.NotEmpty(app.Texts("How do you want to work on site?"));
        Assert.False(app.ButtonWithText("Next").IsEnabled);
        app.Screenshot("00-way");
        app.Click(app.Named("Feature branches for new work"));
        app.Pump();
        app.Click(app.ButtonWithText("Next"));

        // No repository yet: describe the project, or create it without features. Nothing is created until then.
        Assert.Equal("describe", app.Store.ProjectForms.PForm?.Step);
        Assert.False(Directory.Exists(Path.Combine(app.Folder, ".git")));
        app.Pump();
        Assert.NotEmpty(app.Texts("Describe the project"));
        app.Click(app.ButtonWithText("Create without features"));
        app.WaitIdle();

        Assert.Null(app.Store.ProjectForms.PForm);
        Assert.True(Directory.Exists(Path.Combine(app.Folder, ".git", "cg")));
        var p = app.Store.Data.D.Projects.Single();
        Assert.Equal(("site", "new"), (p.Name, p.Way));
        Assert.Equal(p.Id, app.Store.Data.U.Project);
        // main, which holds the releases, is the root of the tree.
        Assert.Equal(["main"], app.Store.Solutions.Sol(p.Id)!.Features().Select(f => f.Name));
        Assert.Equal(Tree.NodeId(p.Id, "main"), app.Store.Data.U.Node);
        Assert.Null(app.Store.Tree.Node(app.Store.Data.U.Node)!.Parent);
        Assert.Equal("main", app.Store.Solutions.Sol(p.Id)!.Head);
        app.Screenshot("00-opened");
    }

    [AvaloniaFact]
    public void Describing_a_new_project_has_Claude_Code_propose_features_to_review_before_they_are_made()
    {
        using var app = new AppHarness(seed: false);
        app.Agent.Plan = """
            Here they are: {"features":[
              {"path":"Catalog","purpose":"Lists the breads and cakes."},
              {"path":"Checkout/Payment","purpose":"Takes card payments."},
              {"path":"Checkout","purpose":"Turns a basket into an order."},
              {"path":"Admin","purpose":"Lets staff manage the menu."},
              {"path":"Order history","purpose":"Not a valid name."}]}
            """;
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        app.Store.ProjectForms.PForm!.Description = "An online bakery: customers order breads and cakes and pay by card.";
        app.Pump();
        app.Screenshot("14-describe");
        app.Click(app.ButtonWithText("Suggest features"));
        app.Wait(Task.Run(() => { while (app.Store.Activity.PlansFeatures) Thread.Sleep(5); }));
        app.Pump();

        // Claude Code read the folder, changing nothing, and answered to the plan's schema.
        var request = app.Agent.Requests.Single();
        Assert.Equal((AgentMode.ReadOnly, FeaturePlans.PlanSchema, app.Folder), (request.Mode, request.Schema, request.Folder));
        Assert.Contains("An online bakery", request.Prompt);
        Assert.False(Directory.Exists(Path.Combine(app.Folder, ".git")));

        // Its proposal, cleaned up: tree order, no "" prefix, the name with a space dropped.
        var f = app.Store.ProjectForms.PForm!;
        Assert.Equal("review", f.Step);
        Assert.Equal(["Catalog", "Checkout", "Checkout/Payment", "Admin"], f.Plan.Select(x => x.Path));
        Assert.NotEmpty(app.Texts("Takes card payments."));
        app.Screenshot("15-review");

        app.Store.Mapping.KeepPlanned("Checkout", false);   // drops what is under it too
        Assert.False(f.Plan.Single(x => x.Path == "Checkout/Payment").Keep);
        app.Store.Mapping.KeepPlanned("Checkout/Payment", true);   // keeps the feature above it too
        Assert.True(f.Plan.Single(x => x.Path == "Checkout").Keep);
        app.Store.Mapping.KeepPlanned("Admin", false);
        app.Pump();
        app.Click(app.ButtonWithText("Create with 3 features"));
        app.WaitIdle();

        var p = app.Store.Data.D.Projects.Single();
        var s = app.Store.Solutions.Sol(p.Id)!;
        Assert.Equal(["Catalog", "Checkout", "Checkout/Payment", "main"], s.Features().Select(x => x.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Takes card payments.", p.Purposes["Checkout/Payment"]);
        Assert.StartsWith("An online bakery", p.Purposes["main"]);
        Assert.True(app.Store.Notices.Problem is { Good: true });
        Assert.Equal((app.Theme("WsAdd"), app.Theme("WsAddInk")), app.MessageColours());   // good news is green, not red
        app.Screenshot("23-good-message");
        app.Store.Notices.Fail("Something went wrong.");
        Assert.Equal((app.Theme("WsDel"), app.Theme("WsDelInk")), app.MessageColours());   // and a problem stays red
        app.Store.Notices.SolveProblem();

        // Each feature's purpose shows on it and goes into Claude Code's brief.
        var payment = Tree.NodeId(p.Id, "Checkout/Payment");
        Assert.Equal("Takes card payments.", app.Store.Tree.PurposeOf(app.Store.Tree.Node(payment)!));
        app.Store.Navigation.SelectNode(payment);
        app.Prompt("Add a card form", () => app.Write("pay.html", "<form></form>\n"));
        var brief = app.Agent.Prompts[^1].System!;
        Assert.Contains("- /Checkout: Turns a basket into an order.", brief);
        Assert.Contains("- /Checkout/Payment: Takes card payments.", brief);
        Assert.Contains("- /main: An online bakery", brief);
    }

    [AvaloniaFact]
    public void A_proposal_Claude_Code_couldnt_give_can_be_asked_for_again()
    {
        using var app = new AppHarness(seed: false);
        app.Agent.Plan = "I can't help with that.";
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        app.Store.ProjectForms.PForm!.Description = "A shop.";
        app.Wait(app.Store.Mapping.PlanFeatures());

        Assert.Equal("describe", app.Store.ProjectForms.PForm!.Step);
        Assert.Equal("Try again", app.Store.Notices.Problem?.ActionLabel);
        app.Pump();
        Assert.NotEmpty(app.All<Border>().Where(b => b.Classes.Contains("dialog")).SelectMany(b => b.GetVisualDescendants().OfType<TextBlock>())
            .Where(t => t.Text?.StartsWith("Claude Code couldn't plan the features") == true));
        Assert.Null(FeaturePlans.ParsePlan("no JSON"));
    }

    [AvaloniaFact]
    public void Renaming_the_project_leaves_main_as_it_is_and_main_cant_be_renamed_or_deleted()
    {
        using var app = new AppHarness();
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Store.ProjectForms.PForm!.Name = "Bakery shop!";
        app.Store.ProjectForms.SaveProjectForm();

        Assert.Equal("Bakery shop!", app.Project.Name);
        Assert.True(app.Store.Solutions.Sol(app.Project.Id)!.HasFeature("Banner"));
        app.Store.Navigation.SelectNode(app.RootNode);
        app.Pump();

        Assert.NotEmpty(app.Texts("Sub-feature"));
        Assert.Empty(app.Texts("Rename"));   // the root is main: no Rename or Delete for it
        Assert.Empty(app.Texts("Delete"));
    }
}

using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Frame;
using AIWorkspace.App.Projects;
using AIWorkspace.App.Shipping;
using AIWorkspace.App.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using MarkView.Avalonia;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Projects, features and tasks with ChangeGraph and (a stand-in for) Claude Code.</summary>
public class WorkspaceWindowTests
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
        Assert.NotEmpty(app.Texts($"Bakery starts in {folder}, with a git repository that ChangeGraph records its features in. Each feature branches off the project as it starts; main holds its releases."));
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
        Assert.Equal(("Bakery", folder), (p.Name, p.Folder));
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
        Assert.Equal("site", p.Name);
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
    public void Feature_names_follow_ChangeGraphs_rule_as_they_are_typed()
    {
        using var app = new AppHarness();
        Assert.Null(Tree.FeatureNameProblem("Banner-2_v1.0"));
        Assert.NotNull(Tree.FeatureNameProblem("Two words"));
        Assert.NotNull(Tree.FeatureNameProblem("a/b"));
        Assert.NotNull(Tree.FeatureNameProblem(".."));

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.InlineNames.BeginEdit(new InlineEdit('n', true, Parent: app.BannerNode));
        app.Pump();
        app.Window.KeyTextInput("Close button");
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Classes.Contains("warn") && t.Text == "No spaces: use letters, digits, - _ or .");
        app.Screenshot("16-feature-name");

        // Enter keeps a name that can't be used in the box, to be fixed.
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);
        Assert.NotNull(app.Store.Navigation.Edit);

        app.Store.InlineNames.CommitEdit("Close-button");
        Assert.True(app.Store.Solutions.Sol(app.Project.Id)!.HasFeature("Banner/Close-button"));
        Assert.Equal(Tree.NodeId(app.Project.Id, "Banner/Close-button"), app.Store.Data.U.Node);
    }

    [AvaloniaFact]
    public void A_feature_is_made_under_the_picked_one_whichever_feature_the_folder_holds()
    {
        using var app = new AppHarness();
        Assert.Equal("Banner", app.Store.Solutions.Sol(app.Project.Id)!.Head);

        app.NewFeature("Checkout", app.RootNode);

        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.True(s.HasFeature("Checkout"));
        Assert.False(s.HasFeature("Banner/Checkout"));
        Assert.Equal(["main"], app.Store.Tree.TopNodes(app.Project.Id).Select(n => n.Feature));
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

    [AvaloniaFact]
    public void Ticking_a_feature_ticks_those_under_it_and_a_feature_with_some_ticked_is_half_ticked()
    {
        using var app = new AppHarness();
        app.NewFeature("Close", app.BannerNode);
        var close = Tree.NodeId(app.Project.Id, "Banner/Close");

        app.Store.Picks.ToggleCheck(app.BannerNode);
        Assert.Equal([app.BannerNode, close], app.Store.Data.U.Checked.Order());
        var (picked, uses) = app.Store.Picks.Selection(app.Project.Id);
        Assert.Equal(["Banner", "Banner/Close"], picked);
        Assert.Empty(uses);   // Banner starts at the original code: it brings nothing along
        var used = uses.Select(f => Tree.NodeId(app.Project.Id, f)).ToHashSet();
        Assert.Equal(Tick.Full, app.Store.Picks.TickOf(app.BannerNode, used));
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.RootNode, used));   // main itself isn't ticked

        app.Store.Picks.ToggleCheck(close);   // untick the sub-feature: Banner is only half ticked
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.BannerNode, used));
        Assert.Equal(Tick.None, app.Store.Picks.TickOf(close, used));
        app.Store.Picks.ToggleCheck(app.BannerNode);   // not fully ticked: ticks it all again
        Assert.Equal(Tick.Full, app.Store.Picks.TickOf(app.BannerNode, used));
        app.Store.Picks.ToggleCheck(app.BannerNode);   // fully ticked: unticks it all
        Assert.Empty(app.Store.Data.U.Checked);

        app.Pump();
        var picked0 = app.Store.Data.U.Node;
        app.Click(app.All<Button>().First(b => b.Classes.Contains("tick")));   // the root's box, clicked
        Assert.Equal(picked0, app.Store.Data.U.Node);   // ticking doesn't pick the feature
        Assert.All(app.Store.Tree.Subtree(app.RootNode), id => Assert.Equal(Tick.Full, app.Store.Picks.TickOf(id, new HashSet<string>())));
        app.Pump();
        Assert.Equal(3, app.All<Button>().Count(b => b.Classes.Contains("tick") && b.Classes.Contains("on")));
        Assert.NotEmpty(app.Texts("Release…"));
        app.Screenshot("12-ticked");
    }

    [AvaloniaFact]
    public void The_features_the_ticked_ones_use_are_half_ticked_and_published_with_them()
    {
        using var app = new AppHarness(height: 1200, remote: true);
        var checkout = UsingBanner(app);

        app.Store.Picks.ToggleCheck(checkout);
        var (picked, uses) = app.Store.Picks.Selection(app.Project.Id);
        Assert.Equal(["Checkout"], picked);
        Assert.Equal(["Banner"], uses);   // the feature it is linked to
        var used = uses.Select(f => Tree.NodeId(app.Project.Id, f)).ToHashSet();
        Assert.Equal(Tick.Part, app.Store.Picks.TickOf(app.BannerNode, used));
        app.Pump();
        Assert.NotEmpty(app.Texts("1 ticked · 1 more they build on (half ticked): /Banner"));
        app.Screenshot("13-uses");

        app.Click(app.ButtonWithText("Publish"));
        Assert.Contains("• /Banner  →  Banner   (the ticked ones build on it)", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        Assert.Equal("Publishing 2 features…", app.Store.Notices.Busy);   // in the top bar, with how much is sent once it goes
        app.WaitIdle();

        var branches = AppHarness.Git(app.Remote!, "branch", "--list");
        Assert.All(new[] { "main", "Banner", "Checkout" }, b => Assert.Contains(b, branches));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "Checkout:css/checkout.css"));
        Assert.Contains("refs/cg/data", AppHarness.Git(app.Remote!, "for-each-ref"));   // what ChangeGraph knows goes along
        // main is the original code, and every feature starts there.
        var r0 = AppHarness.Git(app.Remote!, "rev-parse", "r0^{commit}").Trim();
        Assert.Equal(r0, AppHarness.Git(app.Remote!, "rev-parse", "main").Trim());
        Assert.All(new[] { "Banner", "Checkout" }, b => Assert.Equal(r0, AppHarness.Git(app.Remote!, "merge-base", "main", b).Trim()));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);

        // Each branch holds only its feature's own work: Checkout's css, not Banner's edit to index.html, which is on
        // Banner's branch.
        Assert.DoesNotContain("banner", AppHarness.Git(app.Remote!, "show", "Checkout:index.html"));
        Assert.Contains("class=\"banner\"", AppHarness.Git(app.Remote!, "show", "Banner:index.html"));
        Assert.Equal("", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "Checkout", "css/banner.css"));
        Assert.StartsWith("Make checkout blue", AppHarness.Git(app.Remote!, "log", "-1", "--format=%s", "Checkout"));
        Assert.All(app.Store.Data.D.Tasks, t => Assert.False(app.Store.Publishing.NotPushed(t)));
    }

    [AvaloniaFact]
    public void Releasing_the_ticked_features_makes_a_named_release_and_publishes_it_tagged()
    {
        using var app = new AppHarness(remote: true);
        var checkout = UsingBanner(app);
        app.Store.Picks.ToggleCheck(checkout);
        app.Store.Releases.BeginRelease();
        Assert.Equal("There is already a release “r0”.", app.Store.Releases.ReleaseNameProblem("r0"));
        Assert.NotNull(app.Store.Releases.ReleaseNameProblem("v 1"));

        app.Wait(app.Store.Releases.Release("v1.0"));

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        var release = app.Store.Solutions.Sol(app.Project.Id)!.Releases().Single(r => r.Name == "v1.0");
        Assert.Equal(["Banner", "Checkout"], release.Features.Keys.Order());
        Assert.Contains("v1.0", AppHarness.Git(app.Remote!, "tag", "--list"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));
        // main is that release, here and there.
        Assert.Equal(release.Commit, AppHarness.Git(app.Folder, "rev-parse", "main").Trim());
        Assert.Equal(release.Commit, AppHarness.Git(app.Remote!, "rev-parse", "main").Trim());
        Assert.Contains("class=\"banner\"", AppHarness.Git(app.Remote!, "show", "main:index.html"));
        Assert.Null(app.Store.Releases.RForm);
    }

    [AvaloniaFact]
    public void A_release_holds_only_the_ticked_features_so_one_that_shipped_before_is_left_out_by_not_ticking_it()
    {
        using var app = new AppHarness(remote: true);
        var checkout = UsingBanner(app);
        app.Store.Picks.ToggleCheck(checkout);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));

        // Checkout (and the Banner it uses) turn out buggy: release another feature without them.
        app.NewFeature("Hours", app.RootNode);
        var hours = Tree.NodeId(app.Project.Id, "Hours");
        app.Store.Navigation.SelectNode(hours);
        app.Prompt("Add the opening hours", () => app.Write("hours.html", "<p>Open 8 till 6</p>\n"));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Releases.ClearChecks();
        app.Store.Picks.ToggleCheck(hours);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        var release = s.Releases().Single(r => r.Name == "v1.1");
        Assert.Equal(["Hours"], release.Features.Keys.Order());
        var here = AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "v1.1");
        Assert.Contains("hours.html", here);
        Assert.DoesNotContain("banner", here);
        Assert.DoesNotContain("checkout", here);
        // Hours was made after v1.0, and still starts at the original code rather than at that release.
        Assert.Equal(AppHarness.Git(app.Folder, "rev-parse", "r0^{commit}").Trim(), AppHarness.Git(app.Folder, "rev-parse", "Hours^").Trim());
        Assert.Contains("nothing else from earlier releases", app.Store.Notices.Problem!.Text, StringComparison.OrdinalIgnoreCase);

        // On GitHub, main is the new release exactly: the banner's files are gone from it.
        var files = AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main");
        Assert.Contains("hours.html", files);
        Assert.DoesNotContain("banner", files);
        Assert.DoesNotContain("banner", AppHarness.Git(app.Remote!, "show", "main:index.html"));
        Assert.Contains("navy", AppHarness.Git(app.Remote!, "show", "v1.0:css/checkout.css"));   // the old release is still there
        Assert.Equal("v1.0", AppHarness.Git(app.Remote!, "describe", "--tags", "--abbrev=0", "main^2").Trim());   // and main only went forward
    }

    [AvaloniaFact]
    public void A_commit_made_on_main_outside_spaice_is_named_and_replaced_only_once_you_say_so()
    {
        using var app = new AppHarness(remote: true);
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));

        // Someone commits straight to main, outside spaice.
        var clone = Path.Combine(Path.GetDirectoryName(app.Folder)!, "someone");
        AppHarness.Git(Path.GetDirectoryName(app.Folder)!, "clone", "--quiet", "--branch", "main", app.Remote!, clone);
        File.WriteAllText(Path.Combine(clone, "notes.txt"), "a note\n");
        AppHarness.Git(clone, "add", "notes.txt");
        AppHarness.Git(clone, "-c", "user.name=Someone", "-c", "user.email=someone@example.invalid", "commit", "--quiet", "-m", "Add a note");
        AppHarness.Git(clone, "push", "--quiet", "origin", "main");
        Assert.Contains("notes.txt", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));

        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));
        Assert.NotNull(app.Store.Notices.Confirm);
        Assert.Contains("Add a note", app.Store.Notices.Confirm!.Text);
        Assert.Equal("Publish anyway", app.Store.Notices.Confirm.Verb);
        app.Store.Notices.Answer(false);
        Assert.Contains("not published", app.Store.Notices.Problem!.Text);
        Assert.DoesNotContain("v1.1", AppHarness.Git(app.Remote!, "tag", "--list"));

        app.Store.Notices.Problem.Action!();   // Try again: still there, so it asks again
        app.WaitIdle();
        Assert.Contains("Add a note", app.Store.Notices.Confirm!.Text);
        app.Store.Notices.Answer(true);
        app.WaitIdle();

        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("replaced the commits made there outside spaice", app.Store.Notices.Problem!.Text);
        Assert.Contains("v1.1", AppHarness.Git(app.Remote!, "tag", "--list"));
        Assert.DoesNotContain("notes.txt", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));
        Assert.DoesNotContain("Add a note", AppHarness.Git(app.Remote!, "log", "--format=%s", "main"));   // main holds releases only
    }

    [AvaloniaFact]
    public void An_image_is_released_byte_for_byte_and_left_out_with_its_feature()
    {
        using var app = new AppHarness(remote: true);
        app.NewFeature("Logo", app.RootNode);
        var logo = Tree.NodeId(app.Project.Id, "Logo");
        app.Store.Navigation.SelectNode(logo);
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0x0D, 0x49, 0x48, 0x44, 0x52 };
        app.Prompt("Add the logo", () =>
        {
            var folder = app.FolderOf(app.Store.TaskBook.Task(app.Store.Data.U.Task)!);
            Directory.CreateDirectory(Path.Combine(folder, "img"));
            File.WriteAllBytes(Path.Combine(folder, "img", "logo.png"), png);
            app.Write("index.html", app.Read("index.html").Replace("<h1>Welcome</h1>", "<img src=\"img/logo.png\"><h1>Welcome</h1>"));
        });

        // Its size stands in for line counts, and for the diff.
        app.Pump();
        Assert.NotEmpty(app.Texts("binary, 16 B"));
        app.Store.Navigation.SelectFile("img/logo.png");
        app.Pump();
        Assert.NotEmpty(app.Texts("A binary file (binary, 16 B): its contents can't be shown as lines."));
        app.Screenshot("31-binary");

        app.Done(app.Store.Data.U.Task!);
        app.Store.Picks.ToggleCheck(logo);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.0"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.Contains("img/logo.png", AppHarness.Git(app.Folder, "ls-tree", "-r", "--name-only", "v1.0"));
        var local = AppHarness.Git(app.Folder, "hash-object", Path.Combine(app.Folder, "img", "logo.png")).Trim();
        Assert.Equal(local, AppHarness.Git(app.Remote!, "rev-parse", "v1.0:img/logo.png").Trim());

        // A release without Logo leaves the image out, on GitHub too.
        app.Store.Releases.ClearChecks();
        app.Store.Picks.ToggleCheck(app.BannerNode);
        app.Store.Releases.BeginRelease();
        app.Wait(app.Store.Releases.Release("v1.1"));
        Assert.True(app.Store.Notices.Problem is { Good: true }, app.Store.Notices.Problem?.Text);
        Assert.DoesNotContain("img/logo.png", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "main"));
        Assert.Contains("img/logo.png", AppHarness.Git(app.Remote!, "ls-tree", "-r", "--name-only", "v1.0"));
    }

    [AvaloniaFact]
    public void A_feature_no_longer_uses_one_it_is_unlinked_from()
    {
        using var app = new AppHarness();
        var checkout = UsingBanner(app);
        app.Store.Picks.ToggleCheck(checkout);
        Assert.Contains("Banner", app.Store.Picks.Selection(app.Project.Id).Uses);

        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Change(r => { r.FeatureUndepend("/Banner", "/Checkout"); });
        Assert.DoesNotContain("Banner", app.Store.Picks.Selection(app.Project.Id).Uses);
    }

    [AvaloniaFact]
    public void Reading_the_solution_does_not_wait_for_a_change_in_progress_such_as_a_publish()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Touch();
        using var started = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var slow = System.Threading.Tasks.Task.Run(() => s.Change(_ => { started.Set(); finish.Wait(TimeSpan.FromSeconds(30)); }));
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var features = s.Features();
        var head = s.Head;
        watch.Stop();
        finish.Set();
        slow.Wait();

        Assert.Contains(features, f => f.Name == "Banner");
        Assert.NotEmpty(head);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"reading waited {watch.Elapsed}");
    }

    /// <summary>Adds /Checkout, linked to /Banner as a task's plan does, with some css of its own.</summary>
    private static string UsingBanner(AppHarness app)
    {
        app.NewFeature("Checkout", app.RootNode);
        var checkout = Tree.NodeId(app.Project.Id, "Checkout");
        app.Store.Solutions.Sol(app.Project.Id)!.Link("Checkout", ["Banner"]);
        app.Store.Navigation.SelectNode(checkout);
        app.Prompt("Make checkout blue", () => app.Write("css/checkout.css", ".checkout { background: navy; }\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Single(app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Recordings);
        return checkout;
    }

    [AvaloniaFact]
    public void A_prompt_runs_Claude_Code_in_the_tasks_folder_and_the_task_lists_the_files_it_changed()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        var box = app.Prompt()!;
        box.Text = "Make the banner blue";
        app.Agent.Work = _ => { app.Write("css/banner.css", ".banner {\n  background: navy;\n  padding: 8px;\n}\n"); return "It is blue now."; };
        app.Pump();
        app.Click(app.ButtonWithText("Send"));
        app.WaitForAgent();

        var request = app.Agent.Prompts[^1];
        Assert.Equal(app.FolderOf(app.Store.TaskBook.Task(app.Store.Data.U.Task)!), request.Folder);
        Assert.NotEqual(app.Folder, request.Folder);
        Assert.Contains("a copy for this task alone", request.System);
        Assert.Equal("Make the banner blue", request.Prompt);
        Assert.Null(request.Session);
        Assert.Equal(["dotnet build", "npm test"], request.Commands);
        Assert.Equal(AgentMode.Edit, request.Mode);
        // The brief: the work already recorded in the feature, what its files are for, and to keep replies short.
        Assert.Contains("“Add a banner to the home page”", request.System);
        Assert.Contains("“Let visitors close the banner”", request.System);
        Assert.Contains("- css/banner.css: What css/banner.css is for.", request.System);
        Assert.Contains("Keep replies short", request.System);
        Assert.Contains("--append-system-prompt", ClaudeCodeAgent.Arguments(request));

        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Equal("Make the banner blue", task.Title);
        Assert.Equal(app.BannerNode, task.Node);
        Assert.Equal("session-3", task.Session);
        Assert.Equal(["you", "tool", "claude"], task.Messages.Select(m => m.Who));
        Assert.True(app.Store.TaskBook.HasEdits(task));
        Assert.Contains("gold", app.Read("css/banner.css"));   // the solution folder has what is recorded
        Assert.Equal("", box.Text);

        // The file it changed is listed, not recorded yet, and its History starts with the edit.
        var row = Assert.Single(app.Store.TaskChanges.Changes()!.Rows);
        Assert.Equal(("css/banner.css", "M", true), (row.Path, row.Act, row.Pending));
        Assert.Equal("css/banner.css", app.Store.Data.U.File);
        var history = app.Store.TaskChanges.History()!;
        Assert.Equal(TaskChanges.Pending, history.Sel.Id);
        var (before, after) = app.Store.TaskChanges.TextsOf(history.Sel);
        Assert.Contains("gold", before);
        Assert.Contains("navy", after);
        Assert.NotEmpty(app.Texts("It is blue now."));
        app.Screenshot("02-after-prompt");

        // The next prompt continues the same Claude Code session.
        app.Prompt("And bold", () => app.Write("css/banner.css", ".banner {\n  background: navy;\n  font-weight: bold;\n}\n"));
        Assert.Equal("session-3", app.Agent.Prompts[^1].Session);
    }

    [AvaloniaFact]
    public void Completing_a_task_records_its_edits_in_its_feature_with_its_title()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;

        var rec = Assert.Single(app.Banner.Recordings);
        var changes = s.Group(rec.Group);
        Assert.NotEmpty(changes);
        Assert.All(changes, c => Assert.Equal("Add a banner to the home page", c.Intent));
        Assert.All(changes, c => Assert.Equal("Banner", c.Origin));
        Assert.Equal("Added a gold banner above the heading, styled in css/banner.css.", rec.Reply);
        Assert.False(s.IsDirty);
        Assert.Null(app.Project.Editing);

        // The task's files: one created, one edited; the recorded text is what Claude Code wrote.
        var rows = app.Store.TaskChanges.Changes()!.Rows;
        Assert.Equal([("css/banner.css", "A"), ("index.html", "M")], rows.Select(r => (r.Path, r.Act)));
        Assert.All(rows, r => Assert.False(r.Pending));
        var (before, after) = app.Store.TaskChanges.TaskTexts(app.Banner, "index.html");
        Assert.Equal(AppHarness.IndexHtml, before);
        Assert.Contains("Half price on Fridays</div>", after);
        Assert.DoesNotContain("<button>", after);
        Assert.Contains(app.Banner.Messages, m => m.Who == "note" && m.Text.StartsWith("No GitHub repository is set"));

        // Then Claude Code, reading only in a copy of the task's session, described the files it created.
        var describe = app.Agent.Describes.First();
        Assert.Equal(("session-1", true), (describe.Session, describe.Fork));
        Assert.Equal(Descriptions.AboutSchema, describe.Schema);
        Assert.Contains("- `css/banner.css` (created): no description yet", describe.Prompt);
        Assert.Equal(new Dictionary<string, string> { ["css/banner.css"] = "What css/banner.css is for.", ["index.html"] = "What index.html is for." }, rec.About);
    }

    [AvaloniaFact]
    public void History_shows_what_changed_for_which_task_and_feature_and_opens_the_other_task()
    {
        using var app = new AppHarness(height: 1500);
        var history = app.Store.TaskChanges.History()!;

        // One entry per recording that changed index.html, newest first: each task's, then the original file.
        Assert.Equal([app.Close.Recordings[0].Group, app.Banner.Recordings[0].Group], history.Shown.Take(2).Select(v => v.Id));
        Assert.Equal(["Let visitors close the banner", "Add a banner to the home page", "The original file"], history.Shown.Select(v => v.Title));
        Assert.Equal(app.Banner.Recordings[0].Group, history.Sel.Id);   // the picked task's
        Assert.Equal("Banner", history.Shown[0].Feature);
        Assert.Contains("/Banner", app.Store.TaskChanges.DetailOf(history.Shown[0]));

        // Each is compared with the file as the recording before it left it.
        var (before, after) = app.Store.TaskChanges.TextsOf(history.Shown[0]);
        Assert.Contains("Half price on Fridays</div>", before);
        Assert.Contains("<button>×</button>", after);
        Assert.Equal(app.Store.TaskChanges.TextsOf(history.Shown[1]).After, before);

        // Why it changed, then what the file is for.
        var viewers = app.All<MarkdownViewer>().ToList();
        Assert.Equal(2, viewers.Count);
        Assert.Contains("Added a gold banner", viewers[0].Markdown);
        Assert.Contains("**In this file**", viewers[0].Markdown);
        Assert.Equal("What index.html is for.", viewers[1].Markdown);
        app.Screenshot("01-start");

        // History is a row of versions above the diff; "Open task" shows for a version another task made.
        Assert.DoesNotContain(app.All<Button>(), b => b.Classes.Contains("ghost") && b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "Open task"));
        var versions = app.All<Button>().Where(b => b.Classes.Contains("ver")).ToList();
        Assert.Equal(3, versions.Count);
        Assert.True(versions[1].Classes.Contains("on"));
        app.Click(versions[0]);
        Assert.Equal(app.Close.Recordings[0].Group, app.Store.TaskChanges.History()!.Sel.Id);
        app.Click(app.ButtonWithText("Open task"));
        Assert.Equal(app.Close.Id, app.Store.Data.U.Task);
        Assert.Equal("index.html", app.Store.Data.U.File);
        app.Screenshot("05-open-task");
    }

    [AvaloniaFact]
    public void About_this_file_follows_the_recordings_and_changes_only_when_the_file_does_something_new()
    {
        using var app = new AppHarness(height: 1500);

        // The close task changed index.html without changing what it is for: it keeps the banner task's description.
        Assert.False(app.Close.Recordings[0].About.ContainsKey("index.html"));
        Assert.Equal("What js/banner.js is for.", app.Close.Recordings[0].About["js/banner.js"]);
        var closePrompt = app.Agent.Describes.Last().Prompt;
        Assert.Contains("- `index.html` (changed): current description: What index.html is for.", closePrompt);
        var history = app.Store.TaskChanges.History()!;
        Assert.Equal("What index.html is for.", app.Store.TaskChanges.AboutOf(history.Shown[0]));
        Assert.Null(app.Store.TaskChanges.AboutOf(history.Shown[^1]));   // the original file: no task had described it yet
        Assert.DoesNotContain(app.All<Button>(), b => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.StartsWith("Describe") == true));

        // A task that changes what the file does gets a new description, from its version on.
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Agent.Describe = (path, had) => path == "index.html" ? "The home page, with a sign-up form." : had ? null : "New.";
        app.Prompt("Add a sign-up form", () => app.Write("index.html", app.Read("index.html").Replace("<footer>", "<form>Sign up</form>\n  <footer>")));
        app.Done(app.Store.Data.U.Task!);
        app.Store.Navigation.SelectFile("index.html");
        history = app.Store.TaskChanges.History()!;
        Assert.Equal("The home page, with a sign-up form.", app.Store.TaskChanges.AboutOf(history.Sel));
        Assert.Equal("What index.html is for.", app.Store.TaskChanges.AboutOf(history.Shown[1]));
        app.Pump();
        Assert.Contains(app.All<MarkdownViewer>(), v => v.Markdown == "The home page, with a sign-up form.");
    }

    [AvaloniaFact]
    public void A_task_and_its_sub_task_take_turns_and_a_refused_prompt_stays_in_the_box()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Make the banner blue", () => { });
        var blue = app.Store.Data.U.Task!;
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: blue));
        app.Store.InlineNames.CommitEdit("Add a footer");
        var sub = app.Store.Data.U.Task!;
        app.Store.Navigation.SelectTask(blue);
        app.Prompt("Darker", () => app.Write("css/banner.css", ".banner { background: black; }\n"));

        app.Store.Navigation.SelectTask(sub);
        var asked = app.Agent.Prompts.Count;
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));

        Assert.Equal(asked, app.Agent.Prompts.Count);
        Assert.StartsWith("“Make the banner blue”, which this is a sub-task of, has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // Sent from the chat, the refused prompt stays in the box.
        app.Pump();
        var box = app.Prompt()!;
        box.Text = "Add a footer";
        app.Pump();
        app.Click(app.ButtonWithText("Send"));
        Assert.Equal("Add a footer", box.Text);
        Assert.Equal(asked, app.Agent.Prompts.Count);
        app.Screenshot("17-one-task-at-a-time");

        // Another task may prompt beside it.
        app.Store.Notices.DismissProblem();
        app.Store.Navigation.ClearTask();
        app.Prompt("Add a footer", () => app.Write("footer.html", "<footer></footer>\n"));
        Assert.Equal(asked + 1, app.Agent.Prompts.Count);
    }

    [AvaloniaFact]
    public void A_recorded_task_moves_the_folder_to_its_feature_unless_the_folder_has_edits()
    {
        using var app = new AppHarness();
        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        app.NewFeature("Heading", app.RootNode);
        app.Prompt("Fix the typo in the heading", () => app.Write("index.html", AppHarness.IndexHtml.Replace("Welcome", "Welcome!")));

        Assert.Equal("Banner", s.Head);
        app.Done(app.Store.Data.U.Task!);
        Assert.Equal("Heading", s.Head);
        Assert.DoesNotContain("banner", app.Read("index.html"));   // a feature beside Banner doesn't have the banner

        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Write("notes.txt", "edited by hand\n");
        app.Store.Navigation.ClearTask();
        app.Prompt("Anything", () => app.Write("any.txt", "thing\n"));
        app.Done(app.Store.Data.U.Task!);
        Assert.Contains("any.txt", s.FilesOf("Banner"));
        Assert.Equal("Heading", s.Head);
        Assert.Equal("edited by hand\n", app.Read("notes.txt"));
    }

    [AvaloniaFact]
    public void A_task_cannot_be_done_while_a_sub_task_is_open()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Animate the banner", () => { });
        var parent = app.Store.Data.U.Task!;
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: parent));
        app.Store.InlineNames.CommitEdit("Respect reduced motion");
        var sub = app.Store.Data.U.Task!;
        app.Store.Navigation.SelectTask(parent);
        app.Prompt("Make it slide", () => app.Write("css/banner.css", ".banner { animation: slide 1s; }\n"));

        app.Done(parent);
        Assert.False(app.Store.TaskBook.Task(parent)!.Done);
        Assert.StartsWith("1 sub-task is not done yet: “Respect reduced motion”", app.Store.Notices.Problem?.Text);

        // The parent's edits are the parent's: the sub-task waits until they are recorded.
        app.Store.Notices.DismissProblem();
        app.Store.Navigation.SelectTask(sub);
        app.Prompt("Turn it off for reduced motion", () => app.Write("css/motion.css", "@media (prefers-reduced-motion) { .banner { animation: none; } }\n"));
        Assert.StartsWith("“Animate the banner”, which this is a sub-task of, has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // Done with nothing of its own, the sub-task lets the parent finish and record.
        app.Done(sub);
        app.Done(parent);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        Assert.Single(app.Store.TaskBook.Task(parent)!.Recordings);
        Assert.Empty(app.Store.TaskBook.Task(sub)!.Recordings);
    }

    [AvaloniaFact]
    public void A_sub_task_cannot_be_added_while_the_task_has_edits_not_recorded()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        // Nor while the agent works on it: its edits are on their way.
        string? meanwhile = null;
        app.Prompt("Animate the banner", () =>
        {
            app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: app.Store.Data.U.Task!));
            meanwhile = app.Store.Notices.Problem?.Text;
            app.Write("css/banner.css", ".banner { animation: slide 1s; }\n");
        });
        var parent = app.Store.Data.U.Task!;
        Assert.Equal("Claude Code is working on “Animate the banner”. Wait for it to finish, then mark the task as done before adding a sub-task.", meanwhile);
        app.Store.Notices.DismissProblem();

        // By the button: it says why, and no name is asked for.
        app.Pump();
        app.Click(app.ButtonWithText("Sub-task"));
        app.Pump();
        Assert.Null(app.Store.Navigation.Edit);
        Assert.Equal("“Animate the banner” has edits not recorded yet. Mark it as done to record them, or discard them, before adding a sub-task.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();

        // By the command.
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        Assert.Empty(app.Store.TaskBook.TaskKids(parent));
        Assert.StartsWith("“Animate the banner” has edits not recorded yet.", app.Store.Notices.Problem?.Text);

        // The bar's button records the edits. The task can then have sub-tasks, and they can take prompts.
        Assert.Equal("Mark it as done", app.Store.Notices.Problem?.ActionLabel);
        app.Store.Notices.SolveProblem();
        app.WaitForRecording();
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        Assert.Single(app.Store.TaskBook.Task(parent)!.Recordings);
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        Assert.Null(app.Store.Notices.Problem);
        var sub = app.Store.TaskBook.TaskKids(parent).Single();
        app.Prompt("Turn it off for reduced motion", () => app.Write("css/motion.css", "@media (prefers-reduced-motion) { .banner { animation: none; } }\n"));
        Assert.Null(app.Store.Notices.Problem);

        // The same holds for a sub-task's own sub-tasks.
        app.Store.InlineNames.BeginEdit(new InlineEdit('t', true, Parent: sub.Id));
        Assert.StartsWith("“Respect reduced motion” has edits not recorded yet.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();
        app.Done(sub.Id);
        Assert.Single(sub.Recordings);
    }

    [AvaloniaFact]
    public void A_sub_task_cannot_be_reopened_while_the_task_has_edits_not_recorded()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Prompt("Animate the banner", () => { });
        var parent = app.Store.Data.U.Task!;
        app.Wait(app.Store.PromptLine.Submit("/task sub Respect reduced motion")!);
        var sub = app.Store.Data.U.Task!;
        app.Done(sub);
        app.Store.Navigation.SelectTask(parent);
        app.Prompt("Make it slide", () => app.Write("css/banner.css", ".banner { animation: slide 1s; }\n"));

        app.Done(sub);   // reopen
        Assert.True(app.Store.TaskBook.Task(sub)!.Done);
        Assert.Equal("“Animate the banner” has edits not recorded yet. Mark it as done to record them, or discard them, before reopening its sub-task.", app.Store.Notices.Problem?.Text);
        app.Store.Notices.DismissProblem();

        app.Done(parent);
        Assert.True(app.Store.TaskBook.Task(parent)!.Done);
        app.Done(sub);   // now it reopens, and with it the task above it
        Assert.False(app.Store.TaskBook.Task(sub)!.Done);
        Assert.False(app.Store.TaskBook.Task(parent)!.Done);
    }

    [AvaloniaFact]
    public void Reopening_a_task_and_completing_it_again_adds_a_second_recording()
    {
        using var app = new AppHarness();
        var task = app.Banner;
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.SelectTask(task.Id);

        app.Done(task.Id);   // reopen
        Assert.False(task.Done);
        app.Prompt("Make it gold on black", () => app.Write("css/banner.css", ".banner {\n  background: black;\n  color: gold;\n}\n"));
        Assert.Equal("session-1", app.Agent.Prompts[^1].Session);   // it carries on where it left off
        app.Done(task.Id);

        Assert.True(task.Done);
        Assert.Equal(2, task.Recordings.Count);
        Assert.NotEqual(task.Recordings[0].Group, task.Recordings[1].Group);
        var (before, after) = app.Store.TaskChanges.TaskTexts(task, "css/banner.css");
        Assert.Null(before);
        Assert.Contains("black", after);
        Assert.Equal("A", app.Store.TaskChanges.Changes()!.Rows.Single(r => r.Path == "css/banner.css").Act);
    }

    [AvaloniaFact]
    public void Done_only_records_and_Push_sends_the_task_to_GitHub()
    {
        using var app = new AppHarness(remote: true);
        var remote = app.Remote!;

        // Both seeded tasks are done: recorded, but nothing pushed or published.
        Assert.Equal("", AppHarness.Git(remote, "branch", "--list").Trim());
        Assert.True(app.Store.Publishing.NotPushed(app.Banner));
        Assert.Contains(app.Banner.Messages, m => m.Text.EndsWith("Push the task to send it to GitHub."));
        app.Pump();
        Assert.Equal(2, NotPushedMarks(app));

        app.Click(app.ButtonWithText("Push"));
        app.WaitIdle();

        var branches = AppHarness.Git(remote, "branch", "--list");
        Assert.Contains("Banner", branches);
        Assert.Contains("refs/cg/data", AppHarness.Git(remote, "for-each-ref"));
        Assert.Equal("r0", AppHarness.Git(remote, "tag", "--list").Trim());   // nothing released
        Assert.False(app.Store.Publishing.NotPushed(app.Banner));
        Assert.False(app.Store.Publishing.NotPushed(app.Close));   // pushed with it: they are in the same feature
        Assert.Contains(app.Banner.Messages, m => m.Text.StartsWith("Pushed to " + remote));
        Assert.Equal(0, NotPushedMarks(app));
    }

    private static int NotPushedMarks(AppHarness app) => app.All<TextBlock>().Count(t => t.Text?.Contains("not pushed") == true);

    [AvaloniaFact]
    public void Tree_view_shows_the_solution_with_changed_files()
    {
        using var app = new AppHarness();

        app.Store.Blades.SetFilesView("tree");
        app.Pump();

        Assert.NotEmpty(app.Texts("banner.css"));
        Assert.NotEmpty(app.Texts("site.css"));   // unchanged, in a folder that holds a changed file
        Assert.Contains(app.All<TextBlock>(), t => t.Text == "6 files in the solution");   // with the .gitignore the new repository got
        app.Screenshot("03-tree");
    }

    [AvaloniaFact]
    public void Period_greys_out_tasks_and_hides_changes_outside_it()
    {
        using var app = new AppHarness();
        app.Backdate(app.Banner, 2);
        app.Store.Navigation.SelectNode(app.BannerNode);
        var span = app.Store.Period.SpanOf(app.Store.Data.U.Project)!;
        Assert.Equal(3, span.Days);

        // Only today: the banner task was two days ago.
        app.Store.Period.SetPeriod(span, 2, 2, movingFrom: true);
        app.Pump();

        Assert.True(app.Store.Period.Filtering);
        Assert.Contains(app.All<Grid>(), g => g.Classes.Contains("out"));
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.Contains("greyed: outside the period") == true);
        app.Store.Navigation.SelectTask(app.Banner.Id);
        Assert.Empty(app.Store.TaskChanges.Changes()!.Rows);
        Assert.Equal(2, app.Store.TaskChanges.Changes()!.Hidden);
        app.Screenshot("04-period");
    }

    [AvaloniaFact]
    public void Deleting_a_task_asks_first_and_cancel_keeps_it()
    {
        using var app = new AppHarness();
        app.Store.SubTasks.AskDeleteTask();
        app.Pump();
        Assert.NotEmpty(app.Texts("Delete task"));
        Assert.Contains("What it recorded (1 recording) stays in /Banner.", app.Store.Notices.Confirm!.Text);
        app.Screenshot("06-confirm");
        app.Click(app.ButtonWithText("Cancel"));

        Assert.Null(app.Store.Notices.Confirm);
        Assert.NotNull(app.Store.TaskBook.Task(app.Banner.Id));
    }

    [AvaloniaFact]
    public void Renaming_a_feature_inline_renames_it_in_ChangeGraph_and_its_tasks_follow()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);

        app.Store.InlineNames.BeginEdit(new InlineEdit('n', false, app.BannerNode));
        app.Pump();
        var box = app.All<TextBox>().Single(t => t.Classes.Contains("inline"));
        Assert.True(box.IsFocused, "the name box takes the focus, with its text selected");
        app.Window.KeyTextInput("Promo");
        app.Pump();
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);

        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        Assert.True(s.HasFeature("Promo"));
        Assert.False(s.HasFeature("Banner"));
        var promo = Tree.NodeId(app.Project.Id, "Promo");
        Assert.Equal(promo, app.Store.Data.U.Node);
        Assert.All(new[] { app.Banner, app.Close }, t => Assert.Equal(promo, t.Node));
        Assert.Null(app.Store.Navigation.Edit);
        Assert.NotEmpty(app.Texts("Promo"));
    }

    [AvaloniaFact]
    public void A_done_task_locks_the_chat_until_it_is_marked_as_not_done()
    {
        using var app = new AppHarness();
        var task = app.Banner;
        Assert.True(task.Done);
        var box = app.Prompt()!;
        var send = app.ButtonWithText("Send");
        box.Text = "A draft written before the task was done";
        app.Pump();

        // Done: Send is off, the box says why, and nothing can be added to the task. The box still takes commands.
        Assert.True(box.IsEnabled);
        Assert.False(send.IsEnabled);
        Assert.Equal("This task is done. Mark it as not done to add to it.", box.PlaceholderText);
        var messages = task.Messages.Count;
        app.Wait(app.Store.Prompts.Send("Sent anyway"));
        Assert.Equal(messages, task.Messages.Count);
        app.Screenshot("15-done-task-chat");

        // A command can be sent: /reopen would give it more prompts.
        box.Text = "/reopen";
        app.Pump();
        Assert.True(send.IsEnabled);
        box.Text = "A draft written before the task was done";
        app.Pump();

        // Marking it as not done with its tick turns Send back on, with the draft kept.
        app.Click(app.All<Button>().First(b => ToolTip.GetTip(b) as string == "Mark as not done, to give it more prompts (Space)"));
        Assert.False(task.Done);
        Assert.True(box.IsEnabled);
        Assert.True(send.IsEnabled);
        Assert.StartsWith("Add to this task", box.PlaceholderText);
        Assert.Equal("A draft written before the task was done", box.Text);

        // Marking it as done again turns Send off again.
        app.Done(task.Id);
        app.Pump();
        Assert.True(task.Done);
        Assert.False(send.IsEnabled);
    }

    [AvaloniaFact]
    public void Enter_in_the_chat_sends_and_shift_enter_does_not()
    {
        using var app = new AppHarness();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Pump();
        var box = app.Prompt()!;
        box.Focus();
        app.Pump();

        app.Window.KeyTextInput("First line");
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter, Avalonia.Input.RawInputModifiers.Shift);
        var asked = app.Agent.Prompts.Count;
        Assert.Null(app.Store.Data.U.Task);

        app.Window.KeyTextInput("second line");
        app.PressKey(Avalonia.Input.Key.Enter, Avalonia.Input.PhysicalKey.Enter);
        app.WaitForAgent();
        Assert.Equal(asked + 1, app.Agent.Prompts.Count);
        Assert.Equal("First line" + box.NewLine + "second line", app.Agent.Prompts[^1].Prompt.Replace("\r\n", box.NewLine));
        Assert.Equal("First line", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Title);
    }

    [AvaloniaFact]
    public void Data_is_saved_and_read_back()
    {
        using var app = new AppHarness();

        var again = new Parts(app.DataFile, new FakeAgent());

        Assert.Equal(app.Store.Data.D.Tasks.Select(t => (t.Id, t.Title, t.Done, t.Session)), again.Data.D.Tasks.Select(t => (t.Id, t.Title, t.Done, t.Session)));
        Assert.Equal(app.Banner.Recordings[0].Group, again.TaskBook.Task(app.Banner.Id)!.Recordings[0].Group);
        Assert.Equal(app.Project.Folder, again.Data.D.Projects.Single().Folder);
        Assert.NotNull(again.Tree.Node(app.BannerNode));
    }
}

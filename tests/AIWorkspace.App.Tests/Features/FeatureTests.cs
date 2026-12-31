using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>Making, naming and linking features.</summary>
public class FeatureTests
{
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
    public void A_feature_no_longer_uses_one_it_is_unlinked_from()
    {
        using var app = new AppHarness();
        var checkout = app.UsingBanner();
        app.Store.Picks.ToggleCheck(checkout);
        Assert.Contains("Banner", app.Store.Picks.Selection(app.Project.Id).Uses);

        var s = app.Store.Solutions.Sol(app.Project.Id)!;
        s.Change(r => { r.FeatureUndepend("/Banner", "/Checkout"); });
        Assert.DoesNotContain("Banner", app.Store.Picks.Selection(app.Project.Id).Uses);
    }
}

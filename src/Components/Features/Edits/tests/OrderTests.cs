using spaice.dev.App.Model;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.Projects;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>Arranging features: any way at all while they are only proposed; once made, their order beside each other.</summary>
public sealed class OrderTests
{
    static AppHarness WithFeatures()
    {
        var app = new AppHarness(seed: false);
        app.OpenProject();
        foreach (var f in new[] { "Admin", "Basket", "Catalog" }) app.NewFeature(f, app.RootNode);
        app.NewFeature("Offers", Tree.NodeId(app.Project.Id, "Catalog"));
        app.Pump();
        return app;
    }

    static AppHarness Reviewing()
    {
        var app = new AppHarness(seed: false);
        app.Agent.Plan = """
            {"features":[{"path":"Admin","purpose":"Staff."},{"path":"Basket","purpose":"What is bought.","uses":["Prices"]},
                         {"path":"Catalog","purpose":"The breads."},{"path":"Catalog/Offers","purpose":"Discounts."},{"path":"Prices","purpose":"What it costs."}]}
            """;
        app.Store.ProjectForms.BeginProjectForm("open");
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        app.Store.ProjectForms.PForm!.Description = "A bakery.";
        app.Wait(app.Store.Mapping.PlanFeatures());
        app.Pump();
        return app;
    }

    static string[] Order(AppHarness app) => app.Store.Tree.Kids(app.RootNode).Select(n => n.Name).ToArray();

    static string[] Planned(AppHarness app) => app.Store.ProjectForms.PForm!.Plan.Select(x => x.Path).ToArray();

    /// <summary>The row of a feature, without those under it.</summary>
    static Control Row(AppHarness app, string key)
        => app.All<TreeViewItem>().SingleOrDefault(r => r.DataContext is TreeItem i && i.Key == key && r.IsEffectivelyVisible)
            ?.GetVisualDescendants().OfType<Border>().First(b => b.Name == "PART_LayoutRoot")
           ?? throw new InvalidOperationException($"No row {key}: " + string.Join(", ", app.All<TreeViewItem>().Select(r => $"{r.DataContext} {r.IsEffectivelyVisible}")));

    static int _drags;

    /// <summary>Drags a row with the mouse to some height of another one: 0 is its top edge, 1 its bottom one.</summary>
    static void Drag(AppHarness app, string from, string to, double height, bool drop = true)
    {
        // Never twice in a row at the same place: that would be a double click, which folds the row.
        var x = 80 + 10 * (++_drags % 5);
        Point At(Control c, double y) => c.TranslatePoint(new Point(x, c.Bounds.Height * y), app.Window)!.Value;
        var (a, b) = (At(Row(app, from), 0.5), At(Row(app, to), height));
        app.Window.MouseDown(a, MouseButton.Left);
        for (var i = 1; i <= 5; i++) app.Window.MouseMove(a + (b - a) * i / 5, RawInputModifiers.LeftMouseButton);
        app.Pump();
        if (!drop) return;
        app.Window.MouseUp(b, MouseButton.Left);
        app.Pump();
    }

    [AvaloniaFact]
    public void Features_can_be_dragged_into_another_order_which_is_kept()
    {
        using var app = WithFeatures();
        string Id(string f) => Tree.NodeId(app.Project.Id, f);
        Assert.Equal(["Admin", "Basket", "Catalog"], Order(app));
        Drag(app, Id("Catalog"), Id("Admin"), 0.1, drop: false);
        Assert.Contains(app.All<TreeViewItem>(), r => r.Classes.Contains("drop-before"));
        app.Screenshot("drag-order");
        app.PressKey(Key.Escape, PhysicalKey.Escape);
        app.Window.MouseUp(default, MouseButton.Left);
        app.Pump();
        Assert.Equal(["Admin", "Basket", "Catalog"], Order(app));   // Esc leaves it

        Drag(app, Id("Catalog"), Id("Admin"), 0.1);
        Assert.Equal(["Catalog", "Admin", "Basket"], Order(app));
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text.Contains("/feature move before /Admin"));
        // One that is made stays under its parent.
        Drag(app, Id("Basket"), Id("Catalog/Offers"), 0.5);
        Assert.Equal(["Catalog", "Admin", "Basket"], Order(app));
        Assert.DoesNotContain(app.Store.Solutions.Sol(app.Project.Id)!.WorkFeatures(), f => f.Name.Contains("Offers/"));

        // The order is saved with the workspace.
        app.Wait(app.Store.RepositoryNotes.Keeping);
        Assert.Equal(["Catalog", "Admin", "Basket"], new Parts(app.DataFile, app.Agent).Data.D.Projects.Single().Order);
    }

    [AvaloniaFact]
    public void Features_move_with_Alt_and_the_arrow_keys_and_with_commands()
    {
        using var app = WithFeatures();
        app.MouseClick(Row(app, Tree.NodeId(app.Project.Id, "Admin")));
        app.PressKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(["Basket", "Admin", "Catalog"], Order(app));
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "/feature move down");
        void Run(string command) => app.Wait(app.Store.PromptLine.Submit(command)!);
        Run("/feature move first");
        Assert.Equal(["Admin", "Basket", "Catalog"], Order(app));
        Run("/feature move after /Catalog");
        Assert.Equal(["Basket", "Catalog", "Admin"], Order(app));
        Run("/feature move before Offers");   // in another feature
        Assert.Equal(["Basket", "Catalog", "Admin"], Order(app));
    }

    [AvaloniaFact]
    public void Proposed_features_can_be_dragged_into_each_other_and_made_so()
    {
        using var app = Reviewing();
        Drag(app, "Prices", "Catalog", 0.5);
        Assert.Equal(["Admin", "Basket", "Catalog", "Catalog/Offers", "Catalog/Prices"], Planned(app));
        Assert.Equal(["Catalog/Prices"], app.Store.ProjectForms.PForm!.Plan.Single(x => x.Path == "Basket").Uses);   // what uses it follows
        Drag(app, "Catalog", "Admin", 0.1);
        Assert.Equal(["Catalog", "Catalog/Offers", "Catalog/Prices", "Admin", "Basket"], Planned(app));
        Drag(app, "Catalog", "Catalog/Offers", 0.5);   // not into itself
        Assert.Equal("Catalog", Planned(app)[0]);
        app.Screenshot("drag-review");
        app.Click(app.ButtonWithText("Create with 5 features"));
        app.WaitIdle();
        Assert.Contains("Catalog/Prices", app.Store.Solutions.Sol(app.Project.Id)!.WorkFeatures().Select(f => f.Name));
        Assert.Equal(["Catalog", "Admin", "Basket"], Order(app));
    }

    [AvaloniaFact]
    public void Proposed_features_move_with_keys_and_commands_and_no_two_get_the_same_name()
    {
        using var app = Reviewing();
        app.MouseClick(Row(app, "Basket"));
        app.PressKey(Key.Right, PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Assert.Equal(["Admin", "Admin/Basket", "Catalog", "Catalog/Offers", "Prices"], Planned(app));
        app.PressKey(Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Assert.Equal(["Admin", "Basket", "Catalog", "Catalog/Offers", "Prices"], Planned(app));
        app.PressKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        app.PressKey(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.Alt);
        Assert.Equal(["Admin", "Catalog", "Catalog/Offers", "Prices", "Basket"], Planned(app));
        app.PressKey(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        app.PressKey(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Alt);
        Assert.Equal(["Admin", "Basket", "Catalog", "Catalog/Offers", "Prices"], Planned(app));
        void Run(string command) => app.Wait(app.Store.PromptLine.Submit(command)!);
        Run("/project move Catalog/Offers under main");
        Assert.Equal(["Admin", "Basket", "Catalog", "Prices", "Offers"], Planned(app));
        Run("/project move Offers before Admin");
        Assert.Equal("Offers", Planned(app)[0]);
        app.Store.ProjectForms.PForm!.Plan.Add(new PlannedFeature { Path = "Admin/offers" });
        Assert.False(app.Store.Mapping.MovePlanned("Offers", "under", "Admin"));
        Assert.Contains("already", app.Store.Notices.Problem?.Text);
    }
}

using spaice.dev.App.Model;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>What the functions of a Node project are given is noted while its tests run, and never changes how they go.</summary>
public class TestNotesTests
{
    private static bool HasNode => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Any(d => d.Length > 0 && (File.Exists(Path.Combine(d, "node")) || File.Exists(Path.Combine(d, "node.exe"))));

    /// <summary>Has a test checked in Banner; returns how it went, and how often the test ran.</summary>
    private static (FeatureCheck Went, int Times) Check(AppHarness app, string test)
    {
        app.Project.Checks = ["node --test"];
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Add the till", () =>
        {
            app.Write("lib/till.js", "class Bill {\n  cents = 3\n}\nfunction pay (bill) {\n  return bill.cents\n}\nmodule.exports = { Bill, pay }\n");
            app.Write("till.test.js", "require('fs').appendFileSync('ran.txt', 'x')\nconst { Bill, pay } = require('./lib/till')\n" + test);
            app.Write(".gitignore", "ran.txt\n");
        });
        app.Done(app.Store.Data.U.Task!);
        app.Wait(app.Store.PromptLine.Submit("/check"));
        app.Wait(app.Store.CheckQueue.Checking);
        app.Pump();
        return (app.Project.Checked["Banner"], File.ReadAllText(Path.Combine(app.Store.CheckQueue.CheckFolder(app.Project.Id, "Banner"), "ran.txt")).Length);
    }

    private static string Notes(AppHarness app) => Path.Combine(app.Folder, ".git", "cg", "seen.json");

    [AvaloniaFact]
    public void What_the_functions_were_given_is_known_after_the_tests()
    {
        if (!HasNode) return;
        using var app = new AppHarness();
        var (went, times) = Check(app, "require('assert').equal(pay(new Bill()), 3)\n");
        Assert.Null(went.Failed);
        Assert.Equal(1, times);
        Assert.Contains("\"pay\": {\"given\":{\"bill\":[[\"C\",\"lib/till.js|Bill\"]]}", File.ReadAllText(Notes(app)));
    }

    [AvaloniaFact]
    public void A_test_that_does_not_stand_being_noted_passes_all_the_same()
    {
        if (!HasNode) return;
        using var app = new AppHarness();
        var (went, times) = Check(app, "require('assert').ok(!pay.toString().includes('spaice'))\n");
        Assert.Null(went.Failed);
        Assert.Equal(2, times);
    }

    [AvaloniaFact]
    public void Tests_that_crash_only_while_noted_pass_all_the_same()
    {
        if (!HasNode) return;
        using var app = new AppHarness();
        var (went, times) = Check(app, "if (pay.toString().includes('spaice')) process.kill(process.pid, 'SIGKILL')\n");
        Assert.Null(went.Failed);
        Assert.Equal(2, times);
    }

    [AvaloniaFact]
    public void A_test_that_fails_is_told_as_it_fails_without_the_notes()
    {
        if (!HasNode) return;
        using var app = new AppHarness();
        var (went, _) = Check(app, "require('assert').equal(pay(new Bill()), 4)\n");
        Assert.Equal(("node --test", 1), (went.Failed, went.Code));
        Assert.DoesNotContain("__spaice", went.Said);
        Assert.False(File.Exists(Notes(app)));
    }
}

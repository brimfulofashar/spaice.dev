using spaice.dev.App.Model;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using spaice.dev.Projects;

namespace spaice.dev.App.Tests;

/// <summary>What spaice suggests to build and test a project with, going by its files.</summary>
public sealed class FoundCommandTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("spaice-found-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static void Put(string folder, string file, string text = "")
    {
        var path = Path.Combine(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private List<string> Found(params (string File, string Text)[] files)
    {
        foreach (var (file, text) in files) Put(_folder, file, text);
        return FoundCommands.In(_folder);
    }

    private const string Scripts = """{ "scripts": { "build": "vite build", "test": "vitest", "dev": "vite" } }""";

    [Fact]
    public void A_solution_is_built_and_tested_as_a_whole()
        => Assert.Equal(["dotnet build", "dotnet test"], Found(("Shop.slnx", ""), ("src/Shop/Shop.csproj", ""), ("tests/Shop.Tests/Shop.Tests.csproj", "xunit")));

    [Fact]
    public void A_solution_is_named_when_dotnet_could_not_choose_or_find_it()
    {
        Assert.Equal(["dotnet build \"back end/Shop.sln\"", "dotnet test \"back end/Shop.sln\""], Found(("back end/Shop.sln", ""), ("back end/Shop/Shop.csproj", "")));
        Assert.Equal(["dotnet build Shop.sln", "dotnet test Shop.sln"], Found(("Shop.sln", ""), ("Shop.csproj", "")));
    }

    [Fact]
    public void Projects_without_a_solution_are_built_and_those_with_tests_tested()
    {
        Assert.Equal(["dotnet build", "dotnet test"], Found(("Shop.csproj", "")));
        Assert.Equal(["dotnet build Shop.csproj", "dotnet test tests/Shop.Tests.csproj"], Found(("tests/Shop.Tests.csproj", "<PackageReference Include=\"Microsoft.NET.Test.Sdk\" />")));
    }

    [Fact]
    public void The_newer_test_runner_is_told_by_an_option_what_to_test()
    {
        Assert.Equal(["dotnet build app/Shop.csproj", "dotnet test --project tests/Shop.Tests.csproj"],
            Found(("global.json", """{ "test": { "runner": "Microsoft.Testing.Platform" } }"""), ("app/Shop.csproj", ""), ("tests/Shop.Tests.csproj", "xunit")));
        Assert.Equal(["dotnet build app/Shop.slnx", "dotnet test --solution app/Shop.slnx"], Found(("app/Shop.slnx", "")));
    }

    [Fact]
    public void A_website_gets_its_packages_and_runs_the_scripts_it_has()
    {
        Assert.Equal(["npm install", "npm run build", "npm test"], Found(("package.json", Scripts)));
        Assert.Equal(["npm install", "npm run build"], Found(("package.json", """{ "scripts": { "build": "tsc", "test": "echo \"Error: no test specified\" && exit 1" } }""")));
        Assert.Empty(Found(("package.json", """{ "scripts": { "start": "node ." } }""")));
        Assert.Empty(Found(("package.json", "not json")));
    }

    [Fact]
    public void A_website_is_built_with_its_own_package_manager()
    {
        Assert.Equal(["yarn install", "yarn run build", "yarn run test"], Found(("package.json", Scripts), ("yarn.lock", "")));
        Assert.Equal(["pnpm install", "pnpm run build"], Found(("package.json", """{ "packageManager": "pnpm@10.1.0", "scripts": { "build": "tsc" } }""")));
    }

    [Fact]
    public void A_crate_is_built_and_tested_with_cargo()
        => Assert.Equal(["cargo build", "cargo test"], Found(("Cargo.toml", ""), ("crates/core/Cargo.toml", "")));

    [Fact]
    public void A_mixed_project_gets_the_commands_of_each_part_where_it_is()
        => Assert.Equal(["dotnet build", "dotnet test", "npm install --prefix web", "npm run build --prefix web", "npm test --prefix web",
            "cargo build --manifest-path engine/Cargo.toml", "cargo test --manifest-path engine/Cargo.toml"],
            Found(("Shop.sln", ""), ("web/package.json", Scripts), ("web/packages/ui/package.json", Scripts), ("engine/Cargo.toml", "")));

    [Fact]
    public void What_tools_fetched_and_the_code_of_others_is_not_looked_at()
    {
        Assert.Empty(Found(("node_modules/a/package.json", Scripts), ("external/Lib/Lib.sln", ""), (".cache/x/Cargo.toml", ""), ("sub/.git", "gitdir: x"), ("sub/Sub.sln", ""), ("a/b/c/d/Deep.sln", "")));
        Assert.Empty(FoundCommands.In(Path.Combine(_folder, "nowhere")));
    }

    [Fact]
    public void A_place_that_no_plain_command_can_name_is_left_out()
        => Assert.Equal(["cargo build", "cargo test"], Found(("a&b/Shop.sln", ""), ("Cargo.toml", "")));

    // ---------- in the app ----------

    private static TextBox Box(AppHarness app) => app.All<TextBox>().Single(t => t.PlaceholderText?.StartsWith("One per line, e.g. dotnet test") == true);

    [AvaloniaFact]
    public void Opening_a_folder_suggests_its_commands_to_see_and_change_first()
    {
        using var app = new AppHarness(seed: false);
        Put(app.Folder, "Shop.sln");
        Put(app.Folder, "web/package.json", Scripts);
        app.Click(app.ButtonWithText("Open"));
        app.Store.ProjectForms.PickedFolder(app.Folder);
        app.Wait(app.Store.CommandFinder.Finding);
        app.Pump();
        Assert.Equal("dotnet build\ndotnet test\nnpm install --prefix web\nnpm run build --prefix web\nnpm test --prefix web", Box(app).Text);
        Assert.NotEmpty(app.Texts("Suggested from the project's files. Nothing runs until you ask."));
        app.Screenshot("98-suggested");

        Box(app).Text = "dotnet test";
        app.Pump();
        Assert.Empty(app.Texts("Suggested from the project's files. Nothing runs until you ask."));
        app.Store.ProjectForms.SaveProjectForm();
        app.Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        app.Wait(app.Store.ProjectForms.CreateProject(withPlan: false));
        Assert.Equal(["dotnet test"], app.Project.Checks);
        Assert.Empty(app.Store.Activity.Running);
    }

    [AvaloniaFact]
    public void Suggestions_that_were_taken_out_stay_out_and_another_folder_has_its_own()
    {
        using var app = new AppHarness(seed: false);
        Put(app.Folder, "Shop.sln");
        Put(_folder, "Cargo.toml");
        var forms = app.Store.ProjectForms;
        forms.BeginProjectForm("open");
        forms.PickedFolder(_folder);
        app.Wait(app.Store.CommandFinder.Finding);
        Assert.Equal("cargo build\ncargo test", forms.PForm!.Checks);
        forms.TypedFolder(forms.PForm, app.Folder);
        app.Wait(app.Store.CommandFinder.Finding);
        Assert.Equal("dotnet build\ndotnet test", forms.PForm.Checks);

        forms.PForm.Checks = "";
        app.Pump();
        forms.SaveProjectForm();
        forms.ChooseWay(Ways.NewFeatures);
        app.Wait(forms.CreateProject(withPlan: false));
        app.Wait(app.Store.CommandFinder.Finding);
        Assert.Empty(app.Project.Checks);
    }

    [AvaloniaFact]
    public void A_project_opened_by_a_command_takes_them_and_says_so()
    {
        using var app = new AppHarness(seed: false);
        Put(app.Folder, "Cargo.toml");
        app.Wait(app.Store.PromptLine.Submit("/project open " + app.Folder));
        app.Wait(app.Store.PromptLine.Submit("/project way new"));
        app.Wait(app.Store.PromptLine.Submit("/project create bare"));
        app.Wait(app.Store.CommandFinder.Finding);
        Assert.Equal(["cargo build", "cargo test"], app.Project.Checks);
        Assert.Contains(app.Store.CommandLog.Shell, l => l.Text.Contains("with cargo build, cargo test, going by its files. Nothing runs until you ask."));
    }

    [AvaloniaFact]
    public void The_settings_suggest_them_for_a_project_with_nothing_to_build_with()
    {
        using var app = new AppHarness();
        Assert.Empty(app.Project.Checks);
        Put(app.Folder, "Shop.sln");
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Wait(app.Store.CommandFinder.Finding);
        app.Pump();
        Assert.Equal("dotnet build\ndotnet test", Box(app).Text);
        Assert.NotEmpty(app.Texts("Suggested from the project's files. Nothing runs until you ask. Save keeps them."));
        app.Store.ProjectForms.CancelProjectForm();
        Assert.Empty(app.Project.Checks);

        // What was chosen is left alone.
        app.Project.Checks = ["npm test"];
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Wait(app.Store.CommandFinder.Finding);
        Assert.Equal("npm test", app.Store.ProjectForms.PForm!.Checks);
        app.Store.ProjectForms.CancelProjectForm();
    }

    [AvaloniaFact]
    public void Project_check_found_adds_what_the_files_suggest()
    {
        using var app = new AppHarness();
        app.Wait(app.Store.PromptLine.Submit("/project check found"));
        Assert.Contains("don't say how it is built or tested", app.Store.CommandLog.Shell[^1].Text);

        Put(app.Folder, "Shop.sln");
        app.Project.Checks = ["dotnet test"];
        app.Wait(app.Store.PromptLine.Submit("/project check found"));
        Assert.Equal(["dotnet test", "dotnet build"], app.Project.Checks);
        Assert.StartsWith("Built and tested with: dotnet test, dotnet build.", app.Store.CommandLog.Shell[^1].Text);
    }
}

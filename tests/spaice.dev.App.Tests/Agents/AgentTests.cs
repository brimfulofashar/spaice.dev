using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Projects;
using spaice.dev.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>The Codex and Antigravity adapters, and choosing a project's agent, model and effort.</summary>
public class AgentTests
{
    private static AgentRequest Edit(string? session = null, string? system = null, params string[] commands)
        => new("D:\\site", "Add a banner", session, commands, AgentMode.Edit, system);

    // ---------- Codex ----------

    [Fact]
    public void Codex_edits_in_its_sandbox_and_never_asks()
    {
        Assert.Equal(["exec", "--json", "--skip-git-repo-check", "--sandbox", "workspace-write", "-c", "approval_policy=never",
            "--model", "gpt-6.2-sol", "-c", "model_reasoning_effort=high", "resume", "t-1", "-"],
            CodexAgent.Arguments(Edit("t-1") with { Model = "gpt-6.2-sol", Effort = "high" }, null));
        Assert.Equal(["exec", "--json", "--skip-git-repo-check", "--sandbox", "workspace-write", "-c", "approval_policy=never", "-"], CodexAgent.Arguments(Edit(), null));
    }

    [Fact]
    public void Codex_describing_files_only_reads_in_a_copy_of_the_session_that_is_not_kept()
        => Assert.Equal(["exec", "--json", "--skip-git-repo-check", "--sandbox", "read-only", "-c", "approval_policy=never",
            "--output-schema", "C:\\tmp\\schema.json", "--ephemeral", "fork", "t-1", "-"],
            CodexAgent.Arguments(new AgentRequest("D:\\site", "Describe", "t-1", [], AgentMode.ReadOnly, Fork: true, Schema: "{}"), "C:\\tmp\\schema.json"));

    [Fact]
    public void Codex_is_told_the_brief_and_the_allowed_commands_once_when_its_session_starts()
    {
        Assert.Equal("You are working on…\n\nThe commands you may run, with any arguments: dotnet build; npm test. Run no others, except those that only read files.\n\n---\n\nAdd a banner",
            CodexAgent.InputFor(Edit(null, "You are working on…", "dotnet build", " npm test ", "")));
        Assert.Contains("Run no commands other than those that only read files.", CodexAgent.InputFor(Edit()));
        Assert.Equal("Add a banner", CodexAgent.InputFor(Edit("t-1", "You are working on…", "dotnet build")));
        // How the project is worked on is said with every prompt: it may have changed since. An agent's own command stays one.
        Assert.Equal("Add a banner\n\n---\n\nKeep it simple.", CodexAgent.InputFor(Edit("t-1", "You are working on…", "dotnet build") with { Rules = "Keep it simple." }));
        Assert.Equal("/status", CodexAgent.InputFor(Edit("t-1") with { Prompt = "/status", Rules = "Keep it simple." }));
        Assert.StartsWith("You are working on…\n\nKeep it simple.\n\n", CodexAgent.InputFor(Edit(null, "You are working on…", "dotnet build") with { Rules = "Keep it simple." }));
    }

    [Fact]
    public void What_an_agent_did_names_files_from_the_folder_it_works_in()
    {
        var folder = Path.Combine(Path.GetTempPath(), "tasks", "t-1");
        Assert.Equal(Path.Combine("Edit css", "site.css"), CliAgent.Within(folder, "Edit " + Path.Combine(folder, "css", "site.css")));
        Assert.Equal("Bash: cat a.css b.css", CliAgent.Within(folder, $"Bash: cat {folder.Replace('\\', '/')}/a.css {folder.Replace('\\', '/')}/b.css"));
        var beside = "Read " + Path.Combine(folder + "2", "a.css");
        Assert.Equal(beside, CliAgent.Within(folder, beside));   // another folder keeps its path
    }

    [Fact]
    public void Codex_output_gives_the_session_what_it_did_and_said_and_why_it_failed()
    {
        static AgentEvent[] Read(string line) => CodexAgent.Parse(line).ToArray();
        Assert.Equal([new AgentEvent("session", "0199")], Read("""{"type":"thread.started","thread_id":"0199"}"""));
        Assert.Equal([new AgentEvent("tool", "Command: dotnet build")],
            Read("""{"type":"item.started","item":{"id":"i1","type":"command_execution","command":"dotnet build","aggregated_output":"","exit_code":null,"status":"in_progress"}}"""));
        Assert.Empty(Read("""{"type":"item.completed","item":{"id":"i1","type":"command_execution","command":"dotnet build","aggregated_output":"ok","exit_code":0,"status":"completed"}}"""));
        Assert.Equal([new AgentEvent("tool", "Create a.css"), new AgentEvent("tool", "Edit b.html")],
            Read("""{"type":"item.completed","item":{"id":"i2","type":"file_change","changes":[{"path":"a.css","kind":"add"},{"path":"b.html","kind":"update"}],"status":"completed"}}"""));
        Assert.Equal([new AgentEvent("text", "Done."), new AgentEvent("result", "Done.")],
            Read("""{"type":"item.completed","item":{"id":"i3","type":"agent_message","text":"Done."}}"""));
        Assert.Equal([new AgentEvent("trouble", "Reconnecting")], Read("""{"type":"error","message":"Reconnecting"}"""));
        Assert.Equal([new AgentEvent("failed", "No quota left")], Read("""{"type":"turn.failed","error":{"message":"No quota left"}}"""));
        Assert.Empty(Read("""{"type":"turn.completed","usage":{"input_tokens":1}}"""));
        Assert.Empty(Read("not json"));
        Assert.Empty(Read("[1]"));
    }

    [Theory]
    [InlineData(Descriptions.AboutSchema)]
    [InlineData(FeaturePlans.PlanSchema)]
    public void Codex_schemas_require_every_property_and_allow_no_others(string schema) => CheckStrict(schema);

    internal static void CheckStrict(string schema)
    {
        using var doc = JsonDocument.Parse(CodexAgent.Strict(schema));
        Check(doc.RootElement);

        static void Check(JsonElement e)
        {
            if (e.TryGetProperty("properties", out var properties))
            {
                Assert.False(e.GetProperty("additionalProperties").GetBoolean());
                Assert.Equal(properties.EnumerateObject().Select(p => p.Name), e.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
                foreach (var p in properties.EnumerateObject()) Check(p.Value);
            }
            if (e.TryGetProperty("items", out var items)) Check(items);
        }
    }

    [Fact]
    public void The_copy_with_the_used_features_is_opened_to_the_agents_that_ask_for_it()
    {
        var with = Edit() with { Read = "D:\\reading\\p1", System = "Brief" };
        List<string>[] lines = [ClaudeCodeAgent.Arguments(with), AntigravityAgent.Arguments(with, "s.json", null)];
        Assert.All(lines, a => Assert.Equal("D:\\reading\\p1", a[a.IndexOf("--add-dir") + 1]));
        Assert.All([ClaudeCodeAgent.Arguments(Edit()), AntigravityAgent.Arguments(Edit(), "s.json", null)], a => Assert.DoesNotContain("--add-dir", a));
        Assert.DoesNotContain("--add-dir", CodexAgent.Arguments(with, null));   // its sandbox lets it read the whole disk
    }

    // ---------- Antigravity ----------

    [Fact]
    public void Antigravity_accepts_edits_never_deciding_for_itself_and_starts_afresh_instead_of_forking()
    {
        Assert.Equal(["--input-format", "stream-json", "--output-format", "stream-json", "--mode", "accept-edits", "--settings", "s.json",
            "--model", "gemini-helium", "--effort", "low", "--conversation", "c-1"],
            AntigravityAgent.Arguments(Edit("c-1") with { Model = "gemini-helium", Effort = "low" }, "s.json", null));

        var describe = new AgentRequest("D:\\site", "Describe", "c-1", [], AgentMode.ReadOnly, Fork: true, Schema: "{}");
        Assert.Equal(["--input-format", "stream-json", "--output-format", "stream-json", "--mode", "accept-edits", "--settings", "s.json", "--json-schema", "x.json"],
            AntigravityAgent.Arguments(describe, "s.json", "x.json"));
    }

    [Fact]
    public void Antigravity_settings_allow_the_projects_commands_and_keep_the_users_own_limits()
    {
        const string own = """
            {
              // mine
              "toolPermission": "always-proceed",
              "permissions": { "allow": ["command(*)"], "ask": ["command(git push)"], "deny": ["read_file(/secrets)"] },
            }
            """;
        using var edit = JsonDocument.Parse(AntigravityAgent.Settings(Edit(null, null, "npm test"), own, windows: false));
        Assert.Equal("request-review", edit.RootElement.GetProperty("toolPermission").GetString());
        Assert.Equal(["command(npm test)"], Rules(edit, "allow"));
        Assert.Equal(["command(git push)"], Rules(edit, "ask"));
        Assert.Equal(["read_file(/secrets)"], Rules(edit, "deny"));

        using var read = JsonDocument.Parse(AntigravityAgent.Settings(new AgentRequest("D:\\site", "Plan", null, ["npm test"], AgentMode.ReadOnly), own, windows: false));
        Assert.Empty(Rules(read, "allow"));
        Assert.Equal(["read_file(/secrets)", "write_file(*)", "command(*)", "mcp(*)"], Rules(read, "deny"));

        using var strict = JsonDocument.Parse(AntigravityAgent.Settings(Edit(), """{"toolPermission":"strict"}""", windows: false));
        Assert.Equal("strict", strict.RootElement.GetProperty("toolPermission").GetString());
        using var broken = JsonDocument.Parse(AntigravityAgent.Settings(Edit(), "not json", windows: false));
        Assert.Empty(Rules(broken, "deny"));

        static List<string?> Rules(JsonDocument d, string kind) => d.RootElement.GetProperty("permissions").GetProperty(kind).EnumerateArray().Select(x => x.GetString()).ToList();
    }

    [Theory]
    [InlineData("dotnet build", true)]
    [InlineData("dotnet build src/App -c Release --property:X=\"a b\"", true)]
    [InlineData("dotnet build .\\src\\App.csproj", true)]
    [InlineData("dotnet builder", false)]
    [InlineData("dotnet build; del index.html", false)]
    [InlineData("dotnet build && del index.html", false)]
    [InlineData("dotnet build | iex", false)]
    [InlineData("dotnet build $(del index.html)", false)]
    [InlineData("dotnet build (del index.html)", false)]
    [InlineData("dotnet build > index.html", false)]
    [InlineData("dotnet build\ndel index.html", false)]
    [InlineData("del index.html; dotnet build", false)]
    public void Antigravity_on_Windows_an_allowed_command_takes_arguments_but_no_second_command(string line, bool allowed)
    {
        var rule = AntigravityAgent.Rule("dotnet build", windows: true);
        var pattern = Assert.IsType<Match>(Regex.Match(rule, @"^command\(regex:(.*)\)$")).Groups[1].Value;
        Assert.Equal(allowed, Regex.IsMatch(line, @"^(?:" + pattern + @")\z"));
    }

    [Fact]
    public void Antigravity_output_gives_each_message_once_its_tools_and_the_result()
    {
        var read = new AntigravityAgent.Stream();
        AgentEvent[] Read(string line) => read.Read(line).ToArray();
        Assert.Equal([new AgentEvent("session", "c-1")], Read("""{"event":"init","conversation_id":"c-1","init":{"cwd":"/site","tools":["run_command"],"permission_mode":"request-review"}}"""));
        Assert.Empty(Read("""{"event":"step_update","step_update":{"conversation_id":"c-1","step_index":0,"state":"DONE","step_type":"user_input"}}"""));
        Assert.Empty(Read("""{"event":"step_update","step_update":{"conversation_id":"c-1","step_index":2,"state":"ACTIVE","step_type":"agent_response","text_delta":"Adding "}}"""));
        Assert.Equal([new AgentEvent("text", "Adding the banner.")], Read("""{"event":"step_update","step_update":{"conversation_id":"c-1","step_index":2,"state":"DONE","step_type":"agent_response","text_delta":"the banner. \n"}}"""));
        const string tool = """{"event":"step_update","step_update":{"conversation_id":"c-1","step_index":4,"state":"ACTIVE","step_type":"tool","tool_name":"run_command","tool_info":{"name":"run_command","parameters":{"CommandLine":"dotnet build"}}}}""";
        Assert.Equal([new AgentEvent("tool", "run_command: dotnet build")], Read(tool));
        Assert.Empty(Read(tool.Replace("ACTIVE", "DONE")));
        Assert.Empty(Read("""{"event":"step_update","step_update":{"conversation_id":"its-helper","step_index":1,"state":"DONE","step_type":"agent_response","text_delta":"Not for the chat"}}"""));
        Assert.Equal([new AgentEvent("session", "c-1"), new AgentEvent("structured", """{"parts":[]}"""), new AgentEvent("result", "Done.")],
            Read("""{"event":"result","result":{"conversation_id":"c-1","status":"SUCCESS","response":"Done. \n","structured_output":{"parts":[]}}}"""));
        // A run that failed doesn't change which conversation is the task's.
        Assert.Equal([new AgentEvent("failed", "invalid model selection")], Read("""{"event":"result","result":{"conversation_id":"c-2","status":"ERROR","response":"","error":"invalid model selection"}}"""));
        Assert.Equal([new AgentEvent("failed", "Antigravity stopped: WAITING")], Read("""{"event":"result","result":{"status":"WAITING","response":""}}"""));
    }

    [Fact]
    public void Antigravity_takes_the_prompt_as_one_line_of_JSON()
    {
        var line = AntigravityAgent.InputFor(Edit(null, "You are\nworking on…") with { Prompt = "Say \"hi\"\nthen stop" });
        Assert.Equal(line.Length - 1, line.IndexOf('\n'));
        using var doc = JsonDocument.Parse(line);
        Assert.Equal("user", doc.RootElement.GetProperty("event").GetString());
        Assert.Equal("You are\nworking on…\n\n---\n\nSay \"hi\"\nthen stop", doc.RootElement.GetProperty("message").GetProperty("content").GetString());
    }

    [Fact]
    public void Antigravity_a_slash_command_comes_before_the_brief()
    {
        static string? Content(AgentRequest r) => JsonDocument.Parse(AntigravityAgent.InputFor(r)).RootElement.GetProperty("message").GetProperty("content").GetString();
        Assert.Equal("/goal Tests pass\n\n---\n\nYou are working on…", Content(Edit(null, "You are working on…") with { Prompt = "/goal Tests pass" }));
        Assert.Equal("/goal Tests pass", Content(Edit("c-1", "You are working on…") with { Prompt = "/goal Tests pass" }));
        Assert.Equal("You are working on…\n\n---\n\n/ is the root", Content(Edit(null, "You are working on…") with { Prompt = "/ is the root" }));
    }

    [Fact]
    public void Antigravity_offers_no_command_that_spaice_has_or_that_cant_be_sent()
    {
        Assert.All(AntigravityAgent.TaskCommands, c => Assert.Null(Parts.SlashCommands.Find(c)));
        Assert.All(AntigravityAgent.TaskCommands, c => Assert.Null(AntigravityAgent.NotFromHere(c)));
        Assert.Contains("/project model", AntigravityAgent.NotFromHere("model"));
        Assert.Contains("in a terminal", AntigravityAgent.NotFromHere("Resume"));
        Assert.Null(AntigravityAgent.NotFromHere("my-skill"));
    }

    // ---------- running a program ----------

    /// <summary>An agent whose program is a .cmd file, as npm installs them on Windows.</summary>
    private sealed class ScriptAgent(string script) : CliAgent
    {
        public string? File { get; private set; }
        protected override string Name => "Script";
        protected override string NotFound => "Not found.";
        protected override string? FindProgram() => script;
        protected override List<string> CommandLine(AgentRequest request, Func<string, string, string> file) => [File = file("schema.json", "{}")];
        protected override Func<string, IEnumerable<AgentEvent>> Reader() => CodexAgent.Parse;
    }

    [Fact]
    public async Task A_run_gives_the_program_the_prompt_and_its_files_and_clears_up_after_it()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Runs a .cmd file.");
        var dir = Directory.CreateTempSubdirectory("spaice-test-").FullName;
        try
        {
            var script = Path.Combine(dir, "agent.cmd");
            async Task<AgentResult> Run(string body, List<AgentEvent> events, ScriptAgent? with = null)
            {
                File.WriteAllText(script, "@echo off\r\n" + body);
                return await (with ?? new ScriptAgent(script)).RunAsync(new AgentRequest(dir, "First line\nSecond “line” & more", null, [], AgentMode.Edit), events.Add, TestContext.Current.CancellationToken);
            }

            var agent = new ScriptAgent(script);
            var events = new List<AgentEvent>();
            var good = await Run("""
                if not exist "%~1" exit /b 9
                findstr "^" > got.txt
                echo {"type":"thread.started","thread_id":"s-1"}
                echo {"type":"error","message":"Reconnecting"}
                echo {"type":"item.completed","item":{"type":"agent_message","text":"Done."}}
                """, events, agent);
            Assert.Equal(new AgentResult("s-1", "Done.", null), good);
            Assert.Equal([new AgentEvent("session", "s-1"), new AgentEvent("text", "Done.")], events);
            Assert.Equal("First line\nSecond “line” & more", File.ReadAllText(Path.Combine(dir, "got.txt")).ReplaceLineEndings("\n").Trim());
            Assert.False(File.Exists(agent.File), "Its files are deleted after the run.");

            Assert.Equal("Reconnecting", (await Run("echo {\"type\":\"error\",\"message\":\"Reconnecting\"}\r\nexit /b 1", [])).Error);
            Assert.Equal("Bad option", (await Run("echo Bad option>&2\r\nexit /b 2", [])).Error);
            Assert.Equal("Script stopped with exit code 3.", (await Run("exit /b 3", [])).Error);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---------- a program that npm installed ----------

    /// <summary>The .cmd files as npm's cmd-shim and pnpm write them, up to the line that starts the program.</summary>
    private const string Npm = "@ECHO off\r\nGOTO start\r\n:find_dp0\r\nSET dp0=%~dp0\r\nEXIT /b\r\n:start\r\nSETLOCAL\r\nCALL :find_dp0\r\n";
    private const string NpmNode = Npm + "\r\nIF EXIST \"%dp0%\\node.exe\" (\r\n  SET \"_prog=%dp0%\\node.exe\"\r\n) ELSE (\r\n  SET \"_prog=node\"\r\n  SET PATHEXT=%PATHEXT:;.JS;=;%\r\n)\r\n\r\nendLocal & goto #_undefined_# 2>NUL || title %COMSPEC% & ";

    [Theory]
    [InlineData(Npm + "\"%dp0%\\pkg\\run.exe\"   %*\r\n", "pkg/run.exe", "")]
    [InlineData(NpmNode + "\"%_prog%\"  \"%dp0%\\pkg\\cli.js\" %*\r\n", "NODE", "pkg/cli.js")]
    [InlineData(NpmNode + "\"%_prog%\" --no-warnings --max-old-space-size=4096 \"%dp0%\\pkg\\cli.js\" %*\r\n", "NODE", "--no-warnings --max-old-space-size=4096 pkg/cli.js")]
    [InlineData("@SETLOCAL\r\n@IF EXIST \"%~dp0\\node.exe\" (\r\n  \"%~dp0\\node.exe\"  \"%~dp0\\pkg\\cli.js\" %*\r\n) ELSE (\r\n  @SET PATHEXT=%PATHEXT:;.JS;=;%\r\n  node  \"%~dp0\\pkg\\cli.js\" %*\r\n)\r\n", "NODE", "pkg/cli.js")]
    [InlineData(Npm + "\"%dp0%\\pkg\\gone.exe\"   %*\r\n", null, "")]
    [InlineData(Npm + "\"%dp0%\\pkg\\cli.js\"   %*\r\n", null, "")]
    [InlineData("@echo off\r\nset KEY=1\r\n\"C:\\tools\\run.exe\" %*\r\n", null, "")]
    [InlineData("@echo off\r\necho hello\r\n", null, "")]
    public void The_program_behind_a_script_that_npm_wrote_is_found(string text, string? program, string first)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "npm writes .cmd files on Windows only.");
        var dir = Directory.CreateTempSubdirectory("spaice-test-").FullName;
        try
        {
            string In(string path) => Path.GetFullPath(Path.Combine(dir, path));
            Directory.CreateDirectory(In("pkg"));
            File.WriteAllText(In("pkg/run.exe"), "");
            File.WriteAllText(In("pkg/cli.js"), "");
            File.WriteAllText(In("agent.cmd"), text);
            var found = CommandShim.Behind(In("agent.cmd"), () => "NODE");
            Assert.Equal(program is null or "NODE" ? program : In(program), found?.Program);
            Assert.Equal(first.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => x.StartsWith("pkg", StringComparison.Ordinal) ? In(x) : x), found?.First ?? []);

            // Node.js beside the file goes first, as it does there.
            File.WriteAllText(In("node.exe"), "");
            if (program == "NODE") Assert.Equal(In("node.exe"), CommandShim.Behind(In("agent.cmd"), () => "NODE")?.Program);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    /// <summary>An agent that is told everything on its command line, as Claude Code is.</summary>
    private sealed class ToldAgent(string script) : CliAgent
    {
        protected override string Name => "Script";
        protected override string NotFound => "Not found.";
        protected override string? FindProgram() => script;
        protected override List<string> CommandLine(AgentRequest request, Func<string, string, string> file) => ClaudeCodeAgent.Arguments(request);
        protected override Func<string, IEnumerable<AgentEvent>> Reader() => line => [new AgentEvent("result", line)];
    }

    /// <summary>Makes a program that writes what it was given to told.txt beside it, with the compiler that comes with Windows.</summary>
    private static async Task MakeProgram(string path)
    {
        var compiler = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe");
        Assert.SkipUnless(File.Exists(compiler), "There is no csc.exe.");
        var source = Path.ChangeExtension(path, ".cs");
        File.WriteAllText(source, """
            using System; using System.IO; using System.Linq; using System.Text;
            class P { static void Main(string[] args) {
                File.WriteAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "told.txt"), args.Select(a => Convert.ToBase64String(Encoding.UTF8.GetBytes(a))));
                Console.WriteLine("ok"); } }
            """);
        var start = new ProcessStartInfo(compiler) { CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "-nologo", "-out:" + path, source }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var said = await p.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await p.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(p.ExitCode == 0, said);
    }

    [Fact]
    public async Task What_an_agent_is_told_reaches_a_program_that_npm_installed_whole()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "npm writes .cmd files on Windows only.");
        var dir = Directory.CreateTempSubdirectory("spaice-test-").FullName;
        try
        {
            var told = Path.Combine(dir, "told.txt");
            var brief = "The task's feature: \"Hero\" & more | 100% <b>\n\n" + string.Join("\n", Enumerable.Range(1, 400).Select(i => $"- Line {i} of the work recorded so far."));
            Assert.True(brief.Length > 10_000);
            var request = new AgentRequest(dir, "Do it", "s-1", [], AgentMode.Edit, System: brief, Schema: """{"type":"object"}""");
            var script = Path.Combine(dir, "agent.cmd");

            // One it doesn't know isn't started with half of it.
            File.WriteAllText(script, "@echo off\r\necho started>\"%~dp0told.txt\"\r\n");
            var refused = await new ToldAgent(script).RunAsync(request, _ => { }, TestContext.Current.CancellationToken);
            Assert.Contains("would cut off", refused.Error);
            Assert.Equal("s-1", refused.Session);
            Assert.False(File.Exists(told));

            // The same with a program behind it: every argument arrives as it was given.
            await MakeProgram(Path.Combine(dir, "echo.exe"));
            File.WriteAllText(script, Npm + "\"%dp0%\\echo.exe\"   %*\r\n");
            var ran = await new ToldAgent(script).RunAsync(request, _ => { }, TestContext.Current.CancellationToken);
            Assert.Null(ran.Error);
            Assert.Equal(ClaudeCodeAgent.Arguments(request), File.ReadAllLines(told).Select(l => Encoding.UTF8.GetString(Convert.FromBase64String(l))));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    // ---------- choosing one ----------

    [Theory]
    [InlineData("gpt-6.2-sol", true)]
    [InlineData("opus[1m]", true)]
    [InlineData("vendor/model:tag", true)]
    [InlineData("--yolo", false)]
    [InlineData("a b", false)]
    [InlineData("a&calc", false)]
    [InlineData("a\n", false)]
    [InlineData("", false)]
    public void A_models_name_is_only_the_characters_names_are_made_of(string name, bool ok) => Assert.Equal(ok, AgentCatalog.IsModelName(name));

    private static ComboBox Box(AppHarness app, string name) => app.All<ComboBox>().Single(c => AutomationProperties.GetName(c) == name);

    private static void Pick(AppHarness app, string box, string text)
    {
        var combo = Box(app, box);
        combo.SelectedItem = combo.Items.Single(i => i!.ToString() == text);
        app.Pump();
    }

    [AvaloniaFact]
    public void The_settings_choose_the_agent_its_model_and_its_effort()
    {
        using var app = new AppHarness();
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Pump();
        Assert.Equal(("Claude Code", "Its default", "Its default"), (Box(app, "Coding agent").SelectedItem?.ToString(), Box(app, "Model").SelectedItem?.ToString(), Box(app, "Effort").SelectedItem?.ToString()));
        app.Screenshot("agent-claude");
        Box(app, "Coding agent").IsDropDownOpen = true;
        app.Pump();
        app.Screenshot("agent-picker");
        Box(app, "Coding agent").IsDropDownOpen = false;
        app.Pump();

        Pick(app, "Model", "opus");
        Pick(app, "Coding agent", "Codex");
        Assert.Equal("Its default", Box(app, "Model").SelectedItem?.ToString());
        Assert.NotEmpty(app.Texts("Commands Codex may run"));
        Pick(app, "Model", "gpt-6.2-sol");
        Pick(app, "Effort", "high");
        app.Screenshot("agent-codex");

        // Another agent and back: what was chosen for each is kept.
        Pick(app, "Coding agent", "Antigravity");
        Assert.Equal("Its default", Box(app, "Effort").SelectedItem?.ToString());
        app.Screenshot("agent-antigravity");
        Pick(app, "Coding agent", "Codex");
        Assert.Equal(("gpt-6.2-sol", "high"), (Box(app, "Model").SelectedItem?.ToString(), Box(app, "Effort").SelectedItem?.ToString()));

        app.Click(app.ButtonWithText("Save"));
        Assert.Null(app.Store.ProjectForms.PForm);
        Assert.Equal("codex", app.Project.Agent);
        Assert.Equal(new AgentSetup { Model = "gpt-6.2-sol", Effort = "high" }, app.Project.AgentSetups["codex"]);
        Assert.Equal(new AgentSetup { Model = "opus" }, app.Project.AgentSetups["claude"]);
        Assert.False(app.Project.AgentSetups.ContainsKey("antigravity"));

        // It is saved with the workspace.
        var again = new Parts(app.DataFile, new FakeAgent());
        Assert.Equal(("codex", "high"), (again.Data.D.Projects.Single().Agent, again.Data.D.Projects.Single().AgentSetups["codex"].Effort));
    }

    [AvaloniaFact]
    public void Any_model_can_be_typed_but_not_something_else()
    {
        using var app = new AppHarness();
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Pump();
        Pick(app, "Model", "Other…");
        var name = app.All<TextBox>().Single(t => AutomationProperties.GetName(t) == "Model name");
        name.Text = "claude-next & calc";
        app.Pump();
        app.Screenshot("agent-other");
        app.Click(app.ButtonWithText("Save"));
        Assert.NotNull(app.Store.ProjectForms.PForm);
        Assert.Contains("can't be a model's name", app.Store.Notices.Problem?.Text);

        name.Text = "claude-next";
        app.Pump();
        app.Click(app.ButtonWithText("Save"));
        Assert.Null(app.Store.ProjectForms.PForm);
        Assert.Equal("claude-next", app.Project.AgentSetups["claude"].Model);

        // It's in the list from now on.
        app.Store.ProjectForms.BeginProjectForm("settings");
        app.Pump();
        Assert.Equal("claude-next", Box(app, "Model").SelectedItem?.ToString());
    }

    [Fact]
    public void Without_a_stand_in_each_agent_runs_its_own_program()
    {
        var folder = Directory.CreateTempSubdirectory("spaice-test-").FullName;
        try
        {
            // As the app opens a workspace: every other test gives it a stand-in.
            var agents = new Spaice(Path.Combine(folder, "workspace.json")).Get<AgentTurns>();
            Assert.Equal([typeof(ClaudeCodeAgent), typeof(CodexAgent), typeof(AntigravityAgent), typeof(LocalAgent)], AgentCatalog.All.Select(a => agents.Runner(a).GetType()));
        }
        finally { Directory.Delete(folder, true); }
    }

    [AvaloniaFact]
    public void New_tasks_use_the_projects_agent_and_a_started_task_keeps_its_own()
    {
        using var app = new AppHarness();
        var asked = new List<(string Agent, AgentRequest Request)>();
        app.Store.AgentTurns.Runner = a => new Recorder(a.Id, asked, app.Agent);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Prompt("Make it blue", () => app.Write("css/banner.css", ".banner { background: blue; }\n"));
        var blue = app.Store.Data.U.Task!;
        Assert.All(asked, x => Assert.Equal("claude", x.Agent));

        app.Wait(app.Store.PromptLine.Submit("/project agent codex; /project model gpt-6.2-sol; /project effort high")!);
        Assert.Equal("codex", app.Project.Agent);
        asked.Clear();

        // The started task carries on with Claude Code, and so does describing its files.
        app.Prompt("Make it navy", () => app.Write("css/banner.css", ".banner { background: navy; }\n"));
        app.Done(blue);
        Assert.Equal(["claude", "claude"], asked.Select(x => x.Agent));
        Assert.All(asked, x => Assert.Null(x.Request.Model));
        Assert.Equal("Claude Code", app.Store.Workers.CurrentAgent.Name);
        asked.Clear();

        // A new one is worked on by Codex, and planned by it too, and its messages say so.
        app.Store.Navigation.ClearTask();
        app.Prompt("Make it red", () => app.Write("css/banner.css", ".banner { background: red; }\n"), "It's red.");
        Assert.Equal(app.PlansTasks ? ["codex", "codex"] : ["codex"], asked.Select(x => x.Agent));
        Assert.All(asked, x => Assert.Equal(("gpt-6.2-sol", "high"), (x.Request.Model, x.Request.Effort)));
        Assert.Equal("codex", app.Store.TaskBook.Task(app.Store.Data.U.Task)!.Agent);
        app.Pump();
        Assert.Contains(app.All<TextBlock>(), t => t.Text?.StartsWith("Codex · ") == true);
        app.Screenshot("agent-task");
    }

    [AvaloniaFact]
    public void A_task_whose_first_prompt_failed_before_doing_anything_is_not_tied_to_the_agent()
    {
        using var app = new AppHarness();
        app.Project.Agent = "codex";
        app.Store.AgentTurns.Runner = _ => new Failing();
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        app.Wait(app.Store.Prompts.Send("Make it blue"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        Assert.Null(task.Session);
        app.Project.Agent = "antigravity";
        Assert.Equal("Antigravity", app.Store.Workers.AgentOf(task).Name);
    }

    [AvaloniaFact]
    public void The_project_command_sets_them_and_says_what_can_be_set()
    {
        using var app = new AppHarness();
        string Said(string command) { app.Wait(app.Store.PromptLine.Submit(command)!); return app.Store.CommandLog.Shell[^1].Text; }
        Assert.Contains("claude, codex, antigravity", Said("/project agent copilot"));
        Assert.Contains("Antigravity, model: its default, effort: its default", Said("/project agent agy"));
        Assert.Contains("low, medium, high, xhigh, max, default", Said("/project effort ultra"));
        Assert.Contains("effort: low", Said("/project effort LOW"));
        Assert.Contains("can't be a model's name", Said("/project model --yolo"));
        Assert.Contains("Agent: Antigravity, model: its default, effort: low", Said("/project"));
        Said("/project effort default");
        Assert.Empty(app.Project.AgentSetups);
        Assert.Contains(app.Store.Completion.Suggest("/project model gem"), s => s.Insert == "/project model gemini-helium");

        // Claude Code's own slash commands aren't sent to an agent that takes none.
        app.Store.AgentTurns.SetAgentCommands("review");
        app.Store.Navigation.ClearTask();
        Assert.False(app.Store.PromptLine.IsAgentCommand("review"));
        Said("/project agent claude");
        Assert.True(app.Store.PromptLine.IsAgentCommand("review"));
    }

    [AvaloniaFact]
    public void Slash_commands_go_to_Antigravity_in_a_task_but_not_to_Codex()
    {
        using var app = new AppHarness();
        var asked = new List<(string Agent, AgentRequest Request)>();
        app.Store.AgentTurns.Runner = a => new Recorder(a.Id, asked, app.Agent);
        void Type(string text) { if (app.Store.PromptLine.Submit(text) is { } work) app.Wait(work); }
        string Said() => app.Store.CommandLog.Shell[^1].Text;
        app.Store.AgentTurns.SetAgentCommands("review");
        app.Project.Agent = "antigravity";
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();

        // With no task there's nothing to send it in.
        Type("/goal Tests pass");
        Assert.Contains("run in a task", Said());
        Assert.Empty(asked);

        app.Prompt("Make it blue", () => app.Write("css/banner.css", ".banner { background: blue; }\n"));
        asked.Clear();
        Type("/goal Tests pass");
        Type("/my-skill now");
        Assert.Equal([("antigravity", "/goal Tests pass"), ("antigravity", "/my-skill now")], asked.Select(x => (x.Agent, x.Request.Prompt)));
        asked.Clear();

        // What it can't take here is explained, and spaice's own commands stay spaice's.
        Type("/resume");
        Assert.Contains("run agy in a terminal", Said());
        Type("/model gemini-helium");
        Assert.Contains("/project model", Said());
        Type("/help goal");
        Assert.Contains("goes to the agent", Said());
        Type("/project");
        Type("/spaice:nothing");
        Assert.Contains("There's no command /nothing", Said());
        Assert.Empty(asked);

        // Its own are suggested, not Claude Code's.
        Assert.Contains(app.Store.Completion.Suggest("/go"), s => s.Insert == "/goal ");
        Assert.DoesNotContain(app.Store.Completion.Suggest("/rev"), s => s.Insert == "/review ");

        app.Store.Navigation.ClearTask();
        app.Project.Agent = "codex";
        app.Prompt("Make it red", () => app.Write("css/banner.css", ".banner { background: red; }\n"));
        asked.Clear();
        Type("/goal Tests pass");
        Assert.Contains("There's no command /goal", Said());
        Assert.Empty(asked);
    }

    private sealed class Recorder(string id, List<(string, AgentRequest)> asked, IAgent agent) : IAgent
    {
        public Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
        {
            asked.Add((id, request));
            return agent.RunAsync(request, onEvent, cancel);
        }
    }

    private sealed class Failing : IAgent
    {
        public Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
        {
            onEvent(new AgentEvent("session", "s-1"));
            return Task.FromResult(new AgentResult("s-1", null, "Not signed in."));
        }
    }
}

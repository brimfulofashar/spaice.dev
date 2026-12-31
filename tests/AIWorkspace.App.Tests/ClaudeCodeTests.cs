using AIWorkspace.App.Agents;
using AIWorkspace.App.Tasks;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>How the app runs Claude Code's command-line program and reads what it reports.</summary>
public class ClaudeCodeTests
{
    [Fact]
    public void Edits_are_accepted_and_only_the_projects_commands_may_run()
    {
        var args = ClaudeCodeAgent.Arguments(new AgentRequest("D:\\site", "Add a banner", "abc", ["dotnet build", " npm test ", ""], AgentMode.Edit));

        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose",
            "--permission-mode", "acceptEdits",
            "--allowedTools", "Bash(dotnet build:*) Bash(npm test:*)",
            "--resume", "abc"], args);
        Assert.DoesNotContain("Add a banner", args);   // the prompt goes in on standard input
    }

    [Fact]
    public void Describing_a_file_may_only_read_and_keeps_no_session()
    {
        var args = ClaudeCodeAgent.Arguments(new AgentRequest("D:\\site", "Describe", null, ["dotnet build"], AgentMode.ReadOnly));

        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose",
            "--permission-mode", "dontAsk", "--allowedTools", "Read Glob Grep", "--no-session-persistence"], args);
    }

    [Fact]
    public void A_brief_goes_into_the_system_prompt_and_describing_files_forks_the_tasks_session()
    {
        var prompt = ClaudeCodeAgent.Arguments(new AgentRequest("D:\\site", "Add a banner", "abc", [], AgentMode.Edit, System: "You are working on…"));
        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose", "--permission-mode", "acceptEdits",
            "--append-system-prompt", "You are working on…", "--resume", "abc"], prompt);

        var describe = ClaudeCodeAgent.Arguments(new AgentRequest("D:\\site", "Describe", "abc", [], AgentMode.ReadOnly, Fork: true, Schema: "{}"));
        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose",
            "--permission-mode", "dontAsk", "--allowedTools", "Read Glob Grep", "--no-session-persistence",
            "--json-schema", "{}", "--resume", "abc", "--fork-session"], describe);
    }

    [Fact]
    public void Descriptions_are_read_from_its_answer_with_null_for_unchanged()
    {
        Assert.Equal(new Dictionary<string, string?> { ["a.cs"] = "Adds.", ["b.cs"] = null },
            Descriptions.ParseAbout("""Here: {"files":[{"path":"a.cs","about":"Adds."},{"path":"`b.cs`","about":null}]}"""));
        Assert.Null(Descriptions.ParseAbout("I couldn't."));
        Assert.Equal([new AgentEvent("session", "s"), new AgentEvent("structured", """{"files":[]}"""), new AgentEvent("result", "")],
            ClaudeCodeAgent.Parse("""{"type":"result","subtype":"success","is_error":false,"result":"","session_id":"s","structured_output":{"files":[]}}"""));
    }

    [Fact]
    public void The_stream_gives_the_session_what_it_said_the_tools_it_used_and_the_result()
    {
        Assert.Equal([new AgentEvent("session", "s-1")],
            ClaudeCodeAgent.Parse("""{"type":"system","subtype":"init","session_id":"s-1","tools":["Read"]}"""));
        Assert.Equal([new AgentEvent("text", "Adding the banner."), new AgentEvent("tool", "Edit D:\\site\\index.html"), new AgentEvent("tool", "Bash: dotnet build")],
            ClaudeCodeAgent.Parse("""
                {"type":"assistant","message":{"content":[{"type":"text","text":"Adding the banner."},
                {"type":"tool_use","name":"Edit","input":{"file_path":"D:\\site\\index.html","old_string":"a"}},
                {"type":"tool_use","name":"Bash","input":{"command":"dotnet build"}}]}}
                """.ReplaceLineEndings("")));
        Assert.Equal([new AgentEvent("session", "s-1"), new AgentEvent("result", "Done: a gold banner.")],
            ClaudeCodeAgent.Parse("""{"type":"result","subtype":"success","is_error":false,"result":"Done: a gold banner.","session_id":"s-1"}"""));
        Assert.Equal([new AgentEvent("failed", "Claude Code stopped: error_max_turns")],
            ClaudeCodeAgent.Parse("""{"type":"result","subtype":"error_max_turns","is_error":true}"""));
        Assert.Empty(ClaudeCodeAgent.Parse("""{"type":"user","message":{"content":[{"type":"tool_result","content":"ok"}]}}"""));
        Assert.Empty(ClaudeCodeAgent.Parse("not json"));
    }

    /// <summary>Runs the real Claude Code, in a temporary folder; only when CLAUDE_LIVE is set, since it uses the account.</summary>
    [Fact]
    public async Task Claude_Code_itself_edits_a_file_and_carries_on_its_session()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CLAUDE_LIVE") == "1", "Set CLAUDE_LIVE=1 to run Claude Code for real.");
        var dir = Path.Combine(Path.GetTempPath(), "aiworkspace-live", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var agent = new ClaudeCodeAgent();
            var events = new List<AgentEvent>();
            var first = await agent.RunAsync(new AgentRequest(dir, "Create a file named hello.txt containing exactly the word hi. Do nothing else.", null, [], AgentMode.Edit),
                events.Add, TestContext.Current.CancellationToken);

            Assert.Null(first.Error);
            Assert.NotNull(first.Session);
            Assert.Equal("hi", File.ReadAllText(Path.Combine(dir, "hello.txt")).Trim());
            Assert.Contains(events, e => e.Kind == "tool");

            // A command not on the list is refused: nobody is there to allow it. The session carries on.
            var second = await agent.RunAsync(new AgentRequest(dir, "Run the shell command: whoami > who.txt. If you can't, say so and stop.", first.Session, [], AgentMode.Edit),
                _ => { }, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(Path.Combine(dir, "who.txt")));
            Assert.Equal(first.Session, second.Session);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_prototypes_data_is_not_read_but_kept_beside_the_new_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiworkspace-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "workspace.json");
            const string v1 = """{"v":1,"projects":[{"id":"p1","name":"Isoblock"}],"changes":[]}""";
            File.WriteAllText(file, v1);

            var store = new Parts(file, new FakeAgent());
            store.Data.Commit();

            Assert.Empty(store.Data.D.Projects);
            Assert.Equal(v1, File.ReadAllText(Path.Combine(dir, "workspace.v1.json")));
            Assert.Contains("\"v\":2", File.ReadAllText(file));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_program_is_found_on_PATH_or_in_the_desktop_apps_folder()
    {
        // Machine-dependent: when found, it is a claude program that exists.
        if (ClaudeCodeAgent.Locate() is { } path)
        {
            Assert.True(File.Exists(path), path);
            Assert.StartsWith("claude", Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
        }
        if (ClaudeCodeAgent.DesktopAppCopy() is { } copy)
            Assert.Contains(Path.Combine("claude-code", ""), copy);
    }
}

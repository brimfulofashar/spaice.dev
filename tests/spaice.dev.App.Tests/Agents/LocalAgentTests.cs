using System.Text;
using spaice.dev.App.Agents;
using spaice.dev.App.Model;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace spaice.dev.App.Tests;

/// <summary>spaice's own agent for local models, with a stand-in for Lemonade.</summary>
public sealed class LocalAgentTests : IDisposable
{
    private readonly string _top = Directory.CreateTempSubdirectory("spaice-test-").FullName;
    private readonly FakeLemonade _lemonade = new();
    private readonly List<AgentEvent> _events = [];

    private string Folder => Directory.CreateDirectory(Path.Combine(_top, "task")).FullName;
    private string Home => Path.Combine(_top, "data");

    public void Dispose()
    {
        _lemonade.Dispose();
        Directory.Delete(_top, true);
    }

    private AgentRequest Edit(string prompt = "Add a banner", params string[] commands) => new(Folder, prompt, null, commands, AgentMode.Edit, Home: Home);

    private Task<AgentResult> Run(AgentRequest request) => RunUntil(CancellationToken.None, request);

    private Task<AgentResult> RunUntil(CancellationToken cancel, AgentRequest request) => new LocalAgent(_lemonade.Server).RunAsync(request, e => { lock (_events) _events.Add(e); }, cancel);

    private string[] Did(string kind) => _events.Where(e => e.Kind == kind).Select(e => e.Text).ToArray();

    private string Put(string path, string text, string? folder = null)
    {
        var full = Path.Combine(folder ?? Folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return full;
    }

    // ---------- working on files ----------

    [Fact]
    public async Task It_works_on_the_files_with_its_tools_and_says_what_it_did()
    {
        Put("src/index.html", "<body>\n</body>\n");
        _lemonade.Uses("file_access_read", new { fileName = "src/index.html" }, before: "I'll look at the page.")
            .Uses("file_access_replace", new { fileName = "src/index.html", oldString = "<body>\n", newString = "<body>\n<b>Sale</b>\n" })
            .Uses("file_access_write", new { fileName = "css/banner.css", content = "b { color: red; }\n" })
            .Says("The banner is there.");

        var result = await Run(Edit() with { System = "You are working on the shop." });

        Assert.Equal((null, "The banner is there."), (result.Error, result.Reply));
        Assert.Equal("<body>\n<b>Sale</b>\n</body>\n", File.ReadAllText(Path.Combine(Folder, "src/index.html")));
        Assert.Equal("b { color: red; }\n"u8.ToArray(), File.ReadAllBytes(Path.Combine(Folder, "css/banner.css")));   // no mark at its start
        Assert.Equal(["Read src/index.html", "Edit src/index.html", "Write css/banner.css"], Did("tool"));
        Assert.Equal(["I'll look at the page.", "The banner is there."], Did("text"));
        Assert.Equal(result.Session, Did("session").Single());
        // The model is told the text as it is, not quoted as JSON.
        Assert.Contains("tool: <body>\n</body>\n", FakeLemonade.Messages(_lemonade.Asked[1]));
        Assert.StartsWith("system: You are a coding agent.", FakeLemonade.Messages(_lemonade.Asked[0])[0]);
        Assert.Contains("You are working on the shop.", FakeLemonade.Messages(_lemonade.Asked[0])[0]);
        // Nothing of the harness that looks elsewhere or keeps notes of its own.
        Assert.Equal(["file_access_delete", "file_access_grep", "file_access_ls", "file_access_read", "file_access_read_lines", "file_access_replace", "file_access_replace_lines", "file_access_write", "find_files"],
            FakeLemonade.Tools(_lemonade.Asked[0]));
        Assert.Equal(["css", "src"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName).Order());
    }

    [Fact]
    public async Task A_file_keeps_how_its_lines_end_and_the_mark_at_its_start()
    {
        var file = Path.Combine(Folder, "a.cs");
        File.WriteAllText(file, "one\r\ntwo\r\nthree\r\n", new UTF8Encoding(true));
        _lemonade.Uses("file_access_replace", new { fileName = "a.cs", oldString = "one\ntwo", newString = "1\n2" }).Says("Done.");
        await Run(Edit());
        Assert.Equal([0xEF, 0xBB, 0xBF, .. "1\r\n2\r\nthree\r\n"u8], File.ReadAllBytes(file));
    }

    [Fact]
    public async Task What_a_tool_cant_do_is_told_to_the_model_and_it_goes_on()
    {
        File.WriteAllBytes(Path.Combine(Folder, "logo.png"), [1, 0, 2]);
        async Task<string> Told(string tool, object given)
        {
            _lemonade.Uses(tool, given).Says("Well.");
            Assert.Null((await Run(Edit())).Error);
            return _lemonade.LastResult;
        }
        Assert.Contains("not found", await Told("file_access_read", new { fileName = "nowhere.cs" }));
        Assert.Contains("no text", await Told("file_access_read", new { fileName = "logo.png" }));
        Assert.Contains("no text", await Told("file_access_write", new { fileName = "logo.png", content = "x", overwrite = true }));
        Assert.Contains("something the tool needs is missing", await Told("file_access_read", new { file = "a" }));
        Assert.Contains("not found", await Told("open_browser", new { }));
        Assert.Contains("no folder", await Told("file_access_ls", new { directory = "nowhere" }));
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("src/../../secret.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("/etc/passwd")]
    [InlineData(".git")]
    [InlineData(".GIT/config")]
    [InlineData("GIT~1/config")]
    [InlineData("src/.changegraph/x")]
    [InlineData("a.txt:hidden")]
    [InlineData("nul.txt")]
    [InlineData("src./a.txt")]
    public async Task It_reaches_nothing_outside_the_folder(string path)
    {
        Put("secret.txt", "top secret", _top);
        Put(".git", "gitdir: elsewhere");
        _lemonade.Uses("file_access_read", new { fileName = path }).Uses("file_access_write", new { fileName = path, content = "mine", overwrite = true })
            .Uses("file_access_delete", new { fileName = path }).Uses("file_access_ls", new { directory = path }).Uses("find_files", new { pattern = "*", directory = path }).Says("Well.");
        await Run(Edit());
        var results = FakeLemonade.Messages(_lemonade.Asked[^1]).Where(m => m.StartsWith("tool: ")).ToList();
        Assert.Equal(5, results.Count);
        Assert.All(results, r => Assert.StartsWith("tool: It didn't work: ", r));
        Assert.Equal(("top secret", "gitdir: elsewhere"), (File.ReadAllText(Path.Combine(_top, "secret.txt")), File.ReadAllText(Path.Combine(Folder, ".git"))));
        Assert.Equal([".git"], Directory.GetFileSystemEntries(Folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task It_follows_no_link()
    {
        var outside = Directory.CreateDirectory(Path.Combine(_top, "outside")).FullName;
        Put("secret.txt", "top secret", outside);
        try { Directory.CreateSymbolicLink(Path.Combine(Folder, "way"), outside); }
        catch (IOException) { Junction(Path.Combine(Folder, "way"), outside); }   // Windows lets only some users make links
        _lemonade.Uses("file_access_read", new { fileName = "way/secret.txt" }).Uses("file_access_write", new { fileName = "way/new.txt", content = "x" })
            .Uses("file_access_grep", new { regexPattern = "secret" }).Uses("file_access_ls", new { }).Says("Well.");
        await Run(Edit());
        var results = FakeLemonade.Messages(_lemonade.Asked[^1]).Where(m => m.StartsWith("tool: ")).ToList();
        Assert.All(results.Take(2), r => Assert.Contains("a link", r));
        Assert.Equal(["tool: Nothing matches.", "tool: It is empty."], results.Skip(2));
        Assert.Single(Directory.GetFiles(outside));
        Directory.Delete(Path.Combine(Folder, "way"));
    }

    private static void Junction(string link, string to)
    {
        using var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, to]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        made.WaitForExit();
    }

    [Fact]
    public async Task It_finds_files_by_name_and_by_what_is_in_them_but_not_in_what_tools_make()
    {
        Put("src/Cart.cs", "class Cart\n{\n    int Total;\n}\n");
        Put("src/Shop/Order.cs", "class Order { Cart cart; }\n");
        Put("src/bin/Cart.cs", "class Cart {}\n");
        Put("readme.md", "The cart\n");
        _lemonade.Uses("find_files", new { pattern = "*.cs" }).Uses("find_files", new { pattern = "src/*.cs" }).Uses("file_access_grep", new { regexPattern = "\\bcart\\b", globPattern = "*.cs" })
            .Uses("file_access_grep", new { regexPattern = "total", directory = "./src" }).Uses("file_access_grep", new { regexPattern = "(" }).Uses("file_access_ls", new { directory = "." }).Says("Well.");
        await Run(Edit());
        var results = FakeLemonade.Messages(_lemonade.Asked[^1]).Where(m => m.StartsWith("tool: ")).Select(m => m[6..]).ToList();
        Assert.Equal(["src/Cart.cs\nsrc/Shop/Order.cs", "src/Cart.cs", "src/Cart.cs:1: class Cart\nsrc/Shop/Order.cs:1: class Order { Cart cart; }", "src/Cart.cs:3:     int Total;"],
            results.Take(4).Select(r => r.ReplaceLineEndings("\n")));
        Assert.StartsWith("It didn't work: ", results[4]);
        Assert.Equal("src/\nreadme.md", results[5]);
    }

    [Fact]
    public async Task Other_folders_go_by_a_name_and_only_the_one_for_the_asked_change_may_be_changed()
    {
        var (copy, also) = (Path.Combine(_top, "copy"), Path.Combine(_top, "also"));
        Put("a.txt", "released", copy);
        Put("b.txt", "theirs", also);
        _lemonade.Uses("file_access_read", new { fileName = Path.Combine(copy, "a.txt") }).Uses("file_access_write", new { fileName = "reference/a.txt", content = "x", overwrite = true })
            .Uses("file_access_write", new { fileName = "asked-change/b.txt", content = "changed", overwrite = true }).Uses("file_access_ls", new { }).Says("Well.");
        await Run(Edit($"Make it in the folder {also}. It holds the files.") with { Read = copy, Also = also, System = $"The files as released are in {copy}: read {Path.Combine(copy, "a.txt")} there. You work in {Folder}." });

        Assert.Equal(("released", "changed"), (File.ReadAllText(Path.Combine(copy, "a.txt")), File.ReadAllText(Path.Combine(also, "b.txt"))));
        var said = FakeLemonade.Messages(_lemonade.Asked[^1]);
        Assert.Contains("The files as released are in reference: read reference/a.txt there. You work in the folder you work in.", said[0]);
        Assert.Equal("user: Make it in the folder asked-change. It holds the files.", said[1]);
        Assert.Contains("tool: released", said);
        Assert.Contains("tool: It didn't work: reference/ is only there to be read.", said);
        Assert.Contains("tool: asked-change/\nreference/", said);
        Assert.DoesNotContain(said, m => m.Contains(_top));
    }

    [Fact]
    public async Task The_folder_with_features_built_together_is_there_to_be_read()
    {
        var together = Path.Combine(_top, "both");
        Put("hours.html", "Open 8 till 6", together);
        _lemonade.Uses("file_access_read", new { fileName = "together/hours.html" }).Uses("file_access_write", new { fileName = "together/hours.html", content = "x", overwrite = true }).Says("Well.");
        await Run(Edit("Move the banner.") with { Beside = together, System = $"Read the features as they were put together, in {together}." });

        Assert.Equal("Open 8 till 6", File.ReadAllText(Path.Combine(together, "hours.html")));
        var said = FakeLemonade.Messages(_lemonade.Asked[^1]);
        Assert.Contains("Read the features as they were put together, in together.", said[0]);
        Assert.Contains("tool: Open 8 till 6", said);
        Assert.Contains("tool: It didn't work: together/ is only there to be read.", said);
    }

    // ---------- commands ----------

    [Fact]
    public async Task Only_the_projects_commands_are_run()
    {
        _lemonade.Uses("run_command", new { command = "dotnet --version" }).Uses("run_command", new { command = "dotnet --info" })
            .Uses("run_command", new { command = "dotnet --version & dotnet --info" }).Uses("run_command", new { command = "dotnet --version --nonsense" }).Says("Well.");
        await Run(Edit("Build it", "dotnet --version"));
        var results = FakeLemonade.Messages(_lemonade.Asked[^1]).Where(m => m.StartsWith("tool: ")).ToList();
        Assert.Matches(@"^tool: It ended well \(exit code 0\)\.\n\d+\.\d+", results[0]);
        Assert.StartsWith("tool: Not run: only these commands are allowed here: dotnet --version.", results[1]);
        Assert.StartsWith("tool: Not run: one plain command only", results[2]);
        Assert.DoesNotContain("Not run", results[3]);
        Assert.Contains("Run dotnet --version", Did("tool"));

        // With none allowed, there is no such tool.
        _lemonade.Says("Well.");
        await Run(Edit());
        Assert.DoesNotContain("run_command", FakeLemonade.Tools(_lemonade.Asked[^1]));
    }

    // ---------- only reading, and answers in a form ----------

    [Fact]
    public async Task Only_reading_it_has_no_tool_that_changes_anything_and_keeps_nothing_unless_asked()
    {
        Put("a.txt", "one");
        _lemonade.Uses("file_access_write", new { fileName = "a.txt", content = "two", overwrite = true }).Says("It says one.");
        var result = await Run(new(Folder, "What does it say?", null, ["dotnet --version"], AgentMode.ReadOnly, Home: Home));
        Assert.Equal(new AgentResult(null, "It says one.", null), result);
        Assert.Equal("one", File.ReadAllText(Path.Combine(Folder, "a.txt")));
        Assert.Equal(["file_access_grep", "file_access_ls", "file_access_read", "file_access_read_lines", "find_files"], FakeLemonade.Tools(_lemonade.Asked[0]));
        Assert.False(Directory.Exists(Home));

        _lemonade.Says("One.");
        Assert.NotNull((await Run(new(Folder, "And?", null, [], AgentMode.ReadOnly, Keep: true, Home: Home))).Session);
    }

    [Fact]
    public async Task An_answer_in_a_form_is_asked_for_on_its_own_unless_it_is_there_already()
    {
        const string schema = """{"type":"object","properties":{"features":{"type":"array","items":{"type":"string"}}},"required":["features"],"additionalProperties":false}""";
        var request = new AgentRequest(Folder, "Plan it", null, [], AgentMode.ReadOnly, Schema: schema, Home: Home);
        _lemonade.Says("I think it needs a cart.").Says("""{"features":["Cart"]}""");
        Assert.Equal("""{"features":["Cart"]}""", (await Run(request)).Reply);
        Assert.Null(_lemonade.Asked[0]["response_format"]);
        Assert.Equal(("json_schema", "none"), (_lemonade.Asked[1]["response_format"]!["type"]!.ToString(), _lemonade.Asked[1]["tool_choice"]!.ToString()));
        Assert.Contains("assistant: I think it needs a cart.", FakeLemonade.Messages(_lemonade.Asked[1]));

        _lemonade.Says("<think>Easy.</think>\n{\"features\":[]}");
        Assert.Equal("""{"features":[]}""", (await Run(request)).Reply);
        Assert.Equal(3, _lemonade.Asked.Count);
    }

    // ---------- small models' slips ----------

    [Fact]
    public async Task One_that_breaks_off_is_told_to_go_on()
    {
        _lemonade.Writes("file_access_write", """{"fileName":"a.txt","content":"half of""", finish: "length").Says("").Says("The first half,", "length").Says("and the second.");
        var result = await Run(Edit());
        Assert.Equal((null, "The first half,and the second."), (result.Error, result.Reply));
        Assert.False(File.Exists(Path.Combine(Folder, "a.txt")));
        Assert.Contains("cut off or isn't valid JSON", FakeLemonade.Messages(_lemonade.Asked[1])[^1]);
        // What it wrote can't be read: it goes back to the model as nothing, not as a null its server stumbles over.
        Assert.All(_lemonade.Asked.Skip(1), a => Assert.Equal("{}", a["messages"]!.AsArray().Select(m => m!["tool_calls"]?[0]?["function"]?["arguments"]?.ToString()).OfType<string>().Single()));

        for (var i = 0; i < 4; i++) _lemonade.Says("");
        Assert.Contains("ended without an answer", (await Run(Edit())).Error);
    }

    [Fact]
    public async Task One_that_goes_in_circles_is_stopped()
    {
        Put("a.txt", "one");
        for (var i = 0; i < 20; i++) _lemonade.Uses("file_access_read", new { fileName = "a.txt" });
        var result = await Run(Edit());
        Assert.Contains("the same step over and over", result.Error);
        Assert.Equal(3, Did("tool").Length);
        Assert.True(_lemonade.Asked.Count < 12, $"asked {_lemonade.Asked.Count} times");
    }

    [Fact]
    public async Task A_long_conversation_is_shortened_but_never_loses_the_task()
    {
        _lemonade.Models = [FakeLemonade.Listed(FakeLemonade.Model, context: 32_768)];
        for (var i = 0; i < 12; i++)
        {
            Put($"f{i}.txt", string.Join('\n', Enumerable.Range(1, 700).Select(n => $"line {n} of file {i}, which is long")));
            _lemonade.Uses("file_access_read", new { fileName = $"f{i}.txt" });
        }
        _lemonade.Says("Read them all.");
        Assert.Equal("Read them all.", (await Run(Edit("THE TASK"))).Reply);
        Assert.All(_lemonade.Asked, a => Assert.Equal("user: THE TASK", FakeLemonade.Messages(a)[1]));
        // What is newest is there in full, what is oldest is left out, and all of it fits.
        var last = FakeLemonade.Messages(_lemonade.Asked[^1]);
        Assert.Contains("line 700 of file 11", last[^1]);
        Assert.Equal("tool: " + LocalTools.LeftOut, last[3]);
        Assert.All(_lemonade.Asked, a => Assert.True(FakeLemonade.Messages(a).Sum(m => m.Length) < 32_768 * 3, "too long"));

        // What stands for a text that was left out isn't taken for the text.
        _lemonade.Uses("file_access_write", new { fileName = "new.txt", content = LocalTools.LeftOut }).Says("Well.");
        await Run(Edit());
        Assert.False(File.Exists(Path.Combine(Folder, "new.txt")));
    }

    [Fact]
    public async Task A_tools_long_answer_is_cut_and_says_how_to_see_the_rest()
    {
        Put("long.txt", string.Join('\n', Enumerable.Range(1, 9_000).Select(n => $"line {n}")));
        _lemonade.Uses("file_access_read", new { fileName = "long.txt" }).Uses("file_access_read_lines", new { fileName = "long.txt", startLine = 8_999 }).Says("Well.");
        await Run(Edit());
        Assert.EndsWith("a part at a time.]", FakeLemonade.Messages(_lemonade.Asked[1])[^1]);
        Assert.Equal("8999\tline 8999\n9000\tline 9000", _lemonade.LastResult);
    }

    // ---------- conversations ----------

    [Fact]
    public async Task A_conversation_goes_on_can_be_copied_and_starts_afresh_when_it_is_lost()
    {
        _lemonade.Says("Blue it is.");
        var first = await Run(Edit("Make it blue"));
        _lemonade.Says("Navy.");
        var second = await Run(Edit("Darker") with { Session = first.Session });
        Assert.Equal(first.Session, second.Session);
        Assert.Equal(["user: Make it blue", "assistant: Blue it is.", "user: Darker"], FakeLemonade.Messages(_lemonade.Asked[^1]).Skip(1));

        // A copy leaves the conversation as it was.
        _lemonade.Says("Navy blue.");
        var copy = await Run(new(Folder, "What colour?", first.Session, [], AgentMode.ReadOnly, Fork: true, Home: Home));
        Assert.Null(copy.Session);
        Assert.Equal(6, FakeLemonade.Messages(_lemonade.Asked[^1]).Count);
        _lemonade.Says("Black.");
        await Run(Edit("Darker still") with { Session = first.Session });
        Assert.DoesNotContain("user: What colour?", FakeLemonade.Messages(_lemonade.Asked[^1]));

        Directory.Delete(Path.Combine(Home, "conversations"), true);
        _events.Clear();
        _lemonade.Says("Hello.");
        Assert.Equal(first.Session, (await Run(Edit("Go on") with { Session = first.Session })).Session);
        Assert.Contains("start afresh", Did("tool").Single());
        // Another agent's session is none of its own, and never the name of a file.
        _lemonade.Says("Hello.");
        Assert.NotEqual("../../evil", (await Run(Edit("Go on") with { Session = "../../evil" })).Session);
    }

    [Fact]
    public async Task Stopped_it_keeps_what_was_asked_and_goes_on_from_there()
    {
        using var stop = new CancellationTokenSource();
        _lemonade.Answers.Enqueue(_ => { stop.Cancel(); return FakeLemonade.Said("Too late"); });
        var result = await RunUntil(stop.Token, Edit("Make it blue"));
        Assert.Equal((null, "Stopped."), (result.Reply, result.Error));
        _lemonade.Says("Blue.");
        await Run(Edit("Go on") with { Session = result.Session });
        Assert.Equal(["user: Make it blue", "user: Go on"], FakeLemonade.Messages(_lemonade.Asked[^1]).Skip(1));
    }

    [Fact]
    public void A_tool_that_was_never_answered_is_answered_for_the_server()
    {
        var mended = MendedMessages.Mend([new(Microsoft.Extensions.AI.ChatRole.Assistant, [new Microsoft.Extensions.AI.FunctionCallContent("c1", "run_command")]), new(Microsoft.Extensions.AI.ChatRole.User, "Go on")]);
        Assert.Equal(["assistant", "tool", "user"], mended.Select(m => m.Role.Value));
    }

    // ---------- its models ----------

    [Fact]
    public async Task Without_a_model_that_fits_it_says_what_to_do()
    {
        async Task<string?> Why(string? model = null) => (await Run(Edit() with { Model = model })) is { Session: null, Reply: null } r ? r.Error : "It ran";
        _lemonade.Loaded.Clear();
        _lemonade.Models = [];
        Assert.Contains("no model that can work on files yet", await Why());
        _lemonade.Models = [FakeLemonade.Listed("Embedder", labels: "embeddings"), FakeLemonade.Listed("Far-Away", recipe: "cloud")];
        Assert.Contains("no model that can work on files yet", await Why());
        Assert.Contains("runs in the cloud", await Why("Far-Away"));
        _lemonade.Models = [FakeLemonade.Listed("Qwen-A"), FakeLemonade.Listed("Qwen-B")];
        Assert.Contains("more than one model: Qwen-A, Qwen-B", await Why());
        Assert.Contains("no model Qwen-C", await Why("Qwen-C"));
        Assert.Empty(_lemonade.Asked);
        Assert.Empty(_lemonade.Loaded);

        _lemonade.Key = "k";
        Assert.Contains("LEMONADE_API_KEY", await Why());
        _lemonade.Dispose();
        Assert.Contains("isn't running", await Why());
    }

    [Fact]
    public async Task The_model_is_loaded_when_it_isnt_and_has_to_take_enough_at_once()
    {
        _lemonade.Loaded.Clear();
        _lemonade.Says("Hello.");
        Assert.Equal("Hello.", (await Run(Edit())).Reply);
        Assert.Equal([FakeLemonade.Model], _lemonade.Loaded);
        Assert.StartsWith($"Lemonade loads {FakeLemonade.Model}", Did("note").Single());
        Assert.Empty(Did("tool"));   // the model did nothing itself
        Assert.Equal([FakeLemonade.Model], Did("model"));
        Assert.Equal(FakeLemonade.Model, _lemonade.Asked[0]["model"]!.ToString());

        _lemonade.Models = [FakeLemonade.Listed(FakeLemonade.Model, context: 8_192)];
        Assert.Contains("larger context size", (await Run(Edit())).Error);

        _lemonade.Models = [FakeLemonade.Listed(FakeLemonade.Model)];
        _lemonade.Answers.Enqueue(_ => throw new InvalidOperationException("the request exceeds the available context size"));
        Assert.Contains("(400): the request exceeds the available context size Give the model", (await Run(Edit())).Error);
    }

    [Theory]
    [InlineData(null, null, "http://127.0.0.1:13305/")]
    [InlineData("localhost", "8000", "http://127.0.0.1:8000/")]
    [InlineData("192.168.1.100", "x", "http://192.168.1.100:13305/")]
    [InlineData("not a host", null, "http://127.0.0.1:13305/")]
    public void The_server_is_where_its_own_variables_say(string? host, string? port, string address) => Assert.Equal(address, Lemonade.AddressOf(host, port).ToString());

    [Theory]
    [InlineData("192.168.1.5", "http://192.168.1.5:13305")]
    [InlineData(" my-pc:8000 ", "http://my-pc:8000")]
    [InlineData("localhost", "http://127.0.0.1:13305")]
    [InlineData("HTTP://localhost:80/", "http://127.0.0.1:80")]
    [InlineData("http://my-pc:13305/v1", "http://my-pc:13305")]
    [InlineData("https://models.example.com/api/v1/", "https://models.example.com:443")]
    [InlineData("[::1]:13305", "http://[::1]:13305")]
    [InlineData("", null)]
    [InlineData("my pc", null)]
    [InlineData("ftp://my-pc", null)]
    [InlineData("my-pc:99999", null)]
    [InlineData("me:secret@my-pc", null)]
    [InlineData("http://my-pc/somewhere/else", null)]
    public void An_address_can_be_typed_in_the_ways_people_write_one(string typed, string? address)
    {
        Assert.Equal(address, Lemonade.At(typed)?.Shown);
        if (address is not null) Assert.Equal(address, Lemonade.At(address)?.Shown);   // kept, it is read back as the same
    }

    [Fact]
    public async Task It_says_what_is_at_an_address()
    {
        async Task<string> At(Lemonade server) { await server.LookUp(); return server.Found; }
        Assert.Equal("Lemonade is running, and 1 model can be used.", await At(_lemonade.Server));
        _lemonade.Models = [FakeLemonade.Listed("Embedder", labels: "embeddings")];
        Assert.Contains("no model yet that can work on files", await At(_lemonade.Server));
        _lemonade.Speaks = false;
        Assert.Contains("isn't Lemonade", await At(_lemonade.Server));
        _lemonade.Speaks = true;
        _lemonade.Key = "k";
        Assert.Contains("LEMONADE_API_KEY", await At(_lemonade.Server));
        _lemonade.Dispose();
        Assert.DoesNotContain("is running", await At(_lemonade.Server));
        // Kept for documentation: nobody has this address.
        Assert.EndsWith("What the model reads of your code is sent to that computer, unencrypted.", await At(Lemonade.At("192.0.2.1")!));
    }

    // ---------- in the app ----------

    [AvaloniaFact]
    public void The_settings_offer_the_models_that_are_on_this_computer()
    {
        var had = Lemonade.Here;
        using var app = new AppHarness();
        try
        {
            _lemonade.Models.Add(FakeLemonade.Listed("Embedder", labels: "embeddings"));
            Lemonade.Here = _lemonade.Server;
            app.Wait(app.Store.PromptLine.Submit("/project agent local; /project model")!);
            Assert.Contains($"/project model <{FakeLemonade.Model} | default>", app.Store.CommandLog.Shell[^1].Text);
            app.Wait(app.Store.PromptLine.Submit("/project effort high")!);
            Assert.Contains("Local model takes no effort", app.Store.CommandLog.Shell[^1].Text);

            Lemonade.Here = _lemonade.Server;   // nothing looked up yet
            app.Store.ProjectForms.BeginProjectForm("settings");
            Until(app, () => Offers(app, FakeLemonade.Model));
            Assert.Equal(["Its default", FakeLemonade.Model, "Other…"], Models(app).ItemsSource!.Cast<object>().Select(x => x.ToString()));
            Assert.NotEmpty(app.Texts("Commands the local model may run"));
            Assert.NotEmpty(app.Texts("Lemonade is running, and 1 model can be used."));
            Assert.Equal(_lemonade.Server.Shown, Address(app).Text);
            app.Screenshot("agent-local");
        }
        finally { Lemonade.Here = had; }
    }

    [AvaloniaFact]
    public void The_address_is_typed_in_the_settings_and_kept_for_this_computer()
    {
        var had = Lemonade.Here;
        using var other = new FakeLemonade { Models = [FakeLemonade.Listed("Qwen-Other")] };
        using var app = new AppHarness();
        try
        {
            Lemonade.Here = _lemonade.Server;
            app.Project.Agent = "local";
            app.Store.ProjectForms.BeginProjectForm("settings");
            Until(app, () => Offers(app, FakeLemonade.Model));
            Address(app).Text = "not an address";
            Until(app, () => Shows(app, "can't be a server's address"));
            app.Store.ProjectForms.SaveProjectForm();
            Assert.Contains("can't be a server's address", app.Store.Notices.Problem?.Text);

            // The models to choose from follow what is typed; nothing is kept yet.
            Address(app).Text = other.Server.Shown;
            Until(app, () => Offers(app, "Qwen-Other"));
            Assert.False(Offers(app, FakeLemonade.Model));
            app.Store.ProjectForms.CancelProjectForm();
            Assert.Equal((_lemonade.Address, null), (Lemonade.Here.Address, app.Store.Data.U.Server));

            app.Store.ProjectForms.BeginProjectForm("settings");
            app.Pump();
            Address(app).Text = other.Server.Shown;
            app.Pump();
            app.Store.ProjectDialogCommands.EchoProjectForm();
            app.Store.ProjectForms.SaveProjectForm();
            Assert.Contains(app.Store.CommandLog.Shell, l => l.Text == "/project server " + other.Server.Shown);
            Assert.Equal((other.Address, other.Server.Shown), (Lemonade.Here.Address, app.Store.Data.U.Server));

            // Opened again, spaice asks there.
            Lemonade.Here = had;
            _ = new Spaice(app.DataFile, app.Agent);
            Assert.Equal(other.Address, Lemonade.Here.Address);
        }
        finally { Lemonade.Here = had; }
    }

    [AvaloniaFact]
    public void The_address_can_be_given_as_a_command()
    {
        var had = Lemonade.Here;
        using var app = new AppHarness();
        string Says(string command) { app.Wait(app.Store.PromptLine.Submit(command)!); return app.Store.CommandLog.Shell[^1].Text; }
        try
        {
            Assert.Contains("can't be a server's address", Says("/project server my pc"));
            Assert.Equal($"Local model's address: {_lemonade.Server.Shown}, for all projects on this computer\nLemonade is running, and 1 model can be used.", Says("/project server " + _lemonade.Address.Authority));
            Assert.Equal(_lemonade.Server.Shown, app.Store.Data.U.Server);
            Says("/project agent local");
            Assert.Contains("Local model's address: " + _lemonade.Server.Shown, Says("/project"));

            app.Store.ProjectForms.BeginProjectForm("settings");
            Assert.Contains("once the dialog is saved", Says("/project server usual"));
            app.Pump();
            Assert.Equal(Lemonade.Usual.Shown, Address(app).Text);
            Assert.Equal(_lemonade.Address, Lemonade.Here.Address);
            app.Store.ProjectForms.SaveProjectForm();
            Assert.Equal((Lemonade.Usual.Address, null), (Lemonade.Here.Address, app.Store.Data.U.Server));
        }
        finally { Lemonade.Here = had; }
    }

    private static void Until(AppHarness app, Func<bool> there)
    {
        for (var i = 0; i < 250 && !there(); i++) { app.Pump(); Thread.Sleep(20); }
        Assert.True(there());
    }

    private static bool Shows(AppHarness app, string text) => app.All<TextBlock>().Any(t => t.Text?.Contains(text) == true);

    private static bool Offers(AppHarness app, string model) => Models(app).ItemsSource?.Cast<object>().Any(x => x.ToString() == model) == true;

    private static TextBox Address(AppHarness app)
    {
        app.Pump();
        return app.All<TextBox>().Single(b => AutomationProperties.GetName(b) == "Local model's address");
    }

    private static ComboBox Models(AppHarness app)
    {
        app.Pump();
        return app.All<ComboBox>().Single(b => AutomationProperties.GetName(b) == "Model");
    }

    [AvaloniaFact]
    public void A_task_is_planned_worked_on_and_recorded_with_a_local_model()
    {
        using var app = new AppHarness();
        app.Project.Agent = "local";
        app.Store.AgentTurns.Runner = _ => new LocalAgent(_lemonade.Server);
        app.Store.Navigation.SelectNode(app.BannerNode);
        app.Store.Navigation.ClearTask();
        if (app.PlansTasks) _lemonade.Says("""{"name":"Blue banner","parts":[]}""");
        _lemonade.Uses("file_access_read", new { fileName = "css/banner.css" }).Uses("file_access_write", new { fileName = "css/banner.css", content = ".banner { background: blue; }\n", overwrite = true }).Says("It's blue.");
        app.Wait(app.Store.Prompts.Send("Make it blue"));
        var task = app.Store.TaskBook.Task(app.Store.Data.U.Task)!;
        // The chat names the model that does the work, not the server that runs it.
        Assert.Equal("Qwen4-Test", app.Store.Workers.CurrentAgent.Name);
        Assert.All(task.Messages.Where(m => m.Who is "claude" or "step" or "tool"), m => Assert.Equal(FakeLemonade.Model, m.By));
        Assert.Null(task.Messages.First(m => m.Who == "you").By);
        app.Pump();
        Assert.True(Shows(app, "Qwen4-Test used a tool"));
        Assert.Equal(("local", "It's blue."), (task.Agent, task.Messages.Last(m => m.Who == "claude").Text));
        Assert.Equal(["css/banner.css"], app.Store.App.Get<spaice.dev.Changes.TaskChanges>().FilesOf(task).Select(f => f.Path));
        Assert.True(File.Exists(Path.Combine(app.Store.Data.DataFolder, "conversations", task.Session + ".json")));
        app.Pump();
        app.Screenshot("agent-local-task");
    }
}

using System.Diagnostics;
using spaice.dev.App.Agents;
using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using spaice.dev.App.Model;
using spaice.dev.Projects;
using spaice.dev.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace spaice.dev.App.Tests;

/// <summary>
/// Stands in for Claude Code: records each request and runs <see cref="Work"/>, which changes the solution's files as
/// Claude Code would, and returns its reply. Asked to describe files (reading only), it answers with
/// <see cref="Describe"/>: by default "What … is for." for a file with no description, and no change for the others.
/// It finishes at once, so a prompt is done when Send returns.
/// </summary>
public sealed class FakeAgent : IAgent
{
    public List<AgentRequest> Requests { get; } = [];

    /// <summary>The questions asked on main: they only read, and get an answer in words.</summary>
    public List<AgentRequest> Questions => Requests.Where(r => r is { Mode: AgentMode.ReadOnly, Schema: null }).ToList();

    /// <summary>The prompts of tasks (not the requests to describe files).</summary>
    public List<AgentRequest> Prompts => Requests.Where(r => r.Mode == AgentMode.Edit).ToList();

    /// <summary>The folder the agent works in, while it does.</summary>
    public string? At { get; private set; }

    /// <summary>What the next prompts do in the task's folder; returns the reply.</summary>
    public Func<AgentRequest, string>? Work { get; set; }

    /// <summary>The answer to a request to plan a new project's features.</summary>
    public string Plan { get; set; } = """{"features":[{"path":"Home","purpose":"The home page."}]}""";

    /// <summary>The answers to the next requests to plan features, when they differ; then <see cref="Plan"/>.</summary>
    public Queue<string> Plans { get; } = [];

    /// <summary>The answer to a request to plan a new task's work; by default, all of it in the task's own feature.</summary>
    public Func<AgentRequest, string>? TaskPlan { get; set; }

    /// <summary>The answer to where to fix features that don't pass together.</summary>
    public string Fix { get; set; } = """{"cause":"A program is missing: install it.","parts":[]}""";

    /// <summary>
    /// What it calls a task, given what the task is to do: by default, its first line. Null when it gives no name. It says so
    /// with the plan of a new task, and otherwise in its reply, when it is asked to.
    /// </summary>
    public Func<string, string?> Name { get; set; } = Words.TitleOf;

    /// <summary>The requests to describe files (not to plan).</summary>
    public List<AgentRequest> Describes => Requests.Where(r => r.Schema == Descriptions.AboutSchema).ToList();

    /// <summary>The description of a file, given whether it had one; null keeps the one it had.</summary>
    public Func<string, bool, string?> Describe { get; set; } = (path, had) => had ? null : $"What {path} is for.";

    /// <summary>Makes the runs fail with this message.</summary>
    public string? Error { get; set; }

    /// <summary>When set, the next runs don't finish until it does, as a real agent's take a while.</summary>
    public TaskCompletionSource? Hold { get; set; }

    public async Task<AgentResult> RunAsync(AgentRequest request, Action<AgentEvent> onEvent, CancellationToken cancel)
    {
        var result = await Answer(request, onEvent);
        if (Hold is { } hold) await Task.WhenAny(hold.Task, Task.Delay(Timeout.Infinite, cancel));
        return result;
    }

    private Task<AgentResult> Answer(AgentRequest request, Action<AgentEvent> onEvent)
    {
        Requests.Add(request);
        if (request.Schema == FeaturePlans.PlanSchema) return Task.FromResult(new AgentResult(null, Plans.TryDequeue(out var next) ? next : Plan, Error));
        // Where a new task's work goes. Told by what is asked: that feature may not be here.
        if (request is { Mode: AgentMode.ReadOnly, Schema: not null } && request.Prompt.Contains("started in the feature /", StringComparison.Ordinal))
        {
            var plan = TaskPlan?.Invoke(request) ?? """{"parts":[]}""";
            var task = request.Prompt.ReplaceLineEndings("\n").Split("started in the feature /", 2)[1].Split(":\n", 2)[1];
            if (plan.StartsWith("{\"parts\"", StringComparison.Ordinal) && Name(task) is { } name) plan = $"{{\"name\":{System.Text.Json.JsonSerializer.Serialize(name)},{plan[1..]}";
            return Task.FromResult(new AgentResult(null, plan, Error));
        }
        // What should change so that features pass together, told the same way.
        if (request.Schema?.Contains("\"cause\"", StringComparison.Ordinal) == true) return Task.FromResult(new AgentResult(null, Fix, Error));
        if (request.Schema == Descriptions.AboutSchema) return Task.FromResult(new AgentResult(null, Answer(request.Prompt), Error));
        var session = request.Session ?? "session-" + Prompts.Count;
        onEvent(new AgentEvent("session", session));
        At = request.Folder;
        string reply;
        try { reply = Work?.Invoke(request) ?? "Done."; }
        finally { At = null; }
        if (request.System?.Contains(TaskNames.Ask) == true && Name(request.Prompt) is { } called) reply = $"Task name: {called}\n\n{reply}";
        if (request.Mode == AgentMode.Edit)
        {
            onEvent(new AgentEvent("tool", "Edit index.html"));
            onEvent(new AgentEvent("text", reply));
        }
        return Task.FromResult(new AgentResult(session, reply, Error));
    }

    /// <summary>The JSON answer to a request to describe files: one entry per "- `path` (…): …" line of the prompt.</summary>
    private string Answer(string prompt)
    {
        var files = System.Text.RegularExpressions.Regex.Matches(prompt, @"^- `([^`]+)` \((created|changed)\): (.*)$", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(m => new { path = m.Groups[1].Value, about = Describe(m.Groups[1].Value, !m.Groups[3].Value.StartsWith("no description")) });
        return System.Text.Json.JsonSerializer.Serialize(new { files });
    }
}

/// <summary>
/// Opens the main window on a fresh workspace saved to a temporary file. With <c>seed</c>, it holds one solution
/// folder (a small web site, in a new ChangeGraph repository) with a feature "Banner" and two done tasks in it:
/// "Add a banner to the home page" (creates css/banner.css, edits index.html) and "Let visitors close the banner"
/// (creates js/banner.js, edits index.html). The first is picked, with index.html.
/// </summary>
public sealed class AppHarness : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "spaice.dev-tests", Guid.NewGuid().ToString("N"));

    public const string IndexHtml = """
        <!DOCTYPE html>
        <html>
        <head>
          <title>Shop</title>
          <link rel="stylesheet" href="css/site.css">
        </head>
        <body>
          <h1>Welcome</h1>
          <p>Fresh bread every morning.</p>
          <p>Open seven days a week.</p>
          <ul>
            <li>Sourdough</li>
            <li>Rye</li>
            <li>Baguette</li>
            <li>Brioche</li>
            <li>Focaccia</li>
            <li>Pretzels</li>
          </ul>
          <footer>12 Mill Lane</footer>
        </body>
        </html>

        """;

    /// <summary>Whether the agent is asked where a new task's work goes before it begins. Planning is a feature of its own that may not be here.</summary>
    public bool PlansTasks => Store.App.Get<Hooks>().Of<IStartsTasks>().Count > 0;

    public AppHarness(double width = 1700, double height = 960, bool seed = true, bool remote = false, Layout? layout = null)
    {
        Directory.CreateDirectory(_dir);
        DataFile = Path.Combine(_dir, "workspace.json");
        Folder = Path.Combine(_dir, "site");
        Directory.CreateDirectory(Folder);
        Write("index.html", IndexHtml);
        Write("css/site.css", "body {\n  font-family: sans-serif;\n  margin: 0;\n}\n\nh1 {\n  color: #333;\n}\n");
        Write("js/app.js", "function start() {\n  console.log('ready');\n}\n\nstart();\n");
        if (remote) Remote = BareRepository();

        Store = new Parts(DataFile, Agent, layout);
        App.Open = Store.App;
        if (seed) Seed();
        Window = new MainWindow { Width = width, Height = height };
        Window.Show();
        Pump();
    }

    public Parts Store { get; }

    public FakeAgent Agent { get; } = new();

    /// <summary>Where the store saves the workspace.</summary>
    public string DataFile { get; }

    /// <summary>The solution folder.</summary>
    public string Folder { get; }

    /// <summary>A local bare git repository standing in for the GitHub one, when asked for.</summary>
    public string? Remote { get; }

    public MainWindow Window { get; }

    public Project Project => Store.Data.D.Projects.Single();

    /// <summary>The root of the project's tree: "main", which holds the releases.</summary>
    public string RootNode => Tree.NodeId(Project.Id, "main");

    public string BannerNode => Tree.NodeId(Project.Id, "Banner");

    public WorkTask Banner => Store.Data.D.Tasks.Single(t => t.Title == "Add a banner to the home page");

    public WorkTask Close => Store.Data.D.Tasks.Single(t => t.Title == "Let visitors close the banner");

    /// <summary>Opens the folder as a project the way a user does, creating its repository.</summary>
    public void OpenProject()
    {
        Store.ProjectForms.BeginProjectForm("open");
        Store.ProjectForms.PForm!.Folder = Folder;
        if (Remote is not null) Store.ProjectForms.PForm.Remote = Remote;
        Store.ProjectForms.PForm.Commands = "dotnet run\nnpm start";
        Store.ProjectForms.SaveProjectForm();
        Store.ProjectForms.ChooseWay(Ways.NewFeatures);
        Wait(Store.ProjectForms.CreateProject(withPlan: false));
    }

    /// <summary>Adds a feature under the picked node, as the inline name box does.</summary>
    public void NewFeature(string name, string? parentNode = null)
    {
        Store.InlineNames.BeginEdit(new InlineEdit('n', true, Parent: parentNode ?? Store.Tree.RootOf(Project.Id)!.Id));
        Store.InlineNames.CommitEdit(name);
    }

    /// <summary>Sends a prompt; the fake agent runs <paramref name="work"/>, in which Write, Read and Delete act on the task's folder.</summary>
    public void Prompt(string text, Action work, string reply = "Done.")
    {
        Agent.Work = _ => { work(); return reply; };
        Wait(Store.Prompts.Send(text));
        Wait(Store.RepositoryNotes.Keeping);
    }

    public void Done(string taskId)
    {
        Wait(Store.Reopening.ToggleDone(taskId));
        Wait(Store.RepositoryNotes.Keeping);
    }

    /// <summary>Waits until the store is no longer busy (pushing, publishing, releasing), running the UI thread's jobs.</summary>
    public void WaitIdle()
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (Store.Notices.Busy is not null)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("The store's work did not finish in a minute.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Pump();
    }

    /// <summary>Waits until no agent is working, after a prompt sent with a click or a key.</summary>
    public void WaitForAgent()
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (Store.Activity.Running.Count > 0)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("The agent did not finish in a minute.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Pump();
    }

    /// <summary>Waits until a task marked as done with a click or a key is recorded.</summary>
    public void WaitForRecording()
    {
        Wait(Store.Activity.Saving);
        Pump();
    }

    /// <summary>
    /// Waits for the store's work, running the UI thread's jobs meanwhile: a push runs in the background and then
    /// carries on on the UI thread.
    /// </summary>
    public void Wait(Task work)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!work.IsCompleted)
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("The store's work did not finish in a minute.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        work.GetAwaiter().GetResult();
    }

    private void Seed()
    {
        OpenProject();
        NewFeature("Banner");
        Prompt("Add a banner to the home page", () =>
        {
            Write("css/banner.css", ".banner {\n  background: gold;\n  padding: 8px;\n}\n");
            Write("index.html", IndexHtml.Replace("  <h1>Welcome</h1>\n", "  <div class=\"banner\">Half price on Fridays</div>\n  <h1>Welcome</h1>\n")
                .Replace("  <link rel=\"stylesheet\" href=\"css/site.css\">\n", "  <link rel=\"stylesheet\" href=\"css/site.css\">\n  <link rel=\"stylesheet\" href=\"css/banner.css\">\n"));
        }, "Added a gold banner above the heading, styled in css/banner.css.");
        Done(Store.Data.U.Task!);
        Store.Navigation.ClearTask();
        Prompt("Let visitors close the banner", () =>
        {
            Write("js/banner.js", "document.querySelector('.banner button')\n  .addEventListener('click', e => e.target.parentElement.remove());\n");
            Write("index.html", Read("index.html").Replace("Half price on Fridays</div>", "Half price on Fridays <button>×</button></div>")
                .Replace("</body>", "  <script src=\"js/banner.js\"></script>\n</body>"));
        }, "Added a close button and js/banner.js to remove the banner.");
        Done(Store.Data.U.Task!);
        Store.Navigation.SelectTask(Banner.Id);
        Store.Navigation.SelectFile("index.html");
    }

    /// <summary>The folder files are written to and read from: the solution's, or, while the fake agent works, the one it works in.</summary>
    private string At => Agent.At ?? Folder;

    /// <summary>The folder a task works in.</summary>
    public string FolderOf(WorkTask t) => Store.TaskFolders.WorkFolder(t);

    public void Write(string path, string text)
    {
        var full = Path.Combine(At, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text.Replace("\r\n", "\n"));
    }

    public string Read(string path) => File.ReadAllText(Path.Combine(At, path));

    public void Delete(string path) => File.Delete(Path.Combine(At, path));

    /// <summary>Moves a task's start, messages and recordings back by some days, for the period filter.</summary>
    public void Backdate(WorkTask t, int days)
    {
        var by = days * Words.Day;
        t.Time -= by;
        foreach (var m in t.Messages) m.Time -= by;
        foreach (var r in t.Recordings) r.Time -= by;
        Store.Data.Commit();
        Pump();
    }

    /// <summary>Runs git in a folder and returns what it printed.</summary>
    public static string Git(string dir, params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return output;
    }

    private string BareRepository()
    {
        var bare = Path.Combine(_dir, "remote.git");
        Directory.CreateDirectory(bare);
        Git(bare, "init", "--bare", "--quiet");
        return bare;
    }

    /// <summary>
    /// Scrolls the row of blades back to its start: the app opens scrolled to the deepest blade with something picked,
    /// which can leave the first blades partly off screen.
    /// </summary>
    public void ScrollBladesToStart()
    {
        var row = All<ScrollViewer>().Single(v => v.Content is spaice.dev.App.Controls.BladeRow);
        row.Offset = default;
        Pump();
    }

    /// <summary>Adds /Checkout, linked to /Banner as a task's plan does, with some css of its own.</summary>
    public string UsingBanner()
    {
        NewFeature("Checkout", RootNode);
        var checkout = Tree.NodeId(Project.Id, "Checkout");
        Store.Solutions.Sol(Project.Id)!.Link("Checkout", ["Banner"]);
        Store.Navigation.SelectNode(checkout);
        this.Prompt("Make checkout blue", () => Write("css/checkout.css", ".checkout { background: navy; }\n"));
        Done(Store.Data.U.Task!);
        _ = Store.TaskBook.Task(Store.Data.U.Task)!.Recordings.Single();
        return checkout;
    }

    /// <summary>Lets Blazonia render, Avalonia lay out, and posted work run.</summary>
    public void Pump(int rounds = 6)
    {
        for (var i = 0; i < rounds; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    public IEnumerable<T> All<T>() where T : Visual => Window.GetVisualDescendants().OfType<T>();

    /// <summary>The Chat blade's prompt, or, with "Tasks", the one under the tasks; null when that chat is folded.</summary>
    public TextBox? Prompt(string blade = "Chat")
        => All<TextBox>().SingleOrDefault(t => t.Classes.Contains("chat-in") && t.GetVisualAncestors().OfType<Border>()
            .Any(b => b.Classes.Contains("blade") && b.GetVisualDescendants().OfType<TextBlock>().First(x => x.Classes.Contains("title")).Text == blade));

    public IEnumerable<TextBlock> Texts(string text) => All<TextBlock>().Where(t => t.Text == text);

    /// <summary>The first button labelled <paramref name="text"/>; of a button inside another (History's "Open task"), the inner one.</summary>
    public Button ButtonWithText(string text)
    {
        bool Labelled(Button b) => b.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text) || b.Content as string == text;
        return All<Button>().First(b => Labelled(b) && !b.GetVisualDescendants().OfType<Button>().Any(Labelled));
    }

    /// <summary>The message bar's colours as drawn, with the theme colours a good and a bad message should have.</summary>
    public (Avalonia.Media.Color Back, Avalonia.Media.Color Ink) MessageColours()
    {
        Pump();
        var bar = All<Border>().Single(b => b.Classes.Contains("problem") && b.IsEffectivelyVisible);
        var text = bar.GetVisualDescendants().OfType<TextBlock>().First(t => !string.IsNullOrEmpty(t.Text));
        return (((Avalonia.Media.ISolidColorBrush)bar.Background!).Color, ((Avalonia.Media.ISolidColorBrush)text.Foreground!).Color);
    }

    public Avalonia.Media.Color Theme(string key)
        => Window.TryFindResource(key, Window.ActualThemeVariant, out var v) ? v switch
        {
            Avalonia.Media.Color c => c,
            Avalonia.Media.ISolidColorBrush b => b.Color,
            _ => throw new InvalidOperationException(key),
        } : throw new InvalidOperationException(key);

    /// <summary>The button (or toggle) with this accessible name, for the ones that show only an icon.</summary>
    public Button Named(string name)
        => All<Button>().Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == name);

    public void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump();
    }

    /// <summary>Clicks the middle of a control with the mouse, as a user does.</summary>
    public void MouseClick(Control control)
    {
        var at = control.TranslatePoint(new Avalonia.Point(control.Bounds.Width / 2, control.Bounds.Height / 2), Window)
                 ?? throw new InvalidOperationException("The control isn't in the window.");
        Window.MouseDown(at, Avalonia.Input.MouseButton.Left);
        Window.MouseUp(at, Avalonia.Input.MouseButton.Left);
        Pump();
    }

    public void PressKey(Avalonia.Input.Key key, Avalonia.Input.PhysicalKey physical, Avalonia.Input.RawInputModifiers modifiers = Avalonia.Input.RawInputModifiers.None)
    {
        Window.KeyPress(key, modifiers, physical, null);
        Window.KeyRelease(key, modifiers, physical, null);
        Pump();
    }

    /// <summary>Saves what the window shows, when SCREENSHOT_DIR is set.</summary>
    public void Screenshot(string name)
    {
        Pump();
        var dir = Environment.GetEnvironmentVariable("SCREENSHOT_DIR");
        if (string.IsNullOrEmpty(dir)) return;
        Directory.CreateDirectory(dir);
        using var frame = Window.CaptureRenderedFrame();
        frame?.Save(Path.Combine(dir, name + ".png"));
    }

    public void Dispose()
    {
        Window.Close();
        Pump();
        // It stops an agent that is still at work first. What it draws until then needs the files.
        for (var until = DateTime.UtcNow.AddSeconds(20); Window.IsVisible && DateTime.UtcNow < until; Thread.Sleep(5)) Pump(1);
        try { DeleteTree(_dir); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes a folder, read-only files (git's objects) included.</summary>
    private static void DeleteTree(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, recursive: true);
    }
}

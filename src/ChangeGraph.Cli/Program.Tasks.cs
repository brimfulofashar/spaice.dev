using System.Text;
using VersionControl.Engine;
using VersionControl.Model;
using VersionControl.Storage;

namespace ChangeGraph.Cli;

// Tasks, conversations, descriptions and what files are for.
public static partial class Program
{
    private static int Tasks(Repository repo, Args a, string cwd, TextWriter o)
    {
        var author = a.Option("--author");
        switch (a.Positional(1))
        {
            case "new":
            {
                var n = repo.TaskNew(a.Required(2, "title"), a.Option("-m", "--message"), a.Option("--link"), author);
                o.WriteLine($"Task {Ids.Short(n.Id)}: {n.Title}");
                o.WriteLine($"  recordings of '/{repo.Head}' are for it from now on; 'cg task stop' ends that");
                return 0;
            }
            case "list" or null:
            {
                var tasks = repo.Tasks();
                if (tasks.Count == 0) { o.WriteLine("No tasks yet: cg task new <title>"); return 0; }
                var work = repo.Descriptions().Values.Where(d => d.Task != null).ToLookup(d => d.Task!);
                foreach (var (id, t) in tasks.OrderBy(t => t.Value.Time))
                    o.WriteLine($"{(repo.CurrentTask == id ? "*" : " ")} {Ids.Short(id)}  {t.Title}{(t.Link != null ? $"  [{t.Link}]" : "")}  {(t.RejectedIn != null ? $"rejected in /{t.RejectedIn}" : work[id].Count() + " recording(s)")}");
                return 0;
            }
            case "show":
            {
                var r = repo.TaskOf(a.Required(2, "task"));
                o.WriteLine($"task {r.Id}  \"{r.Task.Title}\"");
                o.WriteLine($"  {r.Task.Time.ToLocalTime():yyyy-MM-dd HH:mm}  {r.Task.Author}{(r.Task.Link != null ? "  " + r.Task.Link : "")}");
                if (r.Task.RejectedIn != null) o.WriteLine($"  rejected in /{r.Task.RejectedIn}: nothing was recorded for it");
                Lines(r.Task.Text, "  ", o);
                if (r.CurrentIn.Count > 0) o.WriteLine($"  recordings are for it in {string.Join(", ", r.CurrentIn.Select(f => "/" + f))}");
                foreach (var w in r.Work)
                {
                    o.WriteLine($"* {Ids.Short(w.Group)}  {w.Time.ToLocalTime():yyyy-MM-dd HH:mm}  {w.Author}  \"{w.Intent}\"  [{(w.Feature != null ? "/" + w.Feature : "in no feature any more")}]");
                    if (w.About?.Text.Length > 0) Lines(w.About.Text + By(w.About), "    ", o);
                    foreach (var f in w.Files) o.WriteLine($"    file {f}");
                }
                foreach (var t in r.Talks)
                    o.WriteLine($"  conversation {Ids.Short(t.Note.Id)}  {t.Note.Title}{By(t.Note)}  {Math.Max(1, (t.Note.Size ?? 0) / 1024):N0} KB{(t.Shared ? "" : "  only on this computer")}");
                return 0;
            }
            case "start":
            {
                var id = repo.TaskStart(a.Required(2, "task"))!;
                o.WriteLine($"Recordings of '/{repo.Head}' are for {Ids.Short(id)} now: {repo.Tasks()[id].Title}");
                return 0;
            }
            case "stop":
                repo.TaskStart(null);
                o.WriteLine($"Recordings of '/{repo.Head}' are for no task now.");
                return 0;
            case "edit":
            {
                var n = repo.TaskEdit(a.Required(2, "task"), a.Option("--title"), a.Option("-m", "--message"), a.Option("--link"), author);
                o.WriteLine($"Task {Ids.Short(n.Edits!)}: {n.Title}");
                return 0;
            }
            case "talk":
            {
                var (task, file) = (a.Required(2, "task"), a.Required(3, "file"));
                if (file == "-" && !Console.IsInputRedirected) throw new CgException("Nothing is piped in");
                var path = Path.GetFullPath(file, cwd);
                if (file != "-" && !File.Exists(path)) throw new CgException($"There is no file '{file}'");
                string text;
                using (var from = file == "-" ? new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false, true)) : new StreamReader(path, new UTF8Encoding(false, true)))
                    try { text = from.ReadToEnd(); }
                    catch (DecoderFallbackException) { throw new CgException($"'{file}' is not a text file (UTF-8)"); }
                var n = repo.TaskSay(task, a.Option("--name") ?? (file == "-" ? "conversation" : Path.GetFileName(path)), text, a.Option("--by"), a.Flag("--share"), author);
                o.WriteLine($"Kept as {Ids.Short(n.Id)}: {n.Title}");
                o.WriteLine(a.Flag("--share") ? "  your next 'cg push' gives it to everyone who can read the repository" : $"  only on this computer; 'cg task share {Ids.Short(n.Id)}' gives it to others");
                return 0;
            }
            case "read":
                o.Write(repo.TaskRead(a.Required(2, "conversation")).Text.TrimEnd('\n') + "\n");
                return 0;
            case "share":
            {
                var n = repo.TaskShare(a.Required(2, "conversation"));
                o.WriteLine($"Your next 'cg push' gives {n.Title} to everyone who can read the repository; 'cg op undo' before that takes it back.");
                return 0;
            }
            case "help" or "-h" or "--help": o.Write(Help.For("task")); return 0;
            default: throw Help.Usage("task", a.Positional(1));
        }
    }

    private static int Purpose(Repository repo, Args a, TextWriter o)
    {
        var file = a.Positional(1);
        if (a.Option("-m", "--message") is { } text)
        {
            var n = repo.SetPurpose(file ?? throw new CgException("Say which file: cg purpose <file> -m <text>"), text, a.Option("--by"), a.Option("--author"));
            o.WriteLine($"{n.Title}: noted.");
            return 0;
        }
        var all = repo.Purposes(file);
        if (file != null)
        {
            var (path, n, since) = all[0];
            if (n == null) { o.WriteLine($"{path}: nobody has said what it is for. cg purpose {path} -m <text>"); return 0; }
            o.WriteLine($"{path}  ({n.Author}, {n.Time.ToLocalTime():yyyy-MM-dd}{(n.By != null ? ", by " + n.By : "")}{(since > 0 ? $"; {since} recording(s) have changed the file since" : "")})");
            Lines(n.Text, "  ", o);
            return 0;
        }
        var missing = all.Count(p => p.Purpose == null);
        if (a.Flag("--missing")) { foreach (var p in all.Where(p => p.Purpose == null)) o.WriteLine(p.Path); return 0; }
        foreach (var p in all.Where(p => p.Purpose != null)) o.WriteLine($"{p.Path}: {First(p.Purpose!.Text)}{(p.Since > 0 ? $"  (changed {p.Since} time(s) since)" : "")}");
        if (missing > 0) o.WriteLine($"{missing} of {all.Count} file(s) have none: cg purpose --missing");
        return 0;
    }

    /// <summary>What was said about a recording.</summary>
    private static void About(Repository repo, Note n, string margin, TextWriter o, bool whole = false, Dictionary<string, Note>? tasks = null)
    {
        if (n.Task != null) o.WriteLine($"{margin}task: {Ids.Short(n.Task)}  \"{(tasks ?? repo.Tasks()).GetValueOrDefault(n.Task)?.Title ?? "?"}\"");
        if (n.Text.Length == 0) return;
        if (!whole) o.WriteLine($"{margin}about: {First(n.Text)}");
        else { o.WriteLine($"{margin}about:{By(n)}"); Lines(n.Text, margin + "  ", o); }
    }

    private static string By(Note n) => n.By != null ? $" (by {n.By})" : "";
    private static string First(string text) => text.Split('\n')[0].Trim() is var line && line.Length > 160 ? line[..157] + "..." : line + (text.Trim().Contains('\n') ? " ..." : "");
    private static void Lines(string text, string margin, TextWriter o) { if (text.Length > 0) foreach (var line in text.Split('\n')) o.WriteLine((margin + line.TrimEnd()).TrimEnd()); }
}

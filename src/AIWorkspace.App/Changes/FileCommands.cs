using AIWorkspace.App.Base;
using AIWorkspace.App.Frame;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Changes;

/// <summary>The commands for changes, their history and the days shown.</summary>
[Part]
public sealed class FileCommands(AppData data, Solutions solutions, Tree tree, TaskBook book, CommandLog log, FeatureMap map, Period period, TaskFolders folders,
    TaskChanges changes, Blades blades, Navigation go) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(150, "period", "[all | today | <n>d | <day>[..<day>]]", "Show only the work of some days (the Period slider)", CmdPeriod, _ => ["all", "today", "yesterday", "7d", "30d"]),
        new(300, "log", "[file | number]", "List the files the task changed; with a file, its versions", CmdLog, Changed),
        new(310, "files", "[list | tree]", "Show the changed files as a list, or the whole solution as a tree", CmdFiles, _ => ["list", "tree"]),
        new(320, "diff", "[file | number]", "Show a file's history and diff in the Changes blade", CmdDiff, Changed),
        new(330, "version", "[<number> [open]]", "List the picked file's versions, pick one, or open the task that made it", CmdVersion),
        new(340, "compare", "[before | <number>]", "Compare the picked version with the one before it, or another one", CmdCompare, _ => ["before"]),
        new(350, "diffview", "[inline | side | whole | changes]", "Draw the diff in one column or two, the whole file or just the changes", CmdDiffView, _ => ["inline", "side", "whole", "changes"]),
        new(360, "why", "[file | number]", "Say why the picked version of a file changed", CmdWhy, Changed),
    ];

    private IEnumerable<string> Changed(string typed) => changes.Changes()?.Rows.Select(r => r.Path) ?? [];

    private List<string> _listedVersions = [];

    // ---------- the period ----------

    private Task CmdPeriod(string args)
    {
        if (data.U.Project is not { } pid || period.SpanOf(pid) is not { } span) { log.Err("Pick a project with some work in it first."); return Done; }
        var a = args.Trim();
        if (a.Length == 0)
        {
            var (from, to) = period.PeriodDays(span);
            log.Out(!period.Filtering ? "All time. /period <from>..<to>, /period 7d or /period today narrows it."
                : $"{FormatDay(DayStart(span.Start, from))} – {FormatDay(DayStart(span.Start, to))}. /period all shows every day.");
            return Done;
        }
        if (a.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            period.ClearPeriod();
            log.Out("All time.");
            return Done;
        }
        long first, last;
        var today = DayStart(Now);
        if (a.Length > 1 && a.EndsWith('d') && int.TryParse(a[..^1], out var days) && days > 0)
        {
            first = DayStart(today, -(days - 1));
            last = today;
        }
        else
        {
            var range = a.Split(["..", " to "], 2, StringSplitOptions.TrimEntries);
            if (ParseDay(range[0]) is not { } f) { log.Err($"“{range[0]}” isn't a day: try today, yesterday, 18 Dec or 2026-12-18."); return Done; }
            long? l = range.Length > 1 ? ParseDay(range[1]) : f;
            if (l is null) { log.Err($"“{range[1]}” isn't a day: try today, yesterday, 18 Dec or 2026-12-18."); return Done; }
            (first, last) = f <= l ? (f, l.Value) : (l.Value, f);
        }
        data.U.Range[pid] = [first <= span.Start ? null : first, last >= today ? null : DayStart(last, 1) - 1];
        data.Commit();
        log.Out($"{FormatDay(first)} – {FormatDay(last)}" + (period.Filtering ? "" : " (that's all of it)"));
        return Done;
    }

    // ---------- files, versions and the diff ----------

    private Task CmdFiles(string args)
    {
        var a = args.Trim().ToLowerInvariant();
        if (a is not ("list" or "tree")) { log.Out($"Files shown as a {data.U.FilesView}: /files list or /files tree."); return Done; }
        blades.SetFilesView(a);
        return Done;
    }

    /// <summary>The picked file's versions, newest first, as /log lists them; remembered for /version and /compare.</summary>
    private HistoryView? Versions(out string? error)
    {
        error = null;
        if (data.U.File is null) { error = "Pick a file first: /log lists the task's files, /diff <file> picks one."; return null; }
        if (changes.History() is not { } h || h.Shown.Count == 0) { error = $"{data.U.File} has no versions yet."; return null; }
        _listedVersions = h.Shown.Select(v => v.Id).ToList();
        return h;
    }

    private Task CmdVersion(string args)
    {
        var (n, rest) = Word(args);
        if (Versions(out var error) is not { } h) { log.Err(error!); return Done; }
        if (n.Length == 0) { log.Out(VersionList(h)); return Done; }
        if (!int.TryParse(n, out var i) || i < 1 || i > h.Shown.Count) { log.Err($"/version <1–{h.Shown.Count}> [open]. " + VersionList(h)); return Done; }
        var v = h.Shown[i - 1];
        if (rest.Equals("open", StringComparison.OrdinalIgnoreCase))
        {
            if (v.Task is null) { log.Err("That version wasn't made by a task here."); return Done; }
            go.OpenVersion(v.Id);
        }
        else go.SelectVersion(v.Id);
        return Done;
    }

    private string VersionList(HistoryView h)
        => (data.U.File ?? "") + "\n" + string.Join("\n", h.Shown.Select((v, i) => $"{(i == h.Selected ? "›" : " ")}{i + 1,3} {v.Act} {changes.NameOf(v)}  ·  {changes.DetailOf(v)}"));

    private Task CmdCompare(string args)
    {
        var a = args.Trim().ToLowerInvariant();
        if (Versions(out var error) is not { } h) { log.Err(error!); return Done; }
        if (a is "" or "before") { go.SetCompare(null); return Done; }
        if (!int.TryParse(a, out var i) || i < 1 || i > h.Shown.Count) { log.Err($"/compare before, or /compare <1–{h.Shown.Count}>. " + VersionList(h)); return Done; }
        if (i - 1 == h.Selected) { log.Err("That's the version being shown: compare it with another one."); return Done; }
        go.SetCompare(h.Shown[i - 1].Id);
        return Done;
    }

    private Task CmdDiffView(string args)
    {
        switch (args.Trim().ToLowerInvariant())
        {
            case "inline": blades.SetInlineDiff(true); break;
            case "side": blades.SetInlineDiff(false); break;
            case "whole": blades.SetWholeFile(true); break;
            case "changes": blades.SetWholeFile(false); break;
            default:
                log.Out($"The diff is {(data.U.InlineDiff ? "inline" : "side by side")}, showing {(data.U.WholeFile ? "the whole file" : "the changes")}: /diffview inline | side | whole | changes");
                break;
        }
        return Done;
    }
    private List<string> _listedFiles = [];

    private Task CmdLog(string args)
    {
        if (book.Task(data.U.Task) is null && tree.Node(data.U.Node) is null) { log.Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length == 0 && book.Task(data.U.Task) is null && tree.Node(data.U.Node) is { } n)
        {
            var files = map.FilesUnder(n);
            _listedFiles = files.Select(f => f.Path).ToList();
            log.Out(files.Count == 0 ? (n.IsTrunk ? "Every file belongs to a feature." : $"No files belong to /{n.Feature} yet.")
                : (n.IsTrunk ? "Files that belong to no feature:\n" : "")
                  + string.Join("\n", files.Take(200).Select((f, i) => $"{i + 1,3} {f.Act ?? " "} {f.Path}" + (f.Feature != n.Feature ? $"   /{f.Feature}" : "")))
                  + (files.Count > 200 ? $"\nand {files.Count - 200} more" : ""));
            return Done;
        }
        if (args.Trim().Length == 0)
        {
            var rows = changes.Changes()?.Rows ?? [];
            _listedFiles = rows.Select(r => r.Path).ToList();
            log.Out(rows.Count == 0 ? "This task hasn't changed any files yet."
                : string.Join("\n", rows.Select((r, i) => $"{i + 1,3} {r.Act} {r.Path}" + (!r.Pending ? "" : book.Task(r.Task) is { Rejected: true } ? "   (rejected)" : "   (not recorded yet)"))));
            return Done;
        }
        if (FileArg(args) is not { } path) return Done;
        if (data.U.File != path) go.SelectFile(path);
        if (Versions(out var none) is not { } h) { log.Out(none!); return Done; }
        log.Out(VersionList(h) + "\n/version <number> picks one; /compare <number> compares with it.");
        return Done;
    }

    private Task CmdDiff(string args)
    {
        if (book.Task(data.U.Task) is null && tree.Node(data.U.Node) is null) { log.Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length > 0)
        {
            if (FileArg(args) is not { } path) return Done;
            if (data.U.File != path) go.SelectFile(path);
        }
        if (data.U.File is not { } file || changes.History() is not { } h || h.Selected < 0 || h.Selected >= h.Shown.Count)
        {
            log.Err("Pick a file: /log lists them, /diff <file or number> shows one.");
            return Done;
        }
        var v = h.Shown[h.Selected];
        var (before, after) = changes.TextsOf(v);
        var (added, removed) = TaskChanges.LineStat(before, after);
        log.Out($"{file}: +{added} −{removed} · {changes.NameOf(v)}");
        if (TaskChanges.UnifiedDiff(before, after) is { Length: > 0 } diff) log.Add("diff", diff);
        blades.ShowBlade(Blade.Changes);
        return Done;
    }

    private Task CmdWhy(string args)
    {
        if (book.Task(data.U.Task) is null && tree.Node(data.U.Node) is null) { log.Err("Pick a feature or open a task first: /ls lists them, /task <number> opens one."); return Done; }
        if (args.Trim().Length > 0)
        {
            if (FileArg(args) is not { } path) return Done;
            if (data.U.File != path) go.SelectFile(path);
        }
        if (changes.History() is not { } h || h.Selected < 0 || h.Selected >= h.Shown.Count) { log.Err("Pick a file: /log lists them."); return Done; }
        var why = changes.WhyOf(h.Shown[h.Selected]);
        log.Out(why.Length == 0 ? "No reason was recorded." : why.Replace("**", "").Replace("## ", "").Replace("*", ""));
        return Done;
    }

    /// <summary>A file named by number (from the last /log), by path, or by the end of its path.</summary>
    private string? FileArg(string args)
    {
        var a = args.Trim().Replace('\\', '/');
        var rows = (book.Task(data.U.Task) is null && tree.Node(data.U.Node) is { } n ? map.FilesUnder(n).Select(f => f.Path) : changes.Changes()?.Rows.Select(r => r.Path))?.ToList() ?? [];
        if (int.TryParse(a, out var i))
        {
            var list = _listedFiles.Count > 0 ? _listedFiles : rows;
            if (i >= 1 && i <= list.Count) return list[i - 1];
            log.Err($"There's no file {i} in the last /log.");
            return null;
        }
        var found = rows.FirstOrDefault(r => r.Equals(a, StringComparison.OrdinalIgnoreCase))
                    ?? rows.FirstOrDefault(r => r.EndsWith("/" + a, StringComparison.OrdinalIgnoreCase));
        if (found is not null) return found;
        if (solutions.Proj(data.U.Project) is { } p && File.Exists(Path.Combine(book.Task(data.U.Task) is { } its ? folders.WorkFolder(its) : p.Folder, a))) return a;
        log.Err($"There's no file “{a}” here. /log lists the files.");
        return null;
    }
}

using System.Text;
using AIWorkspace.App.Agents;
using AIWorkspace.App.Base;
using AIWorkspace.App.Changes;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Trouble;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Features;

/// <summary>What an agent is told of the feature it works in: what it is for, its files, what it uses, and the work already recorded.</summary>
[Part]
public sealed class FeatureBrief(AppData data, Solutions solutions, Tree tree, TaskBook book, TaskChanges changes) : IBriefs
{
    /// <summary>Work that was recorded, as an agent is told of it.</summary>
    private sealed record Finished(string Feature, string Title, string Reply, List<string> Groups);

    public IEnumerable<BriefSection> Brief(WorkTask t, string? copy)
    {
        if (solutions.Proj(t.Project) is not { } p) return [];
        var feature = t.Feature;
        var s = solutions.Sol(p.Id);
        var segments = feature.Split('/');
        var chain = Enumerable.Range(1, segments.Length).Select(n => string.Join('/', segments[..n])).ToHashSet();
        var recorded = data.D.Tasks.Where(x => x.Recordings.Count > 0 && x.Project == p.Id).OrderByDescending(x => x.Recordings[^1].Time).ToList();
        var done = recorded.Where(x => x.Id != t.Id && chain.Contains(x.Feature)).Select(Told).ToList();
        var sections = new List<BriefSection> { Purposes(t), Notes(p, feature), Originals(p, feature), Near(p, feature) };
        if (s is null) return sections;
        var about = FilesFor(s, feature, recorded.Where(x => chain.Contains(x.Feature)));
        sections.Add(new(30, _ => done.Count > 0 || about.Value.Count > 0
            ? "What is already there is described below. Start from that instead of exploring the solution again; open a file only when you need its details." : null));
        if (copy is not null) sections.Add(Copy(s, feature, book.AskedOf(t), copy));
        sections.Add(Used(t, s, recorded));
        // At most half of what is left: the other half is for the work.
        sections.Add(new(110, room => about.Value.Count == 0 ? null
            : Fitting("What the feature's files are for:", about.Value.Select(x => $"- {x.Path}: {OneLine(x.Text, 300)}"), room / 2, n => $"- and {Plural(n, "more file")} with a description.")));
        sections.Add(new(120, room => Done(s, done, room)));
        return sections;
    }

    private static Finished Told(WorkTask x) => new(x.Feature, x.Title, x.Recordings[^1].Reply ?? "", x.Recordings.Select(r => r.Group).ToList());

    private static string Some(List<string> files) => string.Join(", ", files.Take(20)) + (files.Count > 20 ? $" and {files.Count - 20} more" : "");

    /// <summary>A heading, and as many lines under it as fit.</summary>
    private static string Fitting(string heading, IEnumerable<string> lines, int room, Func<int, string> more)
    {
        var sb = new StringBuilder().AppendLine(heading);
        AppendFitting(sb, lines, room, more);
        return sb.ToString();
    }

    private static BriefSection Copy(Solution s, string feature, IReadOnlyCollection<string> brought, string copy)
        => new(40, _ => $"The code of the features this one uses ({string.Join(", ", Safely(() => FeatureMap.AllUses(s, feature), []).Union(brought).Select(f => "/" + f))}) is not in the folder you work in. " +
                        $"A copy of the solution with all of it is in {copy}: read it there for the names, paths and types to use, as they are there. " +
                        "Don't change anything in that copy, and don't copy its files or stand-ins for them into this folder: they are put together when the solution is released. " +
                        "So this folder may not build on its own, and that is expected.");

    private BriefSection Purposes(WorkTask t)
    {
        var purposes = tree.Chain(t.Node).Select(n => (n.Feature, Purpose: tree.PurposeOf(n))).Where(x => x.Purpose is not null).ToList();
        return new(50, _ => purposes.Count == 0 ? null
            : "What the feature and the features it builds on are for:\n" + string.Join('\n', purposes.Select(x => $"- /{x.Feature}: {OneLine(x.Purpose!, 600)}")));
    }

    private static BriefSection Notes(Project p, string feature)
    {
        var notes = Roles.NotesFor(p, feature);
        return new(60, _ => notes.Count == 0 ? null
            : Fitting("Notes from earlier work, for whoever works here:", notes.Select(x => "- " + (x.Feature == feature ? "" : $"(/{x.Feature}) ") + x.Note), 2_500, n => $"- and {Plural(n, "older note")}."));
    }

    private static BriefSection Originals(Project p, string feature)
    {
        var files = p.Files.GetValueOrDefault(feature, []).ToList();
        return new(80, _ => files.Count == 0 ? null
            : Fitting("The solution's original code that belongs to this feature: look here first, and elsewhere only when this isn't enough.", files.Select(x => "- " + x), 3_000, n => $"- and {Plural(n, "more")}."));
    }

    private static BriefSection Near(Project p, string feature)
    {
        var near = p.Links.GetValueOrDefault(feature, []).Select(u => (Feature: u, Files: p.Files.GetValueOrDefault(u, []).ToList())).Where(x => x.Files.Count > 0).ToList();
        return new(90, _ => near.Count == 0 ? null
            : Fitting("That code uses the original code of these features, which is in your folder too:", near.Select(x => $"- /{x.Feature}: {Some(x.Files)}"), 2_000, n => $"- and {Plural(n, "more feature")}."));
    }

    private BriefSection Used(WorkTask t, Solution s, List<WorkTask> recorded)
    {
        var used = t.Uses.Select(u => (Feature: u, Built: recorded.Where(x => x.Feature == u).Select(Told).ToList())).ToList();
        var rejected = book.RejectedParts(t).Select(x => x.Feature).ToHashSet(StringComparer.Ordinal);
        return new(100, _ =>
        {
            // A feature that was to be made by a part the user rejected has nothing to build on.
            var there = used.Where(x => !rejected.Contains(x.Feature) || x.Built.Count > 0 || !Safely(() => s.OwnFiles(x.Feature).Count == 0, false)).ToList();
            return there.Count == 0 ? null : Fitting("This feature uses the features below: build on their work rather than writing your own.", there.Select(x =>
            {
                var files = Safely(() => s.ActsOf(x.Built.SelectMany(b => b.Groups).SelectMany(s.Group)).Keys.ToList(), []);
                return $"- /{x.Feature}" + (x.Built.Count > 0 ? ": " + OneLine(string.Join(" ", x.Built.Select(b => $"“{b.Title}”. {OneLine(b.Reply, 300)}")), 1_200) : "")
                       + (files.Count > 0 ? $" Files: {Some(files)}." : "");
            }), 4_000, n => $"- and {Plural(n, "more feature")}.");
        });
    }

    /// <summary>What is said of the feature's files. Those described last come first, so that they are the ones that fit.</summary>
    private Lazy<List<(string Path, string Text)>> FilesFor(Solution s, string feature, IEnumerable<WorkTask> near)
    {
        var said = changes.SaidHere();
        var lately = near.SelectMany(x => x.Recordings).OrderByDescending(r => r.Time).SelectMany(r => r.About.Keys)
            .Distinct(StringComparer.Ordinal).Select((path, i) => (path, i)).ToDictionary(x => x.path, x => x.i, StringComparer.Ordinal);
        return new(() => Safely(() =>
        {
            // Only the files something was said about: a large project has thousands of others.
            var described = s.DescribedFiles().Concat(said.Values.SelectMany(x => x.About.Keys)).ToHashSet(StringComparer.Ordinal);
            if (described.Count == 0) return [];
            var set = s.SetOf(feature);
            return s.FilesOf(feature).Where(described.Contains).Select(path => (Path: path, Text: TaskChanges.AboutIn(s, set, path, said)!)).Where(x => x.Text is not null)
                .OrderBy(x => lately.GetValueOrDefault(x.Path, int.MaxValue)).ToList();
        }, []));
    }

    /// <summary>The newest work in full; then, so that more of it fits, the titles only.</summary>
    private static string? Done(Solution s, List<Finished> done, int room)
    {
        if (done.Count == 0) return null;
        var sb = new StringBuilder().AppendLine("Work already recorded in this feature and the features it builds on, newest first:");
        var titles = done.Select(x => $"- /{x.Feature}: “{x.Title}”.").ToList();
        room -= sb.Length + Environment.NewLine.Length;
        var older = titles.Sum(x => x.Length + Environment.NewLine.Length);
        var (full, used) = (0, 0);
        for (; full < done.Count; full++)
        {
            var x = done[full];
            var acts = Safely(() => s.ActsOf(x.Groups.SelectMany(s.Group)), []);
            var line = $"{titles[full]} {OneLine(x.Reply, 300)}"
                       + (acts.Count > 0 ? $" Files: {Some(acts.Select(a => $"{a.Key} ({(a.Value == "A" ? "created" : a.Value == "D" ? "deleted" : "changed")})").ToList())}." : "");
            older -= titles[full].Length + Environment.NewLine.Length;
            used += line.Length + Environment.NewLine.Length;
            if (used + Math.Min(older, room * 2 / 5) > room) break;
            sb.AppendLine(line);
        }
        AppendFitting(sb, titles.Skip(full), room - Math.Min(used, room), n => $"- and {Plural(n, "older task")}.");
        return sb.ToString();
    }
}

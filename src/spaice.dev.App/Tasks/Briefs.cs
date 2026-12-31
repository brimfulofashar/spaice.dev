using System.Text;
using spaice.dev.App.Base;
using spaice.dev.App.Model;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.App.Tasks;

/// <summary>
/// What goes with every prompt of a task (added to the agent's system prompt), so it starts from what is known instead of
/// exploring the solution again. The parts of spaice each tell what they know: see <see cref="IBriefs"/>.
/// </summary>
[Part]
public sealed class Briefs(TaskBook book, Hooks hooks) : IBriefs
{
    /// <summary>How long a brief may be: some agents get it on their command line.</summary>
    public const int BriefLimit = 16_000;

    /// <param name="copy">Where the feature is together with everything it uses, for the agent to read.</param>
    public string Brief(WorkTask t, string? copy = null) => PrepareBrief(t, copy)();

    /// <summary>
    /// The <see cref="Brief(WorkTask, string?)"/> in two steps: what the app itself knows is taken now, on the window's
    /// thread, and what is returned may run on another.
    /// </summary>
    public Func<string> PrepareBrief(WorkTask t, string? copy)
    {
        var sections = hooks.Of<IBriefs>().SelectMany(x => x.Brief(t, copy)).OrderBy(x => x.At).ToList();
        return () =>
        {
            var sb = new StringBuilder();
            foreach (var x in sections)
            {
                if (x.Text(BriefLimit - sb.Length)?.TrimEnd() is not { Length: > 0 } text) continue;
                if (sb.Length > 0 && !x.GoesOn) sb.AppendLine();
                sb.AppendLine(text);
            }
            var brief = sb.ToString().TrimEnd();
            return brief.Length <= BriefLimit ? brief : brief[..BriefLimit];
        };
    }

    IEnumerable<BriefSection> IBriefs.Brief(WorkTask t, string? copy)
    {
        var (about, name) = (About(t), t.Unnamed ? TaskNames.Ask : null);
        return [new(0, _ => about), new(1, _ => name), new(10, _ => Rules.LayoutRule), new(20, _ => "Keep replies short: a sentence or two on what you changed, or one short question if you need an answer. " +
                                                                                    "Don't narrate what you are about to do or what you read, and don't repeat the request."), new(21, _ => Testing)];
    }

    /// <summary>Who builds and tests: spaice, when the user asks for it (see Checks/TaskChecks.cs).</summary>
    private const string Testing = "Only edit: don't build, run or test anything yourself, even where the project's own instructions say so. The user has spaice do that when you have finished, and gives you what fails. "
                                   + "Write or change tests where the change needs them.";

    /// <summary>What the task is, and which part of what plan.</summary>
    private string About(WorkTask t)
    {
        var top = new StringBuilder();
        top.AppendLine($"You are working on the task “{t.Title}” in the feature /{t.Feature} of this solution. The folder holds that feature's own files, on the solution's original code."
                       + (t.Own ? " It is a copy for this task alone: work only in it. Other tasks may be at work in copies of their own, and what each did is put together when it is recorded." : ""));
        if (t.Parent is not null && book.Task(t.Parent) is { } parent) top.AppendLine($"It is a sub-task of “{parent.Title}”.");
        var rejected = book.RejectedParts(t);
        if (t.PartOf is not null && book.Task(t.PartOf) is { } whole)
        {
            var asked = whole.Messages.FirstOrDefault(m => m.Who == "you")?.Text ?? whole.Title;
            top.AppendLine($"It is one part of the task “{whole.Title}” (in /{whole.Feature}), whose work was split between the features it belongs in. " +
                           "Build only this part, so the other parts can use it.")
               .AppendLine($"The whole task: {OneLine(asked, 600)}");
            var others = (whole.Parts ?? []).Where(x => x.Task != t.Id && x.Work.Length > 0 && !rejected.Exists(r => r.Id == x.Task)).ToList();
            if (others.Count > 0) top.AppendLine("The other parts, some of which may be built at the same time by others, in folders of their own: " + string.Join(" ", others.Select(x => $"/{x.Feature}: {OneLine(x.Work, 200)}")));
        }
        if (rejected.Count > 0)
            top.AppendLine($"The user rejected {(rejected.Count == 1 ? "a part" : "parts")} of the plan for this work, so nothing of it is there: "
                           + string.Join(" ", rejected.Select(x => $"“{x.Title}” in /{x.Feature}{Rules.Saying(x)}.")) + " " + Rules.NotAnotherWay);
        return top.ToString();
    }
}

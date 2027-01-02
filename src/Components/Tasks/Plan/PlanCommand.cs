using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Tasks;

/// <summary>/plan: shows a task's plan, and answers it.</summary>
[Part]
public sealed class PlanCommand(AppData data, Solutions solutions, TaskBook book, CommandLog log, Navigation go, Plans plans, Planning planning) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(220, "plan", "[go | here | cancel | next | move <n> <feature> | open]", "Show the task's plan, or answer it", CmdPlan, _ => ["go", "here", "cancel", "next", "move ", "open"]),
    ];

    private async Task CmdPlan(string args)
    {
        if (book.Task(data.U.Task) is not { } t) { log.Err("Open a task first."); return; }
        if (t.Rejected) { log.Err("This task was rejected. /reopen it to go on with its plan."); return; }
        switch (args.Trim().ToLowerInvariant())
        {
            case "":
                if (t.Plan is { } plan)
                    log.Out("Where this work goes, in build order:\n"
                        + string.Join("\n", TaskPlans.Steps(plan, t.Feature).Select(x => $"{(x.Number > 0 ? x.Number + "." : ""),4} /{x.Part.Feature}{(x.Part.New ? " (new)" : "")}: {(x.Part.Work.Length > 0 ? x.Part.Work : "holds the new features below")}{(x.Begins is null ? "" : $" ({x.Begins})")}"))
                        + "\nAnswer with /plan go, /plan here (all in this feature) or /plan cancel.");
                else if (plans.PlanStatus(t) is var (status, _)) log.Out(status);
                else log.Out("This task has no plan.");
                break;
            case "go" when t.Plan is not null: await planning.ApproveTaskPlan(t.Id); break;
            case "here" when t.Plan is not null: await planning.AllHere(t.Id); break;
            case "cancel" when t.Plan is not null: planning.CancelTaskPlan(t.Id); break;
            case "open":
                if (plans.PlanStatus(t) is (_, { } waiting)) { go.SelectNode(waiting.Node); go.SelectTask(waiting.Id); }
                else log.Err("No part of the plan is waiting on another task.");
                break;
            case var m when m.StartsWith("move ", StringComparison.Ordinal) && t.Plan is { } parts:
            {
                var (num, where) = Word(args.Trim()[5..]);
                // The numbers are those the plan shows: a new feature that only holds others has none.
                var steps = TaskPlans.Steps(parts, t.Feature);
                if (!int.TryParse(num, out var i) || i < 1 || steps.Find(x => x.Number == i).Part is not { } part || where.Length == 0) { log.Err($"/plan move <1–{steps.Max(x => x.Number)}> <feature>"); break; }
                if (part.Feature == t.Feature) { log.Err("That part is this task's own: it stays in its feature."); break; }
                var to = where.Trim('/');
                var all = solutions.Sol(t.Project)?.Features().Select(f => f.Name).ToList() ?? [];
                var match = all.FirstOrDefault(f => f.Equals(to, StringComparison.OrdinalIgnoreCase))
                            ?? all.FirstOrDefault(f => f.EndsWith("/" + to, StringComparison.OrdinalIgnoreCase));
                if (match is null) { log.Err($"There's no feature “{where}”."); break; }
                planning.MovePart(t.Id, part.Feature, match);
                break;
            }
            case "next" or "continue":
                if (plans.CanContinuePlan(t)) await plans.ContinuePlan(t.Id);
                else log.Err("The plan can't go on now.");
                break;
            default:
                log.Err(t.Plan is null ? "This task has no plan waiting for an answer." : "Answer with /plan go, /plan here or /plan cancel.");
                break;
        }
    }
}

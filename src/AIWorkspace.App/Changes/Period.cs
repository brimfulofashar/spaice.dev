using AIWorkspace.App.Base;
using AIWorkspace.App.Model;
using static AIWorkspace.App.Base.Words;

namespace AIWorkspace.App.Changes;

/// <summary>The days the period slider covers, from the project's first activity to today, with the activity on each day.</summary>
public sealed record Span(long Start, int Days, int[] Counts);

/// <summary>The days the blades show changes from.</summary>
[Part]
public sealed class Period(AppData data)
{
    // ---------- period filter ----------

    private (long From, long To) Range()
    {
        if (data.U.Project is not null && data.U.Range.TryGetValue(data.U.Project, out var r) && r.Length == 2)
            return (r[0] ?? long.MinValue, r[1] ?? long.MaxValue);
        return (long.MinValue, long.MaxValue);
    }

    public bool InPeriod(long t)
    {
        var (a, b) = Range();
        return t >= a && t <= b;
    }

    public bool Filtering
        => data.U.Project is not null && data.U.Range.TryGetValue(data.U.Project, out var r) && r.Length == 2 && (r[0] is not null || r[1] is not null);

    /// <summary>A task is in the period when it started in it, or any of its messages or recordings falls inside it.</summary>
    public bool TaskInPeriod(WorkTask t)
        => InPeriod(t.Time) || t.Messages.Any(m => InPeriod(m.Time)) || t.Recordings.Any(r => InPeriod(r.Time));

    public Span? SpanOf(string? project)
    {
        if (project is null) return null;
        var ts = new List<long>();
        foreach (var t in data.D.Tasks.Where(t => t.Project == project))
        {
            ts.Add(t.Time);
            ts.AddRange(t.Messages.Select(m => m.Time));
            ts.AddRange(t.Recordings.Select(r => r.Time));
        }
        if (ts.Count == 0) return null;
        long a = DayStart(ts.Min()), b = DayStart(Math.Max(Now, ts.Max()));
        var days = (int)Math.Round((double)(b - a) / Day) + 1;
        var counts = new int[days];
        foreach (var t in ts) counts[Math.Clamp((int)Math.Round((double)(DayStart(t) - a) / Day), 0, days - 1)]++;
        return new Span(a, days, counts);
    }

    public static int DayIndex(Span span, long t)
        => Math.Clamp((int)Math.Round((double)(DayStart(t) - span.Start) / Day), 0, span.Days - 1);

    /// <summary>The slider positions of the current period, as day indexes.</summary>
    public (int From, int To) PeriodDays(Span span)
    {
        long?[] r = data.U.Project is not null && data.U.Range.TryGetValue(data.U.Project, out var x) ? x : [null, null];
        return (r[0] is { } a ? DayIndex(span, a) : 0, r[1] is { } b ? DayIndex(span, b) : span.Days - 1);
    }

    public void SetPeriod(Span span, int from, int to, bool movingFrom)
    {
        if (data.U.Project is null) return;
        if (from > to) { if (movingFrom) from = to; else to = from; }
        data.U.Range[data.U.Project] = [from <= 0 ? null : DayStart(span.Start, from), to >= span.Days - 1 ? null : DayStart(span.Start, to + 1) - 1];
        data.Commit();
    }

    public void ClearPeriod()
    {
        if (data.U.Project is not null) data.U.Range.Remove(data.U.Project);
        data.Commit();
    }

    /// <summary>New work happens now: a period that ends before today stretches to today, so the new work isn't greyed out.</summary>
    public void StretchPeriodToNow()
    {
        if (data.U.Project is not null && data.U.Range.TryGetValue(data.U.Project, out var r) && r.Length == 2 && r[1] is { } end && end < Now)
            r[1] = null;
    }

    /// <summary>What dragging the period's slider amounts to, as a command: "/period 18 Dec..19 Dec", or "/period all".</summary>
    public string PeriodCommand()
    {
        if (!Filtering || SpanOf(data.U.Project) is not { } span) return "/period all";
        var (from, to) = PeriodDays(span);
        return $"/period {FormatDay(DayStart(span.Start, from))}..{FormatDay(DayStart(span.Start, to))}";
    }
}

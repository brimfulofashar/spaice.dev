using spaice.dev.App.Base;
using spaice.dev.App.Frame;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Features;

/// <summary>The command for the days shown.</summary>
[Part]
public sealed class PeriodCommand(AppData data, CommandLog log, Period period) : ICommands
{
    public IEnumerable<SpaiceCommand> Commands =>
    [
        new(150, "period", "[all | today | <n>d | <day>[..<day>]]", "Show only the work of some days (the Period slider)", CmdPeriod, _ => ["all", "today", "yesterday", "7d", "30d"]),
    ];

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
}

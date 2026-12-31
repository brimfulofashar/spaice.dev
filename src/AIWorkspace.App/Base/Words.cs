using System.Globalization;
using System.Text;

namespace AIWorkspace.App.Base;

/// <summary>The small helpers for words, numbers and days.</summary>
public static class Words
{
    public const long Day = 86_400_000;

    // ---------- small helpers ----------

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public static string NewId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..7];

    public static DateTime Local(long t) => DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime;

    public static long Millis(DateTimeOffset t) => t.ToUnixTimeMilliseconds();

    /// <summary>"17 Dec, 21:54".</summary>
    public static string When(long t) => Local(t).ToString("d MMM, HH:mm");

    public static string FormatDay(long t) => Local(t).ToString("d MMM");

    /// <summary>The start of the local day of <paramref name="t"/>, <paramref name="add"/> days later.</summary>
    public static long DayStart(long t, int add = 0)
    {
        var d = Local(t).Date.AddDays(add);
        return new DateTimeOffset(d, TimeZoneInfo.Local.GetUtcOffset(d)).ToUnixTimeMilliseconds();
    }

    public static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static string FileName(string path) => path[(path.LastIndexOf('/') + 1)..];

    public static string Plural(int n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";

    public static int LineCount(string? text) => string.IsNullOrEmpty(text) ? 0 : text.TrimEnd('\n').Split('\n').Length;

    public static string SizeText(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    /// <summary>Adds the lines that fit in <paramref name="room"/> characters, whole, and how many were left out.</summary>
    public static void AppendFitting(StringBuilder sb, IEnumerable<string> lines, int room, Func<int, string> left)
    {
        const int forLeft = 60;
        var all = lines.ToList();
        var shown = 0;
        for (var used = 0; shown < all.Count; shown++)
        {
            used += all[shown].Length + Environment.NewLine.Length;
            if (used > room - (shown == all.Count - 1 ? 0 : forLeft)) break;
            sb.AppendLine(all[shown]);
        }
        if (shown < all.Count) sb.AppendLine(left(all.Count - shown));
    }

    /// <summary>Text on one line, cut to a length.</summary>
    public static string OneLine(string text, int max)
    {
        var line = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>"rename My task" → ("rename", "My task"). The word is lower case; the rest is trimmed.</summary>
    public static (string Verb, string Tail) Word(string args)
    {
        var a = args.Trim();
        var i = a.IndexOf(' ');
        return i < 0 ? (a.ToLowerInvariant(), "") : (a[..i].ToLowerInvariant(), a[(i + 1)..].Trim());
    }

    public static string Unquote(string s) => s.Trim().Trim('"');

    /// <summary>The start of the day named: today, yesterday, 2026-12-18, 18 Dec, Dec 18 (this year, or last year when that's ahead).</summary>
    public static long? ParseDay(string text)
    {
        var t = text.Trim();
        if (t.Equals("today", StringComparison.OrdinalIgnoreCase)) return DayStart(Now);
        if (t.Equals("yesterday", StringComparison.OrdinalIgnoreCase)) return DayStart(Now, -1);
        string[] withYear = ["yyyy-MM-dd", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy"], noYear = ["d MMM", "d MMMM", "MMM d", "MMMM d"];
        foreach (var culture in new[] { CultureInfo.CurrentCulture, CultureInfo.InvariantCulture })
        {
            if (DateTime.TryParseExact(t, withYear, culture, DateTimeStyles.AllowWhiteSpaces, out var d)) return Start(d);
            if (DateTime.TryParseExact(t, noYear, culture, DateTimeStyles.AllowWhiteSpaces, out d))
            {
                var now = Local(Now);
                d = new DateTime(now.Year, d.Month, d.Day);
                if (d.Date > now.Date) d = d.AddYears(-1);
                return Start(d);
            }
        }
        return null;
        static long Start(DateTime d) => new DateTimeOffset(d.Date, TimeZoneInfo.Local.GetUtcOffset(d.Date)).ToUnixTimeMilliseconds();
    }
    /// <summary>The longest a note is kept.</summary>
    public const int NoteLimit = 400;
    public const int OutputMax = 400;

    // ---------- the commands ----------

    public static Task Done => Task.CompletedTask;

    /// <summary>"a", "a and b", "a, b and c".</summary>
    public static string Listed(IReadOnlyList<string> all) => all.Count < 2 ? string.Concat(all) : $"{string.Join(", ", all.SkipLast(1))} and {all[^1]}";

    /// <summary>A task's title from what it is to do: its first line, cut short.</summary>
    public static string TitleOf(string text)
    {
        var title = text.Split('\n')[0].Trim();
        return title.Length > 80 ? title[..77].TrimEnd() + "…" : title;
    }
}

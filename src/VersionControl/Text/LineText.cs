using System.Text;

namespace VersionControl.Text;

/// <summary>Line helpers. Lines keep their terminators so texts round-trip exactly.</summary>
public static class Lines
{
    public static List<string> Split(string text)
    {
        var result = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            result.Add(text.Substring(start, i - start + 1));
            start = i + 1;
        }
        if (start < text.Length) result.Add(text.Substring(start));
        return result;
    }

    public static string Join(IEnumerable<string> lines)
    {
        var sb = new StringBuilder();
        foreach (var l in lines) sb.Append(l);
        return sb.ToString();
    }

    public static string EnsureNewline(string line) => line.EndsWith('\n') ? line : line + "\n";
}

/// <summary>
/// A child unit's position inside its parent's own text is stored as a marker line.
/// Markers never reach the working directory: rendering replaces them with the child.
/// </summary>
public static class Markers
{
    private const char Delim = '\u0001';

    public static string Line(string unitId) => $"{Delim}{unitId}{Delim}\n";

    public static bool TryParse(string line, out string unitId)
    {
        unitId = "";
        var t = line.TrimEnd('\n', '\r');
        if (t.Length < 3 || t[0] != Delim || t[^1] != Delim) return false;
        unitId = t.Substring(1, t.Length - 2);
        return true;
    }

    public static bool IsMarker(string line) => TryParse(line, out _);

    public static IEnumerable<string> ChildIds(string ownText)
    {
        foreach (var line in Lines.Split(ownText))
            if (TryParse(line, out var id)) yield return id;
    }

    public static string Remove(string ownText, ICollection<string> unitIds)
    {
        if (unitIds.Count == 0) return ownText;
        return Lines.Join(Lines.Split(ownText).Where(l => !(TryParse(l, out var id) && unitIds.Contains(id))));
    }

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line);

    /// <summary>
    /// The lines that belong to a member: its marker plus the blank separator that sets it apart
    /// from the previous member (or, for a first member, from the next one).
    /// </summary>
    public static (int Start, int End) Block(List<string> lines, int markerIndex)
    {
        var s = markerIndex;
        while (s > 0 && IsBlank(lines[s - 1])) s--;
        if (s < markerIndex && s > 0 && IsMarker(lines[s - 1])) return (s, markerIndex);
        var e = markerIndex;
        while (e + 1 < lines.Count && IsBlank(lines[e + 1])) e++;
        if (e > markerIndex && e + 1 < lines.Count && IsMarker(lines[e + 1])) return (markerIndex, e);
        return (markerIndex, markerIndex);
    }

    /// <summary>Removes members together with their separator lines.</summary>
    public static string RemoveBlocks(string ownText, ICollection<string> unitIds)
    {
        if (unitIds.Count == 0) return ownText;
        var lines = Lines.Split(ownText);
        foreach (var id in unitIds)
        {
            var k = lines.IndexOf(Line(id));
            if (k < 0) continue;
            var (s, e) = Block(lines, k);
            lines.RemoveRange(s, e - s + 1);
        }
        return Lines.Join(lines);
    }
}

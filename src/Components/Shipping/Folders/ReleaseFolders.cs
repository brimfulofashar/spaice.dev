using spaice.dev.App.Base;
using spaice.dev.App.Model;
using spaice.dev.Checks;
using static spaice.dev.App.Base.Trouble;
using static spaice.dev.App.Base.Words;

namespace spaice.dev.Shipping;

/// <summary>
/// Puts each release into a folder as well, when the project has one for that: in a new folder there with the release's
/// name go its own files, or what the build made of them. Nothing that is there already is ever replaced.
/// </summary>
[Part]
public sealed class ReleaseFolders(Together together) : IAlsoReleases
{
    /// <summary>What was typed of what the build makes: paths with commas between them.</summary>
    public static List<string> Paths(string text) => text.Split(',').Select(o => Unquote(o)).Where(o => o.Length > 0).Distinct().ToList();

    string? IAlsoReleases.Where(Project p) => p.ReleaseTo;

    /// <summary>What follows "to": the folder that releases go to as well, and what goes there.</summary>
    public string? Take(Project p, string typed)
    {
        var at = typed.LastIndexOf(" with ", StringComparison.OrdinalIgnoreCase);
        var (folder, with) = at < 0 ? (typed, "") : (typed[..at], typed[(at + " with ".Length)..]);
        var before = (p.ReleaseTo, p.Outputs);
        folder = Unquote(folder);
        (p.ReleaseTo, p.Outputs) = folder.Length == 0 || folder.Equals("none", StringComparison.OrdinalIgnoreCase) ? (null, []) : (folder, Paths(with));
        if (Fits(p) is not { } problem) return null;
        (p.ReleaseTo, p.Outputs) = before;
        return problem;
    }

    public string Typed(Project p) => p.ReleaseTo is not { } to ? "" : $" to {to}" + (p.Outputs.Count > 0 ? " with " + string.Join(", ", p.Outputs) : "");

    /// <summary>Where a release goes.</summary>
    private static string PlaceOf(Project p, string name) => Path.Combine(p.ReleaseTo!, name.Replace('/', Path.DirectorySeparatorChar));

    public string? Problem(Project p, string? on, string? name = null) => Fits(p, name) ?? NotBuilt(p, on);

    /// <summary>Why a release can't go to the project's folder for them, as far as that can be told without looking there; null when it can.</summary>
    private static string? Fits(Project p, string? name = null)
    {
        if (p.ReleaseTo is not { } to) return null;
        if (to.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(to)) return "Give the whole path of the folder that releases go to.";
        // From the project's folder, one outside it goes up first, or is on another drive.
        if (Path.GetRelativePath(p.Folder, to) is var way && !Path.IsPathRooted(way) && way.Split(Path.DirectorySeparatorChar)[0] != "..")
            return "Releases can't go into the project's own folder: choose one outside it.";
        if (p.Outputs.Find(o => TaskFolder.Inside(p.Folder, o) is null) is { } outside) return $"“{outside}” isn't a path in the project.";
        return name is not null && name.Split('/').Any(part => part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ? $"A folder can't be called “{name}”." : null;
    }

    /// <summary>Why what the build makes can't be released now: these features, on <paramref name="on"/>, have to pass their build first. Null when they did, or the release's own files go.</summary>
    private string? NotBuilt(Project p, string? on)
        => p.ReleaseTo is null || p.Outputs.Count == 0 || together.StateOf(p, on) == CheckState.Passed ? null
            : $"Build these features together first (/build{(on is null ? "" : " on " + on)}): the folder gets {Listed(p.Outputs)} from a build that passes and was made after you named it here.";

    /// <summary>Looks there, which may be slow, and at what was built. Returns why the release can't go there, or null.</summary>
    public Task<string?> Refuses(Project p, string name) => Task.Run(() => Safely(() =>
    {
        if (p.ReleaseTo is not { } to) return null;
        if (!Directory.Exists(to) && Path.GetPathRoot(to) is { } root && !Directory.Exists(root)) return $"{root} isn't there.";
        var place = PlaceOf(p, name);
        if (File.Exists(place) || Directory.Exists(place) && Directory.EnumerateFileSystemEntries(place).Any()) return $"There is something in {place} already. Choose another name or folder.";
        return p.Outputs.Find(o => Path.Combine(together.FolderOf(p), o) is var made && !File.Exists(made) && !Directory.Exists(made)) is { } missing ? $"The build made no {missing}." : null;
    }, $"{p.ReleaseTo} can't be read."));

    /// <summary>Puts a release there. Returns whether it is, and what to say of it.</summary>
    public Task<(bool Ok, string Text)> Put(Project p, Solution s, string name) => Task.Run(() =>
    {
        var place = PlaceOf(p, name);
        var what = p.Outputs.Count == 0 ? "Its files are" : $"What the build made ({string.Join(", ", p.Outputs)}) is";
        try
        {
            Directory.CreateDirectory(place);
            if (p.Outputs.Count == 0) s.WriteRelease(name, place);
            else if (TaskFolder.Copy(together.FolderOf(p), place, p.Outputs) is { Count: > 0 } problems) return (false, $"Not all of it is in {place}: {string.Join(", ", problems)}.");
            return (true, $"{what} in {place}.");
        }
        catch (Exception e) when (IsTrouble(e)) { return (false, $"It isn't in {place}: {e.Message}"); }
    });

    /// <summary>What to say of a release that was taken back after it was put there; nothing when it wasn't.</summary>
    public string LeftIn(Project p, string name) => p.ReleaseTo is not null && Safely(() => Directory.Exists(PlaceOf(p, name)), false) ? $" {PlaceOf(p, name)} still has it as it was: delete that folder." : "";
}

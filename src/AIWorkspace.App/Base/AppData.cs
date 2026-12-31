using System.Text.Json;
using AIWorkspace.App.Model;

namespace AIWorkspace.App.Base;

/// <summary>What is saved: the projects, their tasks and how the window looks, in one JSON file. Every change ends with <see cref="Commit"/>, and the page renders again.</summary>
public sealed class AppData(string file)
{
    public Workspace D { get; } = Load(file) ?? new Workspace();

    public UiState U => D.Ui;

    public event Action? Changed;

    /// <summary>Asks the page to render again, with nothing to save.</summary>
    public void Refresh() => Changed?.Invoke();

    /// <summary>Goes up with every change: what is worked out from the data is worked out anew then.</summary>
    public int Version { get; private set; }

    /// <summary>Saves and asks the page to render again.</summary>
    public void Commit()
    {
        _soon = false;
        Version++;
        Save();
        Refresh();
        _committed = Environment.TickCount64;
    }

    /// <summary>When the last <see cref="Commit"/> was done, and whether one is waiting to follow it.</summary>
    private long _committed;
    private bool _soon;

    /// <summary>
    /// <see cref="Commit"/>, a few times a second at most: for an agent's steps, which can come faster than the window can
    /// be drawn. The last of them is never left out: when it comes too early, it is saved and shown a moment later.
    /// </summary>
    public async void CommitSoon()
    {
        const int apart = 250;
        var wait = _committed + apart - Environment.TickCount64;
        if (wait <= 0) { Commit(); return; }
        if (_soon) return;
        _soon = true;
        await Task.Delay((int)wait);
        if (_soon) Commit();
    }

    // ---------- loading and saving ----------

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static Workspace? Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            var w = JsonSerializer.Deserialize<Workspace>(File.ReadAllText(file), Json);
            if (w is { Version: 2 }) return w;
            // The prototype's data (simulated changes) isn't read, but it is kept beside the new file, not overwritten.
            var kept = Path.ChangeExtension(file, ".v1.json");
            if (!File.Exists(kept)) File.Copy(file, kept);
            return null;
        }
        catch (Exception)
        {
            // An unreadable file starts again empty rather than stopping the app.
            return null;
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(D, Json));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Another program has the file for a moment. Keep working in memory; the next save tries again.
        }
    }

    public string DataFolder => Path.GetDirectoryName(Path.GetFullPath(file))!;
}

using VersionControl.Storage;

namespace spaice.dev.App.Base;

/// <summary>What can go wrong with files, repositories and the network, and what to do about it.</summary>
public static class Trouble
{
    public static void Post(SynchronizationContext? ui, Action action)
    {
        if (ui is null || SynchronizationContext.Current == ui) action();
        else ui.Post(_ => action(), null);
    }

    /// <summary>What can go wrong with the repository or the network, for the user to see.</summary>
    public static bool IsTrouble(Exception e)
        => e is CgException or IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or System.Net.Http.HttpRequestException or TaskCanceledException;

    /// <summary>
    /// Reads from a repository for the blades: when it can't be read (its .cg folder changed under the app, or a
    /// file is locked), the blade shows nothing rather than failing.
    /// </summary>
    public static T Safely<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception e) when (e is CgException or IOException or UnauthorizedAccessException) { return fallback; }
    }
}

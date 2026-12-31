using spaice.dev.App.Base;

namespace spaice.dev.App.Agents;

/// <summary>Which server local models are asked from: one for this computer, kept with the app's own data and never with a project.</summary>
[Part]
public sealed class LocalServer(AppData data) : IFollowsProjects
{
    public void Starts()
    {
        if (data.U.Server is { } kept && Lemonade.At(kept) is { } server) Lemonade.Here = server;
    }

    /// <summary>Asks the server at an address from now on; "usual" for the one there is without a choice. False when it is no address.</summary>
    public bool Use(string typed)
    {
        if ((IsUsual(typed) ? Lemonade.Usual : Lemonade.At(typed)) is not { } server) return false;
        if (server.Address != Lemonade.Here.Address) Lemonade.Here = server;
        data.U.Server = server.Address == Lemonade.Usual.Address ? null : server.Shown;
        return true;
    }

    public static bool IsUsual(string typed) => typed.Trim() is "" || typed.Trim().Equals("usual", StringComparison.OrdinalIgnoreCase);

    public static string Problem(string typed) => $"“{typed.Trim()}” can't be a server's address: use one such as {Lemonade.Usual.Shown}, or a computer's name.";
}

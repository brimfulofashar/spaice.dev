using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.Shipping;

/// <summary>Knows something that speaks against releasing the ticked features as they are now. It stops nothing: the user is asked first.</summary>
public interface IDoubtsReleases : IHook
{
    /// <summary>What speaks against it, as a sentence; null when nothing does.</summary>
    /// <param name="on">The release it builds on; null for the original code.</param>
    string? Doubt(Project p, string? on);
}

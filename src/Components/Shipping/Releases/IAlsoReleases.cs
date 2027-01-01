using spaice.dev.App.Base;
using spaice.dev.App.Model;

namespace spaice.dev.Shipping;

/// <summary>Puts each release somewhere else as well, besides the project and GitHub.</summary>
public interface IAlsoReleases : IHook
{
    /// <summary>Where a project's releases go; null when nowhere else.</summary>
    string? Where(Project p);

    /// <summary>Why a release can't go there, as far as that can be told without looking there; null when it can.</summary>
    /// <param name="on">The release it builds on; null for the original code.</param>
    /// <param name="name">What it is to be called, when that is known.</param>
    string? Problem(Project p, string? on, string? name = null);

    /// <summary>Looks there, which may be slow. Returns why the release can't go there, or null.</summary>
    Task<string?> Refuses(Project p, string name);

    /// <summary>Puts a release there. Returns whether it is, and what to say of it.</summary>
    Task<(bool Ok, string Text)> Put(Project p, Solution s, string name);

    /// <summary>What to say of a release that was taken back after it was put there; nothing when it wasn't.</summary>
    string LeftIn(Project p, string name);

    /// <summary>What follows "to" in /release: where releases go from now on, and what goes there. Returns why that can't be, or null.</summary>
    string? Take(Project p, string typed);

    /// <summary>How /release says where a project's releases go, with the "to"; nothing when nowhere else.</summary>
    string Typed(Project p);
}

using spaice.dev.App.Base;

namespace spaice.dev.Features;

/// <summary>Adds to what /feature does: words that can follow it.</summary>
public interface IFeatureVerbs : IHook
{
    /// <summary>How they are written, for the help, each followed by " | ".</summary>
    string Args { get; }

    /// <summary>What they do, as sentences that follow those of /feature itself.</summary>
    string Help { get; }

    IEnumerable<string> Options { get; }

    /// <summary>Runs one of them; null when the word is another's.</summary>
    Task? Run(string verb, string rest);
}

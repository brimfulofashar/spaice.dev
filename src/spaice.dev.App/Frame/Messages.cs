using spaice.dev.App.Base;

namespace spaice.dev.App.Frame;

/// <summary>
/// How components tell each other something: by a message, never by naming one another. Its name says where it comes from
/// and what it asks: blade.component.thing.action, as in "feature.menu.subfeature.add". Whoever acts on it listens for that
/// name. The one that sends it doesn't know who does, and a component that only holds others hears nothing of it.
/// The names are kept in one list for each blade, such as <c>FeatureMessages</c>, so that a misspelt one can't be built.
/// </summary>
[Part]
public sealed class Messages(Notices notices)
{
    private readonly Dictionary<string, List<Action<string?>>> _listeners = [];

    /// <summary>Acts on a message from now on. What is returned ends that.</summary>
    public Action On(string message, Action<string?> act)
    {
        if (!_listeners.TryGetValue(message, out var all)) _listeners[message] = all = [];
        all.Add(act);
        return () => all.Remove(act);
    }

    /// <summary>Whether something acts on a message now.</summary>
    public bool IsHeard(string message) => _listeners.GetValueOrDefault(message) is { Count: > 0 };

    /// <summary>Sends a message. When the component that would act on it isn't there, the user is told.</summary>
    /// <param name="about">What it is about, by its id, when that isn't what is picked.</param>
    public void Send(string message, string? about = null)
    {
        if (!IsHeard(message)) { notices.Fail($"Nothing happened: the component that does this isn't here ({message})."); return; }
        foreach (var act in _listeners[message].ToList()) act(about);
    }
}

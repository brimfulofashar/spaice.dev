using System.Reflection;

namespace AIWorkspace.App.Frame;

/// <summary>
/// Marks a component as one that shows in a page of another module, at a named place there (see <c>Slot</c>). It is found
/// when the app starts, takes the app's data as its parameter Data, and draws nothing when it has nothing to show.
/// </summary>
/// <param name="order">What comes before what in the same place.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ShowsInAttribute(string slot, int order) : Attribute
{
    /// <summary>At the end of the chat: what goes on here, and what needs an answer.</summary>
    public const string Chat = "chat";

    /// <summary>Among the buttons for the picked task.</summary>
    public const string TaskButtons = "task buttons";

    /// <summary>Beside the heading of the picked task's chat.</summary>
    public const string TaskChatButtons = "task chat buttons";

    private static readonly ILookup<string, Type> All = typeof(ShowsInAttribute).Assembly.GetTypes()
        .Select(t => (Type: t, Shows: t.GetCustomAttribute<ShowsInAttribute>())).Where(x => x.Shows is not null)
        .OrderBy(x => x.Shows!.Order).ToLookup(x => x.Shows!.Slot, x => x.Type);

    private string Slot => slot;

    private int Order => order;

    public static IEnumerable<Type> Of(string slot) => All[slot];
}

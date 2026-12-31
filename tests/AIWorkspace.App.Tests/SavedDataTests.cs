using System.Text.Json.Nodes;
using AIWorkspace.App.Services;
using Avalonia.Headless.XUnit;
using Xunit;

namespace AIWorkspace.App.Tests;

/// <summary>What people have on their computers stays readable: the app's data as a release saved it, opened by the app as it is now.</summary>
public class SavedDataTests
{
    [AvaloniaTheory]
    [InlineData("v2.10.1.json")]
    public void Data_a_release_saved_is_read_whole_and_saved_with_the_same_names(string release)
    {
        var folder = Directory.CreateTempSubdirectory("aiworkspace-saved").FullName;
        try
        {
            var saved = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Saved", release));
            var file = Path.Combine(folder, "workspace.json");
            File.WriteAllText(file, saved);

            new WorkspaceStore(file, new FakeAgent()).Commit();

            Assert.Empty(Lost(JsonNode.Parse(saved)!, JsonNode.Parse(File.ReadAllText(file)), ""));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    /// <summary>Where what was saved is missing now, or another value. What is new isn't looked at: a later version may save more.</summary>
    private static IEnumerable<string> Lost(JsonNode? was, JsonNode? now, string at) => was switch
    {
        JsonObject o => now is JsonObject n ? o.SelectMany(x => n.ContainsKey(x.Key) ? Lost(x.Value, n[x.Key], $"{at}/{x.Key}") : [$"{at}/{x.Key} is gone"]) : [$"{at} is another kind"],
        JsonArray a => now is JsonArray n && n.Count == a.Count ? a.SelectMany((x, i) => Lost(x, n[i], $"{at}/{i}")) : [$"{at} has another length"],
        _ => JsonNode.DeepEquals(was, now) ? [] : [$"{at} was {was?.ToJsonString() ?? "null"}, is {now?.ToJsonString() ?? "null"}"],
    };
}

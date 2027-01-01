using System.Text.Json.Serialization;
using spaice.dev.App.Model;

namespace spaice.dev.Tasks;

/// <summary>What a task keeps of its plan. It is saved with the task, which knows nothing of it (see <see cref="WorkTask.Extra{T}"/>).</summary>
public static class PlanData
{
    extension(WorkTask t)
    {
        /// <summary>Where the agent proposes the new task's work goes, when it spreads beyond its feature: waiting for approval.</summary>
        public List<PlanPart>? Plan
        {
            get => t.Extra<List<PlanPart>>("plan");
            set => t.SetExtra("plan", value);
        }

        /// <summary>The approved plan, in the order its parts are built: each part's task, this one last.</summary>
        public List<PlanPart>? Parts
        {
            get => t.Extra<List<PlanPart>>("parts");
            set => t.SetExtra("parts", value);
        }

        /// <summary>A plan for its prompt waits for approval; the prompt is sent when that comes.</summary>
        public void Plans(List<PlanPart> plan, string prompt) => (t.Plan, t.Queued) = (plan, prompt);

        /// <summary>The plan is approved: this task does its own part, last.</summary>
        public void Follows(List<PlanPart> plan) => (t.Parts, t.Plan) = (plan, null);
    }
}

/// <summary>One part of a task's work, in the feature it belongs in.</summary>
public sealed class PlanPart
{
    /// <summary>The feature's full path, such as "ContentComponents/CallToAction".</summary>
    [JsonPropertyName("feature")] public string Feature { get; set; } = "";
    /// <summary>Whether the plan makes the feature.</summary>
    [JsonPropertyName("new")] public bool New { get; set; }
    /// <summary>A new feature's purpose.</summary>
    [JsonPropertyName("purpose")] public string Purpose { get; set; } = "";
    /// <summary>The files and folders there already that mainly belong to a new feature.</summary>
    [JsonPropertyName("files")] public List<string> Files { get; set; } = [];
    /// <summary>What its task is called; empty when the agent didn't say.</summary>
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    /// <summary>What to build there; empty when it is there already.</summary>
    [JsonPropertyName("work")] public string Work { get; set; } = "";
    /// <summary>The features (other than its own parents) it builds on.</summary>
    [JsonPropertyName("uses")] public List<string> Uses { get; set; } = [];
    /// <summary>Other features of the plan that its own uses already, itself or through others: it is built after those too.</summary>
    [JsonPropertyName("after")] public List<string> After { get; set; } = [];
    /// <summary>The task doing it, once the plan is approved.</summary>
    [JsonPropertyName("task")] public string? Task { get; set; }
}

namespace VersionControl.Git;

/// <summary>What stays in the .git folder of a merge, cherry-pick, revert or rebase that stopped half way.</summary>
internal static class MergeTraces
{
    public const string Merging = "MERGE_HEAD", Message = "MERGE_MSG";

    /// <summary>The commits that are being brought in.</summary>
    public static readonly string[] Heads = [Merging, "CHERRY_PICK_HEAD", "REVERT_HEAD", "REBASE_HEAD"];

    /// <summary>All of it. The last one is what versions of cg before this one wrote as well.</summary>
    public static readonly string[] All = [.. Heads, "MERGE_MODE", Message, "AUTO_MERGE", "lokad-integration"];
}

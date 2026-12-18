using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ChangeGraph.Storage;

namespace ChangeGraph.Remote;

/// <summary>One entry of a git tree: a file (or link or submodule) with its mode and blob id.</summary>
public sealed record GitEntry(string Path, string Mode, string Sha)
{
    public bool IsRegularFile => Mode is "100644" or "100755";
}

/// <summary>A commit as read from git log.</summary>
public sealed record GitCommit(string Sha, List<string> Parents, string Author, DateTimeOffset Time, string Subject, string Body)
{
    /// <summary>The value of a "Key: value" trailer line in the message, or null.</summary>
    public string? Trailer(string key)
    {
        foreach (var line in Body.Split('\n'))
            if (line.StartsWith(key + ":", StringComparison.Ordinal)) return line[(key.Length + 1)..].Trim();
        return null;
    }
}

/// <summary>A file to write into a commit: its text, or an existing blob.</summary>
public sealed record GitFile(string Mode, byte[]? Content, string? Sha);

/// <summary>
/// The git plumbing ChangeGraph needs, through the git command line (so the user's own git, its
/// credentials and its configuration are used). Works on a bare repository that ChangeGraph keeps
/// per remote under .cg/remotes/; the user's own checkout is never touched.
/// </summary>
public sealed class GitRepo
{
    public string GitDir { get; }

    private GitRepo(string gitDir) => GitDir = gitDir;

    /// <summary>Opens (creating if needed) a bare repository.</summary>
    public static GitRepo Open(string gitDir)
    {
        EnsureGit();
        if (!Directory.Exists(Path.Combine(gitDir, "objects")))
        {
            Directory.CreateDirectory(gitDir);
            RunIn(null, new[] { "init", "--bare", "--quiet", gitDir }).Check("git init");
        }
        return new GitRepo(gitDir);
    }

    private static bool? _available;

    public static bool Available
    {
        get
        {
            if (_available is { } a) return a;
            try { _available = RunIn(null, new[] { "--version" }).Exit == 0; }
            catch { _available = false; }
            return _available.Value;
        }
    }

    private static void EnsureGit()
    {
        if (!Available) throw new CgException("This needs git: install it and make sure 'git' is on the PATH.");
    }

    // ---- processes ------------------------------------------------------------------------------

    public sealed record Result(int Exit, byte[] Output, string Error)
    {
        public string Text => Encoding.UTF8.GetString(Output);

        public Result Check(string what)
        {
            if (Exit != 0) throw new CgException($"{what} failed: {Error.Trim()}");
            return this;
        }
    }

    private Result Run(params string[] args) => RunIn(GitDir, args);

    private Result RunWithInput(byte[] input, params string[] args) => RunIn(GitDir, args, input);

    private static Result RunIn(string? gitDir, IEnumerable<string> args, byte[]? input = null)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // Each step of a push or fetch is its own git process: from a windowed app, each would open a console window.
            CreateNoWindow = true,
        };
        if (gitDir != null) psi.ArgumentList.Add("--git-dir=" + gitDir);
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";
        psi.Environment["LANGUAGE"] = "C";

        using var p = Process.Start(psi) ?? throw new CgException("could not start git");
        var output = new MemoryStream();
        var outTask = p.StandardOutput.BaseStream.CopyToAsync(output);
        var errTask = p.StandardError.ReadToEndAsync();
        if (input != null) p.StandardInput.BaseStream.Write(input);
        p.StandardInput.Close();
        outTask.Wait();
        var err = errTask.Result;
        p.WaitForExit();
        return new Result(p.ExitCode, output.ToArray(), err);
    }

    // ---- identity ---------------------------------------------------------------------------------

    /// <summary>"Name &lt;email&gt;" from the user's git configuration, or a fallback.</summary>
    public string Ident(string fallbackName)
    {
        var name = Run("config", "user.name").Text.Trim();
        var email = Run("config", "user.email").Text.Trim();
        if (name.Length == 0) name = fallbackName;
        if (email.Length == 0) email = fallbackName.Replace(' ', '.') + "@changegraph.local";
        return $"{name} <{email}>";
    }

    // ---- remotes ----------------------------------------------------------------------------------

    /// <summary>Refs on the remote: full ref name → commit.</summary>
    public Dictionary<string, string> LsRemote(string url)
    {
        var r = Run("ls-remote", url);
        if (r.Exit != 0) throw new CgException($"cannot reach {url}: {r.Error.Trim()}");
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var tab = line.IndexOf('\t');
            if (tab > 0) refs[line[(tab + 1)..]] = line[..tab];
        }
        return refs;
    }

    /// <summary>The branch the remote's HEAD points to (its default branch), if it says.</summary>
    public string? DefaultBranch(string url)
    {
        var r = Run("ls-remote", "--symref", url, "HEAD");
        if (r.Exit != 0) return null;
        foreach (var line in r.Text.Split('\n'))
            if (line.StartsWith("ref: refs/heads/", StringComparison.Ordinal))
                return line["ref: refs/heads/".Length..].Split('\t')[0];
        return null;
    }

    public void Fetch(string url, params string[] refspecs)
    {
        if (refspecs.Length == 0) return;
        Run(new[] { "fetch", "--quiet", "--no-tags", url }.Concat(refspecs).ToArray()).Check($"git fetch from {url}");
    }

    /// <summary>Fetches and removes local copies of refs the remote no longer has (for wildcard refspecs).</summary>
    public void FetchPruned(string url, params string[] refspecs)
        => Run(new[] { "fetch", "--quiet", "--no-tags", "--prune", url }.Concat(refspecs).ToArray()).Check($"git fetch from {url}");

    public sealed record PushResult(bool Ok, bool Rejected, string Message);

    /// <summary>Pushes; a rejection because the remote moved on is reported, not thrown.</summary>
    public PushResult Push(string url, params string[] refspecs)
    {
        var r = Run(new[] { "push", "--porcelain", "--atomic", url }.Concat(refspecs).ToArray());
        if (r.Exit == 0) return new PushResult(true, false, "");
        var rejected = r.Text.Split('\n').Any(l => l.StartsWith('!') && (l.Contains("rejected") || l.Contains("fetch first") || l.Contains("non-fast-forward") || l.Contains("stale info")))
                       || r.Error.Contains("[rejected]") || r.Error.Contains("fetch first") || r.Error.Contains("non-fast-forward");
        if (rejected) return new PushResult(false, true, (r.Text + r.Error).Trim());
        throw new CgException($"git push to {url} failed: {(r.Error + r.Text).Trim()}");
    }

    // ---- reading -------------------------------------------------------------------------------------

    public string? RevParse(string rev)
    {
        var r = Run("rev-parse", "--verify", "--quiet", rev + "^{commit}");
        return r.Exit == 0 ? r.Text.Trim() : null;
    }

    public string TreeOf(string commit) => Run("rev-parse", commit + "^{tree}").Check("git rev-parse").Text.Trim();

    public bool IsAncestor(string ancestor, string commit) => Run("merge-base", "--is-ancestor", ancestor, commit).Exit == 0;

    /// <summary>Every file in a commit's tree.</summary>
    public List<GitEntry> LsTree(string commit)
    {
        var r = Run("ls-tree", "-r", "-z", "--full-tree", commit).Check("git ls-tree");
        var list = new List<GitEntry>();
        foreach (var record in r.Text.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            // <mode> SP <type> SP <sha> TAB <path>
            var tab = record.IndexOf('\t');
            var meta = record[..tab].Split(' ');
            list.Add(new GitEntry(record[(tab + 1)..], meta[0], meta[2]));
        }
        return list;
    }

    /// <summary>Contents of blobs, read in one batch.</summary>
    public Dictionary<string, byte[]> ReadBlobs(IEnumerable<string> shas)
    {
        var wanted = shas.Distinct().ToList();
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (wanted.Count == 0) return result;
        var input = Encoding.ASCII.GetBytes(string.Join("\n", wanted) + "\n");
        var r = RunWithInput(input, "cat-file", "--batch").Check("git cat-file");
        var data = r.Output;
        var pos = 0;
        while (pos < data.Length)
        {
            var nl = Array.IndexOf(data, (byte)'\n', pos);
            var header = Encoding.ASCII.GetString(data, pos, nl - pos).Split(' ');
            pos = nl + 1;
            if (header.Length < 3 || header[1] == "missing") continue;
            var size = int.Parse(header[2]);
            result[header[0]] = data.AsSpan(pos, size).ToArray();
            pos += size + 1;
        }
        return result;
    }

    /// <summary>The blob ids among <paramref name="shas"/> that this repository has.</summary>
    public HashSet<string> Existing(IEnumerable<string> shas)
    {
        var wanted = shas.Distinct().ToList();
        var have = new HashSet<string>(StringComparer.Ordinal);
        if (wanted.Count == 0) return have;
        var r = RunWithInput(Encoding.ASCII.GetBytes(string.Join("\n", wanted) + "\n"), "cat-file", "--batch-check").Check("git cat-file");
        foreach (var line in r.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(' ');
            if (parts.Length >= 2 && parts[1] != "missing") have.Add(parts[0]);
        }
        return have;
    }

    /// <summary>First-parent history from <paramref name="rev"/>, newest first.</summary>
    public IEnumerable<GitCommit> FirstParentLog(string rev, int max = 1000)
    {
        var r = Run("log", "--first-parent", $"--max-count={max}", "--format=%H%x00%P%x00%an%x00%at%x00%s%x00%B%x1e", rev).Check("git log");
        foreach (var rec in r.Text.Split('\x1e'))
        {
            var t = rec.TrimStart('\n');
            if (t.Length == 0) continue;
            var f = t.Split('\0');
            if (f.Length < 6) continue;
            yield return new GitCommit(f[0], f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList(), f[2],
                DateTimeOffset.FromUnixTimeSeconds(long.Parse(f[3])), f[4], f[5]);
        }
    }

    public GitCommit Commit(string sha) => FirstParentLog(sha, 1).Single();

    // ---- writing ---------------------------------------------------------------------------------------

    /// <summary>Git's id for a blob with this content.</summary>
    public static string BlobSha(byte[] content)
    {
        var header = Encoding.ASCII.GetBytes($"blob {content.Length}\0");
        var all = new byte[header.Length + content.Length];
        header.CopyTo(all, 0);
        content.CopyTo(all, header.Length);
        return Convert.ToHexStringLower(SHA1.HashData(all));
    }

    /// <summary>
    /// Makes a commit whose tree is exactly <paramref name="files"/> (path → file), with the given
    /// parents, and returns its id. Uses git fast-import, so no working tree is needed; files whose
    /// blob the repository already has are not sent again.
    /// </summary>
    public string CommitFiles(IReadOnlyDictionary<string, GitFile> files, IReadOnlyList<string> parents, string message, string ident, DateTimeOffset time)
    {
        var known = Existing(files.Values.Where(f => f.Sha != null).Select(f => f.Sha!));
        var tmpRef = "refs/cg/tmp/" + Guid.NewGuid().ToString("N");
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.UTF8.GetBytes(s));
        void Data(byte[] bytes) { W($"data {bytes.Length}\n"); ms.Write(bytes); W("\n"); }

        W($"commit {tmpRef}\n");
        var stamp = $"{time.ToUnixTimeSeconds()} +0000";
        W($"author {ident} {stamp}\n");
        W($"committer {ident} {stamp}\n");
        Data(Encoding.UTF8.GetBytes(message));
        if (parents.Count > 0) W($"from {parents[0]}\n");
        foreach (var p in parents.Skip(1)) W($"merge {p}\n");
        W("deleteall\n");
        foreach (var (path, file) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var quoted = "\"" + path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n") + "\"";
            if (file.Sha != null && (known.Contains(file.Sha) || file.Content == null))
                W($"M {file.Mode} {file.Sha} {quoted}\n");
            else
            {
                W($"M {file.Mode} inline {quoted}\n");
                Data(file.Content ?? Array.Empty<byte>());
            }
        }
        W("\n");
        RunWithInput(ms.ToArray(), "fast-import", "--quiet", "--force").Check("git fast-import");
        var sha = Run("rev-parse", tmpRef).Check("git rev-parse").Text.Trim();
        Run("update-ref", "-d", tmpRef);
        return sha;
    }

    public static bool ValidRefName(string name) => RunIn(null, new[] { "check-ref-format", name }).Exit == 0;
}

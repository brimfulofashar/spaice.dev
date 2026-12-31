using System.IO.Compression;
using VersionControl.Engine;
using VersionControl.Git.Transfer;

namespace ChangeGraph.Server;

/// <summary>Lets any git client clone, fetch and push over HTTP.</summary>
public sealed class GitHttp(string repository)
{
    /// <summary>What this repository is called in its address.</summary>
    public string Name { get; } = Path.GetFileName(repository);

    // Only releases move this branch.
    private readonly GitService _git = new(repository, new HashSet<string> { "refs/heads/" + Repository.LatestBranch });

    public static bool IsGit(string path) => path.EndsWith("/info/refs", StringComparison.Ordinal) || path.EndsWith("/" + GitService.Upload, StringComparison.Ordinal) || path.EndsWith("/" + GitService.Receive, StringComparison.Ordinal);

    /// <returns>Whether something was pushed.</returns>
    public async Task<bool> Handle(HttpContext http, string path)
    {
        var (request, response, stop) = (http.Request, http.Response, http.RequestAborted);
        response.Headers.CacheControl = "no-cache";
        var protocol = request.Headers["Git-Protocol"].ToString();
        if (path == "/info/refs")
        {
            var asked = request.Query["service"].ToString();
            if (!HttpMethods.IsGet(request.Method) || asked is not (GitService.Upload or GitService.Receive)) { response.StatusCode = 403; return false; }
            response.ContentType = $"application/x-{asked}-advertisement";
            await response.Body.WriteAsync(_git.Greeting(asked, protocol, http: true), stop);
            return false;
        }
        var service = path.TrimStart('/');
        // No page elsewhere can have a browser send this type without asking first.
        if (!HttpMethods.IsPost(request.Method) || request.ContentType != $"application/x-{service}-request") { response.StatusCode = 415; return false; }

        await using var body = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous, BufferSize = 65536 });
        await using (var from = request.Headers.ContentEncoding.ToString() is "gzip" or "x-gzip" ? new GZipStream(request.Body, CompressionMode.Decompress) : request.Body)
            await from.CopyToAsync(body, stop);
        body.Position = 0;
        using var answer = await Task.Run(() => service == GitService.Upload ? _git.Send(body, protocol) : _git.Take(body), stop);
        response.ContentType = $"application/x-{service}-result";
        try { await answer.CopyTo(response.Body, stop); }
        catch (Exception e) when (e is OperationCanceledException or IOException) { /* they have gone */ }
        return answer.Moved.Count > 0;
    }
}

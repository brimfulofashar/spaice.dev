using System.Net;
using System.Security.Cryptography;
using System.Text;
using VersionControl.Engine;
using VersionControl.Git;
using VersionControl.Model;
using ChangeGraph.Server;
using VersionControl.Share;
using VersionControl.Storage;

// cg-server <folder.git> [--port 5080] [--listen <address>]
// The password, needed to listen to anyone but this computer, comes from the environment: CG_SERVER_PASSWORD.
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var at && at + 1 < args.Length ? args[at + 1] : null;
var folder = args.FirstOrDefault(a => !a.StartsWith('-') && Array.IndexOf(args, a) is var i && (i == 0 || !args[i - 1].StartsWith("--", StringComparison.Ordinal)));
if (folder == null || args.Contains("--help"))
{
    Console.WriteLine("cg-server <folder.git> [--port 5080] [--listen 127.0.0.1]\n\n" +
                      "Serves one repository: any git client can clone, fetch and push, and the page at / shows its features\n" +
                      "and makes releases of them. The folder is made if it is not there.\n\n" +
                      "It listens to this computer only. To let others in, set a password in CG_SERVER_PASSWORD and give\n" +
                      "--listen 0.0.0.0; git asks for it (any user name). Put it behind HTTPS: this server speaks plain HTTP.");
    return folder == null ? 1 : 0;
}
var path = Path.GetFullPath(folder);
var password = Environment.GetEnvironmentVariable("CG_SERVER_PASSWORD") is { Length: > 0 } p ? p : null;
var listen = IPAddress.Parse(Option("--listen") ?? "127.0.0.1");
if (!IPAddress.IsLoopback(listen) && password == null)
{
    Console.Error.WriteLine("error: anyone who can reach this address could change the repository. Set CG_SERVER_PASSWORD first.");
    return 1;
}
try
{
    if (!Directory.Exists(path)) GitRepo.Init(path, bare: true);
    Setup.Check(path);
}
catch (CgException e)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 1;
}

var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.ConfigureKestrel(k =>
{
    k.Listen(listen, int.Parse(Option("--port") ?? "5080"));
    k.Limits.MaxRequestBodySize = null; // a push may be of any size
});
builder.Logging.AddFilter("Microsoft", LogLevel.Warning);
var git = new GitHttp(path);
builder.Services.AddSingleton(git);
builder.Services.AddSingleton(s => new Workbench(path, s.GetRequiredService<ILogger<Workbench>>()));
builder.Services.AddHostedService(s => s.GetRequiredService<Workbench>());
var app = builder.Build();

app.Use(async (http, next) =>
{
    // A page elsewhere must not be able to use this one through someone's browser.
    http.Response.Headers["X-Frame-Options"] = "DENY";
    http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'";
    if (password != null)
    {
        var given = http.Request.Headers.Authorization.ToString() is var a && a.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase) && TryDecode(a[6..], out var login) ? login[(login.IndexOf(':') + 1)..] : "";
        if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(password))))
        {
            http.Response.StatusCode = 401;
            http.Response.Headers.WWWAuthenticate = "Basic realm=\"ChangeGraph\"";
            return;
        }
    }
    else if (!IPAddress.TryParse(http.Request.Host.Host, out var asked) ? http.Request.Host.Host != "localhost" : !IPAddress.IsLoopback(asked))
    {
        // Without a password, only names of this computer: no other name can be made to lead here.
        http.Response.StatusCode = 403;
        return;
    }
    var at = http.Request.Path.Value ?? "/";
    if (GitHttp.IsGit(at))
    {
        // One repository, whatever its name is written like: /shop.git or /shop.
        var rest = at[at.IndexOf('/', 1)..];
        var name = at[1..at.IndexOf('/', 1)];
        if (name != git.Name && name + ".git" != git.Name) { http.Response.StatusCode = 404; return; }
        if (await git.Handle(http, rest)) http.RequestServices.GetRequiredService<Workbench>().News();
        return;
    }
    if (at.LastIndexOf("/cg/", StringComparison.Ordinal) is > 0 and var cg)
    {
        // What git does not carry, for cg itself: beneath the same address.
        if (at[1..cg] is var name && name != git.Name && name + ".git" != git.Name) { http.Response.StatusCode = 404; return; }
        http.Request.Path = at[cg..];
    }
    try { await next(); }
    catch (Exception e) when (e is CgException or BadHttpRequestException && !http.Response.HasStarted)
    {
        http.Response.StatusCode = 400;
        await http.Response.WriteAsJsonAsync(new { error = e.Message });
    }

    static bool TryDecode(string text, out string login)
    {
        try { login = Encoding.UTF8.GetString(Convert.FromBase64String(text.Trim())); return login.Contains(':'); }
        catch (FormatException) { login = ""; return false; }
    }
});

app.UseRouting(); // by the address as it is now

var page = new StreamReader(typeof(GitHttp).Assembly.GetManifestResourceStream("page.html")!).ReadToEnd();
app.MapGet("/", () => Results.Content(page, "text/html; charset=utf-8"));
app.MapGet("/api/state", (Workbench w) => w.State);
app.MapPost("/api/start", async (Workbench w) => { await w.Start(); return w.State; }).AddEndpointFilter(Asked);
app.MapPost("/api/trial", async (Workbench w, Ask ask) => await w.Try(ask.Features, ask.On, ask.Changes, ask.With)).AddEndpointFilter(Asked);
app.MapPost("/api/release", async (Workbench w, Ask ask) =>
{
    await w.Release(ask.Name?.Trim() is { Length: > 0 } n ? n : throw new CgException("Give the release a name"), ask.Features, ask.On, ask.Latest, ask.Changes, ask.With);
    return w.State;
}).AddEndpointFilter(Asked);

foreach (var back in new[] { false, true })
    app.MapPost(back ? "/api/reopen" : "/api/accept", async (Workbench w, Says says) =>
    {
        if (string.IsNullOrWhiteSpace(says.Who)) throw new CgException("Say who you are");
        await w.Decide(says.Id ?? "", says.Who.Trim(), says.Why ?? "", back);
        return w.State;
    }).AddEndpointFilter(Asked);

var share = app.MapGroup("/cg").AddEndpointFilter(Asked);
share.MapGet("/hello", (Workbench w) => Results.Bytes(Json.Pack(new CgServer.Hello(CgServer.Version, w.Beginning)), "application/json"));
share.MapPost("/lacks", async (Workbench w, HttpContext http) => Results.Text(string.Join('\n', w.Lacks(await Ids(http)))));
share.MapPost("/get", async (Workbench w, HttpContext http) => Results.File(w.PackUp(await Ids(http)), "application/octet-stream"));
share.MapPost("/offer", async (Workbench w, HttpContext http) => { await w.Offer(http.Request.Body, http.RequestAborted); return Results.NoContent(); });
share.MapGet("/marks", async (Workbench w, HttpContext http) => Marks(http, await w.Marks()));
share.MapGet("/notes", async (Workbench w) => Results.Text(string.Join('\n', await w.Notes())));
share.MapGet("/notes/{id}", async (Workbench w, string id) => await w.Note(id) is { } note ? Results.Bytes(note, "application/json") : Results.NotFound());
share.MapPost("/notes", async (Workbench w, HttpContext http) =>
{
    using var body = new MemoryStream();
    await http.Request.Body.CopyToAsync(body);
    await w.AddNote(body.ToArray());
    return Results.NoContent();
});
share.MapPut("/marks", async (Workbench w, HttpContext http) =>
{
    using var body = new MemoryStream();
    await http.Request.Body.CopyToAsync(body);
    return await w.SetMarks(http.Request.Headers.IfMatch.ToString(), Repository.ReadMarks(body.ToArray())) is { } now ? Marks(http, now) : Results.StatusCode(412);
});

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine($"Serving {path}\n  page   http://{(IPAddress.Any.Equals(listen) ? Dns.GetHostName() : listen)}:{Option("--port") ?? "5080"}/\n  clone  cg clone http://{(IPAddress.Any.Equals(listen) ? Dns.GetHostName() : listen)}:{Option("--port") ?? "5080"}/{git.Name}"));
try { await app.RunAsync(); }
catch (IOException e)
{
    Console.Error.WriteLine("error: " + e.Message);
    return 1;
}
return 0;

// Another site can send a form here, but not this header.
static async ValueTask<object?> Asked(EndpointFilterInvocationContext c, EndpointFilterDelegate next)
    => c.HttpContext.Request.Headers["X-ChangeGraph"] == "1" ? await next(c) : Results.StatusCode(403);

static async Task<List<string>> Ids(HttpContext http)
{
    using var text = new StreamReader(http.Request.Body);
    return (await text.ReadToEndAsync()).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
}

static IResult Marks(HttpContext http, SharedMarks marks)
{
    http.Response.Headers.ETag = Workbench.NameOf(marks);
    return Results.Bytes(Json.Pack(marks), "application/json");
}

public sealed record Says(string? Id, string? Who, string? Why);
public sealed record Ask(string? Name, string[] Features, string? On, bool Latest, string[]? Changes = null, string[]? With = null);

internal static class Setup
{
    /// <summary>Whether this is a repository to serve.</summary>
    public static void Check(string path)
    {
        var git = GitRepo.Open(path);
        if (git.WorkDir != null) throw new CgException($"{path} has files in it; give one that is not there yet, and push to it");
        if (File.Exists(Path.Combine(git.Dir, "shallow"))) throw new CgException($"{path} has only a part of the history; clone it again without --depth");
    }
}

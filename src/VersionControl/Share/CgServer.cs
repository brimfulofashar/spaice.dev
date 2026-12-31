using VersionControl.Git.Transfer;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using VersionControl.Model;
using VersionControl.Storage;

namespace VersionControl.Share;

/// <summary>
/// A cg-server that a repository is pushed to. Beneath the address that git uses, it takes and gives what git does not
/// carry: what commits stand for, and marks. Every other place that git can push to simply is not one.
/// </summary>
public sealed class CgServer : IDisposable
{
    /// <summary>What the two say to each other. Another number is another language.</summary>
    public const int Version = 1;
    public const string Header = "X-ChangeGraph", Realm = "ChangeGraph";

    public sealed record Hello(int ChangeGraph, string? Start);

    private readonly HttpClient _http;
    private readonly string _at;

    /// <summary>The commit that history starts at there, or null when it has not begun.</summary>
    public string? Start { get; private set; }

    private CgServer(HttpClient http, string at) => (_http, _at) = (http, at);
    public void Dispose() => _http.Dispose();

    /// <summary>The server at an address that git knows, or null when there is none, or it cannot be reached.</summary>
    /// <param name="logins">Where to get a login if it wants one.</param>
    public static CgServer? At(string url, ILogins? logins = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        // A login is for this address only: nothing is followed to another one.
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10) }) { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.Add(Header, "1");
        var server = new CgServer(http, new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri.TrimEnd('/'));
        var there = false;
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var answer = server.Ask(HttpMethod.Get, "hello", null, limit.Token);
            if (answer.StatusCode == HttpStatusCode.Unauthorized && answer.Headers.WwwAuthenticate.Any(a => a.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase) && a.Parameter == $"realm=\"{Realm}\""))
            {
                answer.Dispose();
                var given = uri.UserInfo.Contains(':') ? Uri.UnescapeDataString(uri.UserInfo) : null;
                var login = given ?? logins?.Get(server._at);
                if (login == null) return null;
                server.SignIn(login);
                answer = server.Ask(HttpMethod.Get, "hello", null, limit.Token);
                if (given == null && answer.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized) logins?.Told(server._at, login, answer.IsSuccessStatusCode);
                if (answer.StatusCode == HttpStatusCode.Unauthorized) throw new CgException($"{server._at} does not accept this password");
            }
            using (answer)
            {
                if (answer.StatusCode != HttpStatusCode.OK || answer.Content.Headers.ContentType?.MediaType != "application/json" || answer.Content.Headers.ContentLength > 1000) return null;
                if (Json.Unpack<Hello>(Bytes(answer)) is not { ChangeGraph: Version } hello) return null;
                server.Start = hello.Start;
                there = true;
                return server;
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException) { return null; }
        finally { if (!there) server.Dispose(); }
    }

    private void SignIn(string login)
    {
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(login)));
    }

    private HttpResponseMessage Ask(HttpMethod how, string what, HttpContent? with, CancellationToken stop = default, string? ifStill = null)
    {
        var ask = new HttpRequestMessage(how, $"{_at}/cg/{what}") { Content = with };
        if (ifStill != null) ask.Headers.TryAddWithoutValidation("If-Match", ifStill);
        return _http.Send(ask, HttpCompletionOption.ResponseHeadersRead, stop);
    }

    private HttpResponseMessage Good(HttpResponseMessage answer)
    {
        if (answer.IsSuccessStatusCode) return answer;
        var why = answer.Content.Headers.ContentType?.MediaType == "application/json" ? Json.Unpack<Dictionary<string, string>>(Bytes(answer)).GetValueOrDefault("error") ?? "" : answer.StatusCode.ToString();
        answer.Dispose();
        throw new CgException($"{_at} answered: {why}");
    }

    private static byte[] Bytes(HttpResponseMessage answer)
    {
        using var ms = new MemoryStream();
        answer.Content.CopyTo(ms, null, default);
        return ms.ToArray();
    }

    private static HttpContent List(IEnumerable<string> ids) => new StringContent(string.Join('\n', ids), Encoding.ASCII, "text/plain");

    /// <summary>Which of these it does not have.</summary>
    public List<string> Lacks(List<string> ids)
    {
        using var answer = Good(Ask(HttpMethod.Post, "lacks", List(ids)));
        return Encoding.ASCII.GetString(Bytes(answer)).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    /// <summary>Sends a pack; it is used when the commits it is about are pushed.</summary>
    public void Offer(string pack)
    {
        using var file = File.OpenRead(pack);
        using var answer = Good(Ask(HttpMethod.Post, "offer", new StreamContent(file)));
    }

    /// <summary>Gets a pack with these, as far as they are there.</summary>
    public void Get(List<string> ids, string file)
    {
        using var answer = Good(Ask(HttpMethod.Post, "get", List(ids)));
        using var to = File.Create(file);
        answer.Content.CopyTo(to, null, default);
    }

    /// <summary>The marks there, and what they were called at that moment.</summary>
    public (string Name, SharedMarks Marks) Marks()
    {
        using var answer = Good(Ask(HttpMethod.Get, "marks", null));
        return (Name(answer), Engine.Repository.ReadMarks(Bytes(answer)));
    }

    /// <summary>Replaces the marks there, unless somebody else has done so since: then the answer is null.</summary>
    public SharedMarks? SetMarks(string name, SharedMarks marks)
    {
        using var answer = Ask(HttpMethod.Put, "marks", new ByteArrayContent(Json.Pack(marks)), ifStill: name);
        if (answer.StatusCode == HttpStatusCode.PreconditionFailed) return null;
        Good(answer);
        return Engine.Repository.ReadMarks(Bytes(answer));
    }

    /// <summary>The notes there, by their ids; null when it is a server that knows of none.</summary>
    public List<string>? Notes()
    {
        using var answer = Ask(HttpMethod.Get, "notes", null);
        if (answer.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed) return null;
        Good(answer);
        return Encoding.ASCII.GetString(Bytes(answer)).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }

    public byte[] Note(string id)
    {
        using var answer = Good(Ask(HttpMethod.Get, "notes/" + Uri.EscapeDataString(id), null));
        return Bytes(answer);
    }

    public void AddNote(byte[] note)
    {
        using var answer = Good(Ask(HttpMethod.Post, "notes", new ByteArrayContent(note)));
    }

    private static string Name(HttpResponseMessage answer) => answer.Headers.TryGetValues("ETag", out var v) ? v.First() : throw new CgException("The server does not say which marks these are");
}

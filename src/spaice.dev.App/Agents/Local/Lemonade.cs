using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using OpenAI;

namespace spaice.dev.App.Agents;

/// <summary>Why a local model can't be asked, with what to do about it.</summary>
public sealed class LemonadeException(string message) : Exception(message)
{
    /// <summary>Whether nothing answered at all.</summary>
    public bool Silent { get; init; }
}

/// <param name="Tools">Whether it is known to use tools, without which it can't work on files.</param>
/// <param name="Cloud">Whether it runs elsewhere, with Lemonade only passing it on.</param>
/// <param name="Context">The tokens it takes in one request, as far as known.</param>
public sealed record LocalModel(string Id, bool Tools, bool Cloud, int? Context);

/// <summary>
/// Lemonade, the server that runs models on the user's own computer (https://lemonade-server.ai): where it is, which models
/// it has, and getting one ready. The user says where it is (see <see cref="LocalServer"/>); until then it is where the
/// variables of its own programs say, LEMONADE_HOST and LEMONADE_PORT. Its key, if it wants one, is in LEMONADE_API_KEY.
/// </summary>
public sealed partial class Lemonade(Uri address, string? key = null)
{
    private const int UsualPort = 13305;

    private static readonly string? Key = Environment.GetEnvironmentVariable("LEMONADE_API_KEY");

    /// <summary>The one on this computer, or the one the variables name.</summary>
    public static Lemonade Usual { get; } = new(AddressOf(Environment.GetEnvironmentVariable("LEMONADE_HOST"), Environment.GetEnvironmentVariable("LEMONADE_PORT")), Key);

    /// <summary>The one that is asked: the usual one, unless the user chose another.</summary>
    public static Lemonade Here { get; set; } = Usual;

    public Uri Address => address;

    /// <summary>The address as people write it, with its port.</summary>
    public string Shown => $"{address.Scheme}://{address.Host}:{address.Port}";

    /// <summary>The server at an address as typed: "192.168.1.5", "my-pc:8000" or "http://my-pc:13305/v1". Null when it is no address.</summary>
    public static Lemonade? At(string typed)
    {
        if (Typed().Match(typed.Trim()) is not { Success: true } m) return null;
        var (scheme, host) = (m.Groups[1].Success ? m.Groups[1].Value.ToLowerInvariant() : "http", m.Groups[2].Value);
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) return null;
        if (host.ToLowerInvariant() is "localhost" or "0.0.0.0") host = "127.0.0.1";
        var port = scheme == "https" ? 443 : UsualPort;
        if (m.Groups[3].Success && (!int.TryParse(m.Groups[3].Value, out port) || port is < 1 or > 65535)) return null;
        return new(new UriBuilder(scheme, host, port).Uri, Key);
    }

    [GeneratedRegex(@"^(?:(https?)://)?([^/:\s@?#]+|\[[0-9a-f:.]+\])(?::(\d{1,5}))?(?:/(?:api/)?(?:v1)?/?)?\z", RegexOptions.IgnoreCase)]
    private static partial Regex Typed();

    /// <summary>Where the server is; "localhost" by its number, since looking for it under both of its addresses takes seconds when it isn't there.</summary>
    public static Uri AddressOf(string? host, string? port)
    {
        host = host?.Trim() is { Length: > 0 } h && h is not ("localhost" or "0.0.0.0") ? h : "127.0.0.1";
        try { return new UriBuilder("http", host, int.TryParse(port, out var p) && p is > 0 and < 65536 ? p : UsualPort).Uri; }
        catch (UriFormatException) { return new UriBuilder("http", "127.0.0.1", UsualPort).Uri; }
    }

    // ---------- whether it is there ----------

    /// <summary>Where it was found, without asking it anything: it runs, or is installed. One on another computer is taken for there.</summary>
    public string? Locate()
    {
        if (!address.IsLoopback || IsListening()) return address.ToString();
        var installed = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) is { Length: > 0 } root ? Path.Combine(root, "lemonade_server") : null;
        return Directory.Exists(installed) ? installed : CliAgent.OnPath(OperatingSystem.IsWindows() ? ["lemonade.exe", "LemonadeServer.exe"] : ["lemonade", "lemond"]);
    }

    private bool IsListening()
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(x => x.Port == address.Port); }
        catch (Exception e) when (e is NetworkInformationException or PlatformNotSupportedException) { return true; }
    }

    // ---------- its models ----------

    /// <summary>The models to offer, as they were found last (see <see cref="LookUp"/>).</summary>
    public IReadOnlyList<string> Offered { get; private set; } = [];

    /// <summary>What was found when it was last looked up, in words; empty before.</summary>
    public string Found { get; private set; } = "";

    /// <summary>Looks up whether it is there and which models there are to offer; when it can't be asked, those found before stay.</summary>
    public async Task LookUp()
    {
        string found;
        try
        {
            if (address.IsLoopback && !IsListening()) throw NotRunning();
            using var time = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            // Asked for both: other servers have a list of models as well, but not the rest.
            var (models, _) = (await Models(time.Token).ConfigureAwait(false), await Loaded(time.Token).ConfigureAwait(false));
            Offered = [.. models.Where(IsOffered).Select(m => m.Id)];
            found = Offered.Count > 0 ? $"Lemonade is running, and {Base.Words.Plural(Offered.Count, "model")} can be used."
                : "Lemonade is running, but has no model yet that can work on files. Download one in it that is marked for tool calling, such as Qwen4-35B-A3B-GGUF.";
        }
        catch (Exception e) when (e is LemonadeException { Silent: true } or OperationCanceledException)
        {
            found = Locate() is null ? $"Lemonade wasn't found on this computer. {AgentCatalog.Local.Setup}" : $"Nothing answers at {Shown}. Start Lemonade there, or correct the address.";
        }
        catch (LemonadeException e) { found = e.Message; }
        Found = found + (address.IsLoopback ? "" : $" What the model reads of your code is sent to that computer{(address.Scheme == "https" ? "" : ", unencrypted")}.");
    }

    private static bool IsOffered(LocalModel m) => m is { Tools: true, Cloud: false } && AgentCatalog.IsModelName(m.Id);

    /// <summary>The models that are downloaded.</summary>
    private async Task<List<LocalModel>> Models(CancellationToken cancel)
    {
        using var doc = await Ask("v1/models", null, cancel).ConfigureAwait(false);
        return List(doc.RootElement, "data").Select(m => new LocalModel(Text(m, "id") ?? "",
            List(m, "labels").Any(l => l.ValueKind == JsonValueKind.String && l.GetString() is "tool-calling" or "tools"), Text(m, "recipe") == "cloud",
            Number(m, "context_length") ?? Number(m, "max_context_window"))).Where(m => m.Id.Length > 0).ToList();
    }

    private async Task<List<string>> Loaded(CancellationToken cancel)
    {
        using var doc = await Ask("v1/health", null, cancel).ConfigureAwait(false);
        return List(doc.RootElement, "all_models_loaded").Select(m => Text(m, "model_name")).Prepend(Text(doc.RootElement, "model_loaded")).OfType<string>().Distinct().ToList();
    }

    /// <summary>
    /// Has a model ready to be asked: the one chosen; else the one that is loaded, or the only one there is. None is
    /// downloaded for it, and none that runs elsewhere is taken: what is asked stays on the user's computers.
    /// </summary>
    /// <param name="loads">Told when it has to be loaded first, which can take minutes.</param>
    public async Task<LocalModel> Ready(string? chosen, Action<string> loads, CancellationToken cancel)
    {
        if (address.IsLoopback && !IsListening()) throw NotRunning();
        var (models, loaded) = (await Models(cancel), await Loaded(cancel));
        var fit = models.Where(IsOffered).ToList();
        var names = string.Join(", ", fit.Select(m => m.Id));
        LocalModel model;
        if (chosen is not null)
        {
            model = models.Find(m => m.Id.Equals(chosen, StringComparison.OrdinalIgnoreCase))
                ?? throw new LemonadeException($"Lemonade has no model {chosen}. " + (names.Length > 0 ? $"These are downloaded and can work on files: {names}." : "Download it in Lemonade first."));
            if (model.Cloud) throw new LemonadeException($"{model.Id} runs in the cloud, not on your computer. Choose one that Lemonade runs itself{(names.Length > 0 ? $": {names}" : "")}.");
        }
        else if (fit.Count == 0) throw new LemonadeException("Lemonade has no model that can work on files yet. Download one in Lemonade that is marked for tool calling, such as Qwen4-35B-A3B-GGUF.");
        else model = loaded.Select(l => fit.Find(m => m.Id == l)).OfType<LocalModel>().FirstOrDefault() ?? (fit.Count == 1 ? fit[0]
            : throw new LemonadeException($"Lemonade has more than one model: {names}. Choose one as this project's model (/project model {fit[0].Id}), or load one in Lemonade."));
        if (loaded.Contains(model.Id)) return model;

        loads(model.Id);
        using (await Ask("v1/load", JsonSerializer.Serialize(new { model_name = model.Id }), cancel)) { }
        // How much it takes in one request is only known now: Lemonade goes by what fits into the memory.
        return (await Models(cancel)).Find(m => m.Id == model.Id) ?? model;
    }

    // ---------- asking it ----------

    // Never through a proxy: what is asked goes to the server the user chose, and nowhere else.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>A client for one model. It waits as long as it takes: a model on one's own computer may think for minutes, and answers one request after the other.</summary>
    public IChatClient Client(string model)
        => new OpenAIClient(new ApiKeyCredential(key is { Length: > 0 } ? key : "none"), new OpenAIClientOptions
        {
            Endpoint = new Uri(address, "v1"), Transport = new HttpClientPipelineTransport(Http), NetworkTimeout = Timeout.InfiniteTimeSpan, RetryPolicy = new ClientRetryPolicy(0),
        }).GetChatClient(model).AsIChatClient();

    /// <param name="body">What to post, as JSON; null to only ask.</param>
    private async Task<JsonDocument> Ask(string path, string? body, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, new Uri(address, path));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        if (key is { Length: > 0 }) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var answer = await Http.SendAsync(request, cancel).ConfigureAwait(false);
            var text = await answer.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
            if (body is null && answer.StatusCode == HttpStatusCode.NotFound) throw SpeaksOtherwise();
            if (!answer.IsSuccessStatusCode) throw new LemonadeException(Told((int)answer.StatusCode, text));
            return JsonDocument.Parse(text);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException) { throw Problem(e); }
    }

    private LemonadeException NotRunning() => new($"Lemonade isn't running: nothing answers at {Shown}. Start it, and send the prompt again. The project's settings have its address.") { Silent = true };

    private LemonadeException SpeaksOtherwise() => new($"What answers at {Shown} isn't Lemonade.");

    /// <summary>What went wrong while it was asked, in words for the user.</summary>
    public LemonadeException Problem(Exception e) => e switch
    {
        LemonadeException told => told,
        AggregateException { InnerException: { } one } => Problem(one),
        ClientResultException { Status: > 0 } r => new(Told(r.Status, r.GetRawResponse()?.Content?.ToString() ?? r.Message)),
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError } => NotRunning(),
        HttpRequestException or IOException or ClientResultException => new($"Lemonade stopped answering: {e.Message}"),
        JsonException => SpeaksOtherwise(),
        _ => new($"The model couldn't be asked: {e.Message}"),
    };

    private static string Told(int status, string body)
    {
        if (status == (int)HttpStatusCode.Unauthorized) return "Lemonade wants a key: set LEMONADE_API_KEY to the one it was started with, and open spaice again.";
        var why = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var error))
                why = error.ValueKind == JsonValueKind.String ? error.GetString()! : Text(error, "message") ?? body;
        }
        catch (JsonException) { }
        why = Base.Words.OneLine(why, 600);
        return $"Lemonade answered with an error ({status}): {why}" + (why.Contains("context", StringComparison.OrdinalIgnoreCase) ? " Give the model a larger context size (ctx_size) in Lemonade." : "");
    }

    private static List<JsonElement> List(JsonElement of, string name)
        => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];

    private static string? Text(JsonElement of, string name) => Base.JsonReply.Text(of, name);

    private static int? Number(JsonElement of, string name)
        => of.ValueKind == JsonValueKind.Object && of.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var value) && value > 0 ? value : null;
}

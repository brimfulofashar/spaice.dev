using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using spaice.dev.App.Agents;

namespace spaice.dev.App.Tests;

/// <summary>A server that speaks as Lemonade does, over HTTP, with a model that says what the test has written down for it.</summary>
public sealed class FakeLemonade : IDisposable
{
    public const string Model = "Qwen4-Test-GGUF";

    private readonly HttpListener _http = new();

    public FakeLemonade()
    {
        using (var free = new TcpListener(IPAddress.Loopback, 0))
        {
            free.Start();
            Address = new($"http://127.0.0.1:{((IPEndPoint)free.LocalEndpoint).Port}/");
        }
        _http.Prefixes.Add(Address.ToString());
        _http.Start();
        _ = Listen();
    }

    public Uri Address { get; }

    public Lemonade Server => new(Address);

    /// <summary>What /v1/models lists.</summary>
    public List<object> Models { get; set; } = [Listed(Model)];

    public List<string> Loaded { get; } = [Model];

    /// <summary>Whether it is Lemonade; otherwise only a server that has a list of models too.</summary>
    public bool Speaks { get; set; } = true;

    /// <summary>The key it wants; null for none.</summary>
    public string? Key { get; set; }

    /// <summary>What the model answers, one after the other: the lines of the stream, given what it was asked.</summary>
    public Queue<Func<JsonNode, IEnumerable<string>>> Answers { get; } = [];

    /// <summary>What it was asked, in full.</summary>
    public List<JsonNode> Asked { get; } = [];

    public static object Listed(string id, int context = 65_536, string recipe = "llamacpp", params string[] labels)
        => new { id, recipe, downloaded = true, context_length = context, labels = labels.Length > 0 ? labels : ["chat", "tool-calling"] };

    // ---------- what a model says ----------

    public FakeLemonade Says(string text, string finish = "stop") { Answers.Enqueue(_ => Said(text, finish)); return this; }

    public FakeLemonade Uses(string tool, object given, string? before = null) => Writes(tool, JsonSerializer.Serialize(given), before);

    /// <summary>Uses a tool with what may be no JSON.</summary>
    public FakeLemonade Writes(string tool, string given, string? before = null, string finish = "tool_calls")
    {
        Answers.Enqueue(_ => [.. before is null ? [] : new[] { Chunk(new { content = before }) },
            Chunk(new { tool_calls = new[] { new { index = 0, id = "call_" + Guid.NewGuid().ToString("N")[..8], type = "function", function = new { name = tool, arguments = "" } } } }),
            .. given.Chunk(40).Select(x => Chunk(new { tool_calls = new[] { new { index = 0, function = new { arguments = new string(x) } } } })), Chunk(new { }, finish), "[DONE]"]);
        return this;
    }

    public static IEnumerable<string> Said(string text, string finish = "stop")
        => [Chunk(new { role = "assistant", reasoning_content = "Let me think." }), .. text.Chunk(20).Select(x => Chunk(new { content = new string(x) })), Chunk(new { }, finish), "[DONE]"];

    private static string Chunk(object delta, string? finish = null)
        => JsonSerializer.Serialize(new { id = "chatcmpl-1", @object = "chat.completion.chunk", created = 1, model = Model, choices = new[] { new { index = 0, delta, finish_reason = finish } } });

    /// <summary>The messages of a request, each as "role: what it holds".</summary>
    public static List<string> Messages(JsonNode asked)
        => asked["messages"]!.AsArray().Select(m => $"{m!["role"]}: {(m["content"] is JsonArray parts ? string.Concat(parts.Select(p => p!["text"])) : m["content"])}{m["tool_calls"]?[0]?["function"]?["arguments"]}").ToList();

    /// <summary>What came of the tool that was used last, as the model is told.</summary>
    public string LastResult => Messages(Asked[^1]).Last(m => m.StartsWith("tool: "))["tool: ".Length..];

    public static List<string> Tools(JsonNode asked) => asked["tools"]?.AsArray().Select(t => t!["function"]!["name"]!.ToString()).Order(StringComparer.Ordinal).ToList() ?? [];

    // ---------- the server ----------

    private async Task Listen()
    {
        while (_http.IsListening)
            try { _ = Answer(await _http.GetContextAsync()); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
    }

    private async Task Answer(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            var body = await new StreamReader(request.InputStream, Encoding.UTF8).ReadToEndAsync();
            if (Key is not null && request.Headers["Authorization"] != "Bearer " + Key) { await Send(401, new { error = new { message = "no key" } }); return; }
            switch (request.Url!.AbsolutePath)
            {
                case "/v1/models": await Send(200, new { @object = "list", data = Models }); return;
                case "/v1/health" when Speaks: await Send(200, new { status = "ok", model_loaded = Loaded.LastOrDefault(), all_models_loaded = Loaded.Select(m => new { model_name = m }) }); return;
                case "/v1/load": Loaded.Add(JsonNode.Parse(body)!["model_name"]!.ToString()); await Send(200, new { status = "success" }); return;
                case "/v1/chat/completions":
                    var asked = JsonNode.Parse(body)!;
                    Asked.Add(asked);
                    if (!Answers.TryDequeue(out var answer)) { await Send(500, new { error = new { message = "The test has no answer for this." } }); return; }
                    IEnumerable<string> lines;
                    try { lines = answer(asked); }
                    catch (InvalidOperationException e) { await Send(400, new { error = new { message = e.Message } }); return; }
                    response.ContentType = "text/event-stream";
                    response.SendChunked = true;
                    foreach (var line in lines)
                    {
                        await response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes($"data: {line}\n\n"));
                        await response.OutputStream.FlushAsync();
                    }
                    response.Close();
                    return;
                default: await Send(404, new { error = "nothing there" }); return;
            }
        }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or IOException) { /* whoever asked has gone */ }

        async Task Send(int status, object what)
        {
            (response.StatusCode, response.ContentType) = (status, "application/json");
            await response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(what));
            response.Close();
        }
    }

    public void Dispose() => _http.Close();
}

using System.Net;
using System.Net.Http.Headers;
using System.Text;

namespace VersionControl.Git;

/// <summary>Authentication was required or supplied credentials were rejected.</summary>
internal sealed class GitAuthenticationException : IOException
{
    internal GitAuthenticationException() : base("Git service authentication failed.") { }
}

internal sealed class HttpsConnection : IGitConnection
{
    private readonly Uri _repository;
    private readonly HttpClient _client;
    private readonly IGitCredentialProvider? _credentials;
    private GitCredential? _credential;
    private HttpResponseMessage? _response;
    private readonly string _service;

    internal HttpsConnection(string url, GitTransferOptions options, bool push)
    {
        _service = push ? "git-receive-pack" : "git-upload-pack";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0 || url.Any(char.IsControl))
            throw new ArgumentException("Expected an HTTPS repository URL without embedded credentials or query.");
        _repository = uri;
        _credentials = options.Credentials;
        _client = options.HttpHandler is { } handler ? new HttpClient(handler, disposeHandler: false) :
            new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
    }

    public ValueTask<Stream> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken token) =>
        RequestAsync(request, null, token);

    public ValueTask<Stream> SendAsync(Stream commands, CancellationToken token) =>
        RequestAsync(default, commands, token);

    private async ValueTask<Stream> RequestAsync(ReadOnlyMemory<byte> request, Stream? commands, CancellationToken token)
    {
        bool advertise = request.IsEmpty && commands == null;
        string endpoint = _repository.AbsoluteUri.TrimEnd('/') + (advertise ?
            "/info/refs?service=" + _service : "/" + _service);
        string expected = $"application/x-{_service}-" + (advertise ? "advertisement" : "result");
        for (int attempt = 0; attempt < 2; attempt++)
        {
            _response?.Dispose();
            using var message = new HttpRequestMessage(advertise ? HttpMethod.Get : HttpMethod.Post, endpoint);
            if (_service == "git-upload-pack") message.Headers.Add("Git-Protocol", "version=2");
            message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(expected));
            if (!advertise)
            {
                message.Content = commands == null ? new ReadOnlyMemoryContent(request) : new PushContent(commands);
                message.Content.Headers.ContentType = new MediaTypeHeaderValue($"application/x-{_service}-request");
            }
            if (_credential != null)
            {
                string basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_credential.User}:{_credential.Password}"));
                message.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            }
            _response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (_response.StatusCode == HttpStatusCode.Unauthorized)
            {
                token.ThrowIfCancellationRequested();
                if (_credential != null)
                    await _credentials!.EraseAsync(_repository, _credential, token).ConfigureAwait(false);
                else if (_credentials != null &&
                    _response.Headers.WwwAuthenticate.Any(h => h.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase)))
                {
                    _credential = await _credentials.GetAsync(_repository, token).ConfigureAwait(false);
                    if (_credential != null) continue;
                }
                throw new GitAuthenticationException();
            }
            if (_response.StatusCode != HttpStatusCode.OK)
                throw new HttpRequestException("Git service request failed.", null, _response.StatusCode);
            if (!string.Equals(_response.Content.Headers.ContentType?.MediaType, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Unexpected smart Git content type.");
            return await _response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        }
        throw new GitAuthenticationException();
    }

    // Borrow the seekable request across a Basic challenge. No buffering of
    // a potentially large compressed pack in managed memory.
    private sealed class PushContent(Stream source) : HttpContent
    {
        protected override bool TryComputeLength(out long length)
        {
            length = source.Length;
            return true;
        }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, default);
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken token)
        {
            source.Position = 0;
            return source.CopyToAsync(stream, 65536, token);
        }
    }

    public ValueTask CompleteAsync(CancellationToken token) => _credential == null
        ? ValueTask.CompletedTask : _credentials!.StoreAsync(_repository, _credential, token);

    public ValueTask DisposeAsync()
    {
        _response?.Dispose();
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}

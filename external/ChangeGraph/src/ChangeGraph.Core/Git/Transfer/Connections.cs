using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using ChangeGraph.Storage;
using Lokad.Git;

namespace ChangeGraph.Git.Transfer;

/// <summary>Where a login for an address comes from: "user:password".</summary>
public interface ILogins
{
    string? Get(string address);
    void Told(string address, string login, bool right);
}

/// <summary>A way to one of the two services of another repository.</summary>
internal interface IConnection : IDisposable
{
    /// <summary>What the other side says first.</summary>
    Stream Greeting();

    /// <summary>Sends a request, which may be read again from its start, and gives the answer.</summary>
    Stream Ask(Stream request);

    /// <summary>Says that there is nothing more to ask, and looks whether all went well.</summary>
    void End();
}

internal static class Connection
{
    public static IConnection To(string url, string service, string? folder, ILogins? logins, string? ssh)
    {
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return new HttpConnection(url, service, logins);
        if (GitSshRequest.IsSsh(url))
            try { return new SshConnection(GitSshRequest.Parse(url, service == GitService.Upload ? GitSshService.UploadPack : GitSshService.ReceivePack), ssh); }
            catch (ArgumentException) { throw new CgException($"{url} is not an address that ssh knows"); }
        if (url.StartsWith("git://", StringComparison.OrdinalIgnoreCase)) throw new CgException("git:// addresses say nothing about who is asking and are no longer in use; use https:// or ssh");
        var path = url.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? new Uri(url).LocalPath : Path.GetFullPath(url, folder ?? Environment.CurrentDirectory);
        return new FolderConnection(path, service);
    }

    /// <summary>The address without a password in it, to show to people.</summary>
    public static string Shown(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.UserInfo.Contains(':') ? url.Replace(u.UserInfo + "@", "", StringComparison.Ordinal) : url;
}

/// <summary>Another repository on this computer, or on a drive that it sees.</summary>
internal sealed class FolderConnection : IConnection
{
    private readonly GitService _there;
    private readonly string _service;
    private GitAnswer? _answer;

    public FolderConnection(string path, string service)
    {
        if (GitRepo.At(path) is not { } folder) throw new CgException($"{path} is not a git repository");
        (_there, _service) = (new GitService(folder), service);
    }

    public Stream Greeting() => new MemoryStream(_there.Greeting(_service, _service == GitService.Upload ? "version=2" : null, http: false));

    public Stream Ask(Stream request)
    {
        _answer?.Dispose();
        _answer = _service == GitService.Upload ? _there.Send(request, "version=2") : _there.Take(request);
        var file = Scratch.CreateFile(65536);
        _answer.CopyTo(file).GetAwaiter().GetResult();
        file.Position = 0;
        return file;
    }

    public void End() { }
    public void Dispose() => _answer?.Dispose();
}

internal sealed class HttpConnection : IConnection
{
    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly string _service;
    private readonly ILogins? _logins;
    private string _at;
    private string? _login;
    private readonly string _user;
    private HttpResponseMessage? _answer;

    public HttpConnection(string url, string service, ILogins? logins)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new CgException($"{url} is not an address");
        (_at, _login) = Split(uri);
        (_service, _logins, _user) = (service, logins, uri.UserInfo.Contains(':') ? "" : uri.UserInfo);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("git/2.0 (ChangeGraph)"); // some servers answer others with a web page
        if (service == GitService.Upload) _http.DefaultRequestHeaders.Add("Git-Protocol", "version=2");
    }

    /// <summary>The address by itself, and the login that is written in it.</summary>
    public static (string At, string? Login) Split(Uri uri)
        => (new UriBuilder(uri) { UserName = "", Password = "", Query = "", Fragment = "" }.Uri.AbsoluteUri.TrimEnd('/'), uri.UserInfo.Contains(':') ? Uri.UnescapeDataString(uri.UserInfo) : null);

    public Stream Greeting()
    {
        const string asked = "/info/refs";
        for (var hops = 0; ; hops++)
        {
            var answer = Send(() => new HttpRequestMessage(HttpMethod.Get, $"{_at}{asked}?service={_service}"));
            if ((int)answer.StatusCode is < 300 or >= 400 || answer.Headers.Location is not { } to) return Read(answer, "advertisement");
            // A project that has moved. A login is for the server it was given for.
            to = new Uri(new Uri(_at + asked), to);
            var path = to.GetLeftPart(UriPartial.Path);
            if (hops == 5 || !path.EndsWith(asked, StringComparison.Ordinal) || to.Scheme != "https" && _at.StartsWith("https:", StringComparison.Ordinal)) throw new CgException($"{_at} leads to {path}, which is not a git repository");
            if (to.Authority != new Uri(_at).Authority) _login = null;
            _at = path[..^asked.Length];
        }
    }

    public Stream Ask(Stream request)
        => Read(Send(() =>
        {
            request.Position = 0;
            var message = new HttpRequestMessage(HttpMethod.Post, $"{_at}/{_service}") { Content = new StreamContent(new Kept(request)) };
            message.Content.Headers.ContentType = new MediaTypeHeaderValue($"application/x-{_service}-request");
            message.Content.Headers.ContentLength = request.Length;
            return message;
        }), "result");

    private HttpResponseMessage Send(Func<HttpRequestMessage> message)
    {
        var asked = false;
        while (true)
        {
            _answer?.Dispose();
            var m = message();
            m.Headers.Accept.ParseAdd("*/*");
            if (_login != null) m.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(_login)));
            try { _answer = _http.Send(m, HttpCompletionOption.ResponseHeadersRead); }
            catch (HttpRequestException e) { throw new CgException($"{_at} cannot be reached: {(e.InnerException ?? e).Message}"); }
            if (_answer.StatusCode != HttpStatusCode.Unauthorized)
            {
                if (asked && _answer.IsSuccessStatusCode) _logins?.Told(_at, _login!, true);
                return _answer;
            }
            if (asked) _logins?.Told(_at, _login!, false);
            if (_login != null || !_answer.Headers.WwwAuthenticate.Any(h => h.Scheme.Equals("Basic", StringComparison.OrdinalIgnoreCase))) throw Refused();
            _login = _logins?.Get(_user.Length > 0 ? _at.Replace("://", $"://{_user}@", StringComparison.Ordinal) : _at) ?? throw new CgException($"{_at} wants a login, or is not there");
            asked = true;
        }
    }

    private CgException Refused() => new(_login != null ? $"{_at} does not accept this login" + (new Uri(_at).Host is "github.com" or "gitlab.com" or "bitbucket.org" or "dev.azure.com" ? "; it wants an access token in place of the password" : "") : $"{_at} wants a login of a kind that cg does not know");

    private Stream Read(HttpResponseMessage answer, string what)
    {
        if (answer.StatusCode is HttpStatusCode.NotFound) throw new CgException($"{_at} is not there" + (_login == null ? "" : ", or this login may not see it"));
        if (answer.StatusCode is HttpStatusCode.Forbidden) throw new CgException($"{_at} does not let you do this" + Said(answer));
        if (!answer.IsSuccessStatusCode) throw new CgException($"{_at} answered: {(int)answer.StatusCode} {answer.ReasonPhrase}" + Said(answer));
        if (answer.Content.Headers.ContentType?.MediaType != $"application/x-{_service}-{what}") throw new CgException($"{_at} is not a git repository");
        return new BufferedStream(answer.Content.ReadAsStream(), 65536);
    }

    /// <summary>The server's own words for why it refuses, when it gives them as plain text or in git's own way ("ERR why"). They are shown to the user, so nothing in them may steer the terminal.</summary>
    private string Said(HttpResponseMessage answer)
    {
        var kind = answer.Content.Headers.ContentType?.MediaType ?? "";
        var git = kind.StartsWith($"application/x-{_service}-", StringComparison.Ordinal);
        if (!git && kind != "text/plain") return "";
        try
        {
            var bytes = new byte[2000];
            using var from = answer.Content.ReadAsStream();
            var text = Encoding.UTF8.GetString(bytes, 0, from.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false));
            if (git)
            {
                var err = text.IndexOf("ERR ", StringComparison.Ordinal);
                if (err is not (0 or 4)) return "";
                text = text[(err + 4)..];
            }
            text = string.Join(' ', new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return text.Length == 0 ? "" : $": {(text.Length > 500 ? text[..500] + "..." : text)}";
        }
        catch (Exception e) when (e is IOException or HttpRequestException) { return ""; }
    }

    public void End() { }

    public void Dispose()
    {
        _answer?.Dispose();
        _http.Dispose();
    }

    /// <summary>A stream that stays open when a request that used it is done.</summary>
    private sealed class Kept(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => inner.Read(buffer);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Another computer, by the ssh program: it knows the user's keys, and speaks to the user when it has to.</summary>
internal sealed class SshConnection : IConnection
{
    private readonly Process _ssh;
    private readonly string _host;
    private readonly Stream _from;
    private bool _ended;

    private static bool NoAnswers => Command.Hidden && Environment.GetEnvironmentVariable("SSH_ASKPASS") is not { Length: > 0 };

    public SshConnection(GitSshRequest to, string? command)
    {
        _host = to.Host;
        var words = Command.Words(Environment.GetEnvironmentVariable("GIT_SSH_COMMAND") is { Length: > 0 } c ? c : command ?? "ssh");
        if (words.Count == 0) words.Add("ssh");
        var start = Command.Talk(words[0]);
        foreach (var w in words.Skip(1)) start.ArgumentList.Add(w);
        // With nowhere to ask, it would wait for an answer for ever.
        if (NoAnswers) foreach (var w in new[] { "-o", "BatchMode=yes" }) start.ArgumentList.Add(w);
        if (to.ProtocolVersion == 2)
        {
            start.Environment["GIT_PROTOCOL"] = "version=2";
            foreach (var w in new[] { "-o", "SendEnv=GIT_PROTOCOL" }) start.ArgumentList.Add(w);
        }
        if (to.Port is { } port) foreach (var w in new[] { "-p", port.ToString() }) start.ArgumentList.Add(w);
        start.ArgumentList.Add(to.User == null ? to.Host : $"{to.User}@{to.Host}");
        start.ArgumentList.Add(to.Command);
        try { _ssh = Process.Start(start)!; }
        catch (System.ComponentModel.Win32Exception) { throw new CgException($"'{words[0]}' is not there: the ssh program is needed for this address (in Windows: Settings, Optional features, OpenSSH Client). An https:// address works without it"); }
        _from = new BufferedStream(_ssh.StandardOutput.BaseStream, 65536);
    }

    public Stream Greeting()
    {
        // Nothing at all: it has told the user why, on its own.
        var one = _from.ReadByte();
        if (one < 0) { _ended = true; _ssh.WaitForExit(); throw new CgException($"{_host} did not let us in, or has no such repository" + (NoAnswers ? $". ssh cannot ask anything from here: 'ssh {_host}' in a terminal shows what it wants to know, and a key with a passphrase has to be in ssh-agent" : "")); }
        return new Rest((byte)one, _from);
    }

    public Stream Ask(Stream request)
    {
        try
        {
            request.CopyTo(_ssh.StandardInput.BaseStream, 65536);
            _ssh.StandardInput.BaseStream.Flush();
        }
        catch (IOException) { /* what it has to say about it is in its answer */ }
        return _from;
    }

    public void End()
    {
        if (_ended) return;
        _ended = true;
        try { _ssh.StandardInput.BaseStream.Write("0000"u8); _ssh.StandardInput.Close(); } catch (IOException) { /* it had ended already */ }
        _from.CopyTo(Stream.Null);
        _ssh.WaitForExit();
        if (_ssh.ExitCode != 0) throw new CgException($"ssh to {_host} ended with an error ({_ssh.ExitCode})");
    }

    public void Dispose()
    {
        if (!_ended && !_ssh.HasExited) try { _ssh.Kill(); } catch (InvalidOperationException) { }
        _ssh.Dispose();
    }

    /// <summary>A stream of which one byte has been read already.</summary>
    private sealed class Rest(byte first, Stream then) : Stream
    {
        private bool _given;
        public override int Read(Span<byte> buffer)
        {
            if (_given || buffer.Length == 0) return then.Read(buffer);
            _given = true;
            buffer[0] = first;
            return 1;
        }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

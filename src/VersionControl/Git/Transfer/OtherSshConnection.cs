namespace VersionControl.Git;

/// <summary>Application-owned SSH authentication and host verification. Providers may be shared.</summary>
internal interface IGitSshTransport
{
    /// <summary>Verify the host, authenticate, request GIT_PROTOCOL where supported and open the fixed service command.</summary>
    ValueTask<IGitSshSession> OpenAsync(GitSshRequest request, CancellationToken cancellationToken);
}

/// <summary>One service channel owned by this library. Cancellation and disposal must unblock
/// pending I/O on this channel without interrupting other sessions.</summary>
internal interface IGitSshSession : IAsyncDisposable
{
    /// <summary>Binary input to the remote command.</summary>
    Stream StandardInput { get; }
    /// <summary>Binary output from the remote command.</summary>
    Stream StandardOutput { get; }
    /// <summary>Diagnostics, kept separate from protocol data.</summary>
    Stream StandardError { get; }
    /// <summary>Send input EOF without closing the output side.</summary>
    ValueTask CompleteInputAsync(CancellationToken cancellationToken);
    /// <summary>Return the remote exit status or throw on transport failure.</summary>
    ValueTask<int> WaitForExitAsync(CancellationToken cancellationToken);
}

/// <summary>The authenticated remote command reported a nonzero exit status.</summary>
internal sealed class GitSshExitException : IOException
{
    internal GitSshExitException(int status) : base($"The remote Git service exited with status {status}.") =>
        ExitStatus = status;
    /// <summary>Exit code reported by the remote service.</summary>
    public int ExitStatus { get; }
}

internal sealed class SshConnection : IGitConnection
{
    private readonly IGitSshSession _session;
    private readonly CancellationTokenSource _stop;
    private readonly Task _diagnostics;
    private bool _completed;
    private bool _sent;

    private SshConnection(IGitSshSession session, CancellationToken token)
    {
        _session = session;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        _diagnostics = DrainAsync(session.StandardError, _stop.Token);
    }

    internal static async Task<SshConnection> OpenAsync(IGitSshTransport? provider, GitSshRequest request,
        CancellationToken token)
    {
        if (provider == null) throw new NotSupportedException("SSH requires an application-supplied transport.");
        token.ThrowIfCancellationRequested();
        var session = await provider.OpenAsync(request, token).ConfigureAwait(false);
        try { return new(session, token); }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask<Stream> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken token)
    {
        if (!request.IsEmpty)
        {
            await _session.StandardInput.WriteAsync(request, token).ConfigureAwait(false);
            await _session.StandardInput.FlushAsync(token).ConfigureAwait(false);
        }
        return _session.StandardOutput;
    }

    public async ValueTask<Stream> SendAsync(Stream commands, CancellationToken token)
    {
        await commands.CopyToAsync(_session.StandardInput, 65536, token).ConfigureAwait(false);
        await _session.StandardInput.FlushAsync(token).ConfigureAwait(false);
        await _session.CompleteInputAsync(token).ConfigureAwait(false);
        _sent = true;
        return _session.StandardOutput;
    }

    public async ValueTask CompleteAsync(CancellationToken token)
    {
        if (_completed) return;
        _completed = true;
        if (!_sent) await _session.CompleteInputAsync(token).ConfigureAwait(false);
        await DrainAsync(_session.StandardOutput, token).ConfigureAwait(false);
        int status = await _session.WaitForExitAsync(token).ConfigureAwait(false);
        await _diagnostics.ConfigureAwait(false);
        if (status != 0) throw new GitSshExitException(status);
    }

    private static async Task DrainAsync(Stream source, CancellationToken token)
    {
        var buffer = new byte[8192];
        while (await source.ReadAsync(buffer, token).ConfigureAwait(false) != 0)
            token.ThrowIfCancellationRequested();
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _session.DisposeAsync().ConfigureAwait(false); }
        finally
        {
            try { await _diagnostics.ConfigureAwait(false); }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException) { }
            finally { _stop.Dispose(); }
        }
    }
}

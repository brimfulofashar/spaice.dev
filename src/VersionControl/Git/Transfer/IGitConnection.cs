namespace VersionControl.Git;

// The connection owns response streams until the next request or disposal.
internal interface IGitConnection : IAsyncDisposable
{
    ValueTask<Stream> ExchangeAsync(ReadOnlyMemory<byte> request, CancellationToken token);
    ValueTask<Stream> SendAsync(Stream commands, CancellationToken token);
    ValueTask CompleteAsync(CancellationToken token);

    // Both transports support upload-pack and receive-pack. A local URL goes
    // directly to the repository, without creating a protocol connection.
    internal static async Task<IGitConnection?> OpenAsync(string url, GitTransferOptions? transfer,
        CancellationToken token, bool push = false)
    {
        if (GitSshRequest.IsSsh(url))
        {
            var service = push ? GitSshService.ReceivePack : GitSshService.UploadPack;
            return await SshConnection.OpenAsync(transfer?.SshTransport, GitSshRequest.Parse(url, service), token)
                .ConfigureAwait(false);
        }
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return new HttpsConnection(url, transfer ?? new(), push);
        return null;
    }
}

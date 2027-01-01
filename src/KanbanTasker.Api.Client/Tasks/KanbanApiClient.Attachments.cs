using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security;
using System.Text;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    private const string BlockTransferMode = "block";
    private const int DefaultBlockSizeBytes = 8 * 1024 * 1024;
    private const int DefaultBlockUploadConcurrency = 2;
    private static readonly HttpClient SharedBlobTransferHttpClient = new();
    private readonly HttpClient _blobTransferHttpClient = SharedBlobTransferHttpClient;

    public async Task<IReadOnlyList<TaskAttachmentDto>> GetAttachmentsAsync(
        int workspaceId,
        int taskId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(page => GetTaskAttachmentsPageAsync(workspaceId, taskId, page,
            cancellationToken, accountAccessToken), cancellationToken);

    public async Task<TaskAttachmentDto> UploadAttachmentAsync(
        int workspaceId,
        int taskId,
        Stream content,
        string fileName,
        string contentType,
        string? clientUploadId = null,
        Action<int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        return await UploadAttachmentAsync(
            workspaceId,
            taskId,
            content,
            fileName,
            contentType,
            clientUploadId,
            onProgress is null
                ? null
                : progress => onProgress(progress.Percent),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TaskAttachmentDto> UploadAttachmentAsync(
        int workspaceId,
        int taskId,
        Stream content,
        string fileName,
        string contentType,
        string? clientUploadId,
        Action<AttachmentTransferProgress>? onProgress,
        CancellationToken cancellationToken = default,
        string? expectedSha256 = null,
        string? accountAccessToken = null)
    {
        if (!content.CanSeek)
        {
            throw new InvalidOperationException("Attachment uploads require a seekable stream so the expected size can be validated.");
        }

        var totalBytes = content.Length;

        var uploadSession = await StartAttachmentUploadAsync(
            workspaceId,
            taskId,
            new CreateAttachmentUploadRequestDto
            {
                FileName = fileName,
                ContentType = contentType,
                SizeBytes = totalBytes,
                ClientUploadId = clientUploadId,
                Sha256 = expectedSha256 ?? string.Empty
            },
            cancellationToken, accountAccessToken);

        try
        {
            onProgress?.Invoke(AttachmentTransferProgress.ForPhase(AttachmentTransferProgress.Preparing, totalBytes, 0));
            if (string.IsNullOrWhiteSpace(uploadSession.UploadUrl))
            {
                return uploadSession.Attachment;
            }

            if (content.CanSeek)
            {
                content.Position = 0;
            }

            await UploadBlobContentAsync(uploadSession, content, contentType, onProgress, cancellationToken).ConfigureAwait(false);
            onProgress?.Invoke(AttachmentTransferProgress.ForPhase(AttachmentTransferProgress.Verifying, totalBytes, 100));
            var completed = await CompleteAttachmentUploadAsync(
                workspaceId,
                taskId,
                uploadSession.Attachment.Id,
                new CompleteAttachmentUploadRequestDto { SizeBytes = totalBytes, Sha256 = expectedSha256 ?? string.Empty },
                cancellationToken, accountAccessToken).ConfigureAwait(false);
            onProgress?.Invoke(AttachmentTransferProgress.ForPhase(AttachmentTransferProgress.Complete, totalBytes, 100));
            return completed;
        }
        catch
        {
            await TryCancelAttachmentUploadAsync(workspaceId, taskId, uploadSession.Attachment.Id, CancellationToken.None, accountAccessToken);
            throw;
        }
    }

    public async Task DownloadAttachmentAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        Stream destination,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        var link = await CreateAttachmentDownloadLinkAsync(workspaceId, taskId, attachmentId, cancellationToken, accountAccessToken);
        await DownloadBlobAsync(link.DownloadUrl, destination, cancellationToken);
    }

    public async Task DownloadOffboardingAttachmentAsync(
        int attachmentId,
        Stream destination,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        var link = await CreateOffboardingAttachmentDownloadLinkAsync(attachmentId, cancellationToken, accountAccessToken);
        await DownloadBlobAsync(link.DownloadUrl, destination, cancellationToken);
    }

    public async Task<AttachmentUploadSessionDto> StartAttachmentUploadAsync(
        int workspaceId,
        int taskId,
        CreateAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments/uploads",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AttachmentUploadSessionDto>(cancellationToken))!;
    }

    public async Task<TaskAttachmentDto> CompleteAttachmentUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CompleteAttachmentUploadRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments/{attachmentId}/complete",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<TaskAttachmentDto>(cancellationToken))!;
    }

    public async Task CancelAttachmentUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments/{attachmentId}/cancel",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<AttachmentDownloadLinkDto> CreateAttachmentDownloadLinkAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments/{attachmentId}/download-link",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AttachmentDownloadLinkDto>(cancellationToken))!;
    }

    public async Task<AttachmentDownloadLinkDto> CreateOffboardingAttachmentDownloadLinkAsync(
        int attachmentId,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            $"api/v1/workspace-exports/offboarding/attachments/{attachmentId}/download-link");
        if (accountAccessToken is not null) request.Options.Set(ApiRequestOptions.PinnedAccessToken, accountAccessToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AttachmentDownloadLinkDto>(cancellationToken))!;
    }

    public async Task DeleteAttachmentAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete,
            $"api/v1/workspaces/{workspaceId}/tasks/{taskId}/attachments/{attachmentId}",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteAttachmentAsync(
        int workspaceId,
        int attachmentId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync(
            $"api/v1/workspaces/{workspaceId}/attachments/{attachmentId}",
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private async Task UploadBlobContentAsync(
        AttachmentUploadSessionDto session,
        Stream content,
        string contentType,
        Action<AttachmentTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        if (string.Equals(session.TransferMode, BlockTransferMode, StringComparison.OrdinalIgnoreCase))
        {
            await PutBlockBlobAsync(session, content, contentType, onProgress, cancellationToken).ConfigureAwait(false);
            return;
        }

        await PutBlobAsync(session, content, contentType, onProgress, cancellationToken).ConfigureAwait(false);
    }

    private async Task PutBlobAsync(
        AttachmentUploadSessionDto session,
        Stream content,
        string contentType,
        Action<AttachmentTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var totalBytes = content.CanSeek ? content.Length : 0L;
        var uploadTimer = Stopwatch.StartNew();
        Debug.WriteLine($"[AttachmentUpload] Single upload start. AttachmentId={session.Attachment.Id}; Bytes={totalBytes:N0}.");
        using var request = new HttpRequestMessage(HttpMethod.Put, session.UploadUrl);
        foreach (var header in session.RequiredHeaders)
        {
            if (header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        request.Content = new ProgressHttpContent(
            new StreamContent(content),
            progress => onProgress?.Invoke(AttachmentTransferProgress.ForUpload(progress.BytesTransferred, progress.TotalBytes)));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(
            string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);

        using var response = await _blobTransferHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        uploadTimer.Stop();
        Debug.WriteLine($"[AttachmentUpload] Single upload complete. AttachmentId={session.Attachment.Id}; Bytes={totalBytes:N0}; ElapsedMs={uploadTimer.ElapsedMilliseconds:N0}; Rate={FormatBytesPerSecond(totalBytes, uploadTimer.Elapsed)}.");
        onProgress?.Invoke(AttachmentTransferProgress.ForUpload(totalBytes, totalBytes));
    }

    private async Task PutBlockBlobAsync(
        AttachmentUploadSessionDto session,
        Stream content,
        string contentType,
        Action<AttachmentTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        var blockSize = session.BlockSizeBytes > 0 ? session.BlockSizeBytes : DefaultBlockSizeBytes;
        var concurrency = Math.Clamp(
            session.BlockUploadConcurrency <= 0 ? DefaultBlockUploadConcurrency : session.BlockUploadConcurrency,
            1,
            4);
        var blockIds = new List<string>();
        var inFlight = new List<Task<BlockUploadResult>>();
        var inFlightBytes = new Dictionary<int, long>();
        var progressGate = new object();
        var blockIndex = 0;
        var uploadedBytes = 0L;
        var totalBytes = content.CanSeek ? content.Length : 0L;
        var uploadTimer = Stopwatch.StartNew();
        Debug.WriteLine($"[AttachmentUpload] Block upload start. AttachmentId={session.Attachment.Id}; Bytes={totalBytes:N0}; BlockSize={blockSize:N0}; Concurrency={concurrency}.");

        void ReportBlockProgress(int index, long bytesTransferred)
        {
            if (totalBytes <= 0)
            {
                return;
            }

            lock (progressGate)
            {
                inFlightBytes[index] = bytesTransferred;
                var transferred = Math.Min(totalBytes, uploadedBytes + inFlightBytes.Values.Sum());
                onProgress?.Invoke(AttachmentTransferProgress.ForUpload(transferred, totalBytes));
            }
        }

        async Task CompleteOneBlockAsync(Task<BlockUploadResult> completedTask)
        {
            var result = await completedTask.ConfigureAwait(false);
            lock (progressGate)
            {
                uploadedBytes += result.BytesRead;
                inFlightBytes.Remove(result.BlockIndex);
            }

            Debug.WriteLine($"[AttachmentUpload] Block uploaded. AttachmentId={session.Attachment.Id}; Block={result.BlockIndex + 1}; BlockBytes={result.BytesRead:N0}; TotalUploaded={uploadedBytes:N0}/{totalBytes:N0}; ReadMs={result.ReadElapsed.TotalMilliseconds:N0}; PutMs={result.PutElapsed.TotalMilliseconds:N0}; Rate={FormatBytesPerSecond(result.BytesRead, result.PutElapsed)}.");
            if (totalBytes > 0)
            {
                onProgress?.Invoke(AttachmentTransferProgress.ForUpload(uploadedBytes, totalBytes));
            }
        }

        using var transferCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var transferToken = transferCancellation.Token;
        try
        {
            while (true)
            {
                if (inFlight.Count >= concurrency)
                {
                    var completed = await Task.WhenAny(inFlight).ConfigureAwait(false);
                    inFlight.Remove(completed);
                    await CompleteOneBlockAsync(completed).ConfigureAwait(false);
                }

                var readTimer = Stopwatch.StartNew();
                var buffer = new byte[blockSize];
                var bytesRead = await ReadBlockAsync(content, buffer, transferToken).ConfigureAwait(false);
                readTimer.Stop();
                if (bytesRead == 0)
                {
                    break;
                }

                var blockBytes = bytesRead == buffer.Length ? buffer : buffer[..bytesRead].ToArray();

                var blockId = Convert.ToBase64String(Encoding.ASCII.GetBytes($"block-{blockIndex:D8}"));
                blockIds.Add(blockId);
                var blockUrl = AppendStorageQuery(
                    session.UploadUrl,
                    ("comp", "block"),
                    ("blockid", blockId));

                inFlight.Add(UploadBlockAsync(
                    blockIndex,
                    blockBytes,
                    blockUrl,
                    readTimer.Elapsed,
                    ReportBlockProgress,
                    transferToken));
                blockIndex++;
            }

            while (inFlight.Count > 0)
            {
                var completed = await Task.WhenAny(inFlight).ConfigureAwait(false);
                inFlight.Remove(completed);
                await CompleteOneBlockAsync(completed).ConfigureAwait(false);
            }

            var commitUrl = AppendStorageQuery(session.UploadUrl, ("comp", "blocklist"));
            var blockListXml = BuildBlockListXml(blockIds);
            var commitTimer = Stopwatch.StartNew();
            await SendBlobRequestWithRetryAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Put, commitUrl)
                    {
                        Content = new StringContent(blockListXml, Encoding.UTF8, "application/xml")
                    };
                    request.Headers.TryAddWithoutValidation(
                        "x-ms-blob-content-type",
                        string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
                    return request;
                },
                null,
                transferToken).ConfigureAwait(false);
            commitTimer.Stop();
            uploadTimer.Stop();
            Debug.WriteLine($"[AttachmentUpload] Block list committed. AttachmentId={session.Attachment.Id}; Blocks={blockIds.Count}; CommitMs={commitTimer.ElapsedMilliseconds:N0}; TotalElapsedMs={uploadTimer.ElapsedMilliseconds:N0}; AverageRate={FormatBytesPerSecond(totalBytes, uploadTimer.Elapsed)}.");
            onProgress?.Invoke(AttachmentTransferProgress.ForUpload(totalBytes, totalBytes));
        }
        catch
        {
            try
            {
                await transferCancellation.CancelAsync().ConfigureAwait(false);
            }
            catch (AggregateException)
            {
                // A stream callback failed. Still drain every block before aborting the session.
            }
            try
            {
                await Task.WhenAll(inFlight).ConfigureAwait(false);
            }
            catch
            {
                // Preserve the original transfer failure.
            }

            throw;
        }
    }

    private async Task<BlockUploadResult> UploadBlockAsync(
        int blockIndex,
        byte[] blockBytes,
        string blockUrl,
        TimeSpan readElapsed,
        Action<int, long> onBlockProgress,
        CancellationToken cancellationToken)
    {
        var blockTimer = Stopwatch.StartNew();
        await SendBlobRequestWithRetryAsync(
            () =>
            {
                var request = new HttpRequestMessage(HttpMethod.Put, blockUrl)
                {
                    Content = new ByteArrayContent(blockBytes)
                };
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return request;
            },
            progress => onBlockProgress(blockIndex, progress.BytesTransferred),
            cancellationToken).ConfigureAwait(false);
        blockTimer.Stop();

        return new BlockUploadResult(
            blockIndex,
            blockBytes.Length,
            readElapsed,
            blockTimer.Elapsed);
    }

    private sealed record BlockUploadResult(
        int BlockIndex,
        int BytesRead,
        TimeSpan ReadElapsed,
        TimeSpan PutElapsed);

    private static async Task<int> ReadBlockAsync(
        Stream content,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await content.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }

    private static string BuildBlockListXml(IEnumerable<string> blockIds)
    {
        var builder = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>");
        foreach (var blockId in blockIds)
        {
            builder.Append("<Latest>");
            builder.Append(SecurityElement.Escape(blockId));
            builder.Append("</Latest>");
        }

        builder.Append("</BlockList>");
        return builder.ToString();
    }

    private static string FormatBytesPerSecond(long bytes, TimeSpan elapsed)
    {
        if (bytes <= 0 || elapsed.TotalSeconds <= 0)
        {
            return "n/a";
        }

        var megabytesPerSecond = bytes / 1024d / 1024d / elapsed.TotalSeconds;
        return $"{megabytesPerSecond:0.##} MB/s";
    }

    private static string AppendStorageQuery(string url, params (string Key, string Value)[] values)
    {
        var separator = url.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var query = string.Join(
            "&",
            values.Select(value => $"{Uri.EscapeDataString(value.Key)}={Uri.EscapeDataString(value.Value)}"));
        return $"{url}{separator}{query}";
    }

    private async Task SendBlobRequestWithRetryAsync(
        Func<HttpRequestMessage> createRequest,
        Action<AttachmentTransferProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var request = createRequest();
            if (onProgress != null && request.Content != null)
            {
                request.Content = new ProgressHttpContent(request.Content, onProgress);
            }

            try
            {
                using var response = await _blobTransferHttpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }

                if (attempt < maxAttempts && IsTransientBlobStatus(response.StatusCode))
                {
                    await DelayBlobRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                response.EnsureSuccessStatusCode();
            }
            catch (HttpRequestException) when (attempt < maxAttempts && !cancellationToken.IsCancellationRequested)
            {
                await DelayBlobRetryAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransientBlobStatus(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout ||
        statusCode == (HttpStatusCode)429 ||
        (int)statusCode >= 500;

    private static Task DelayBlobRetryAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(250 * attempt), cancellationToken);

    private async Task DownloadBlobAsync(
        string downloadUrl,
        Stream destination,
        CancellationToken cancellationToken)
    {
        using var response = await _blobTransferHttpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    private sealed class ProgressHttpContent : HttpContent
    {
        private const int BufferSize = 1024 * 1024;
        private readonly HttpContent _inner;
        private readonly Action<AttachmentTransferProgress> _onProgress;

        public ProgressHttpContent(HttpContent inner, Action<AttachmentTransferProgress> onProgress)
        {
            _inner = inner;
            _onProgress = onProgress;
            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            await SerializeToStreamAsync(stream, context, CancellationToken.None).ConfigureAwait(false);
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await using var source = await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var buffer = new byte[BufferSize];
            var uploaded = 0L;
            var total = _inner.Headers.ContentLength ?? (source.CanSeek ? source.Length : 0L);

            while (true)
            {
                var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                uploaded += read;
                _onProgress(new AttachmentTransferProgress(AttachmentTransferProgress.Uploading, uploaded, total, total > 0
                    ? Math.Min(99, (int)Math.Round(uploaded * 100d / total))
                    : 0));
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            if (_inner.Headers.ContentLength is { } contentLength)
            {
                length = contentLength;
                return true;
            }

            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private async Task TryCancelAttachmentUploadAsync(
        int workspaceId,
        int taskId,
        int attachmentId,
        CancellationToken cancellationToken,
        string? accountAccessToken = null)
    {
        try
        {
            await CancelAttachmentUploadAsync(workspaceId, taskId, attachmentId, cancellationToken, accountAccessToken);
        }
        catch
        {
            // Upload failure cleanup is best effort; server-side cleanup expires abandoned pending uploads.
        }
    }
}

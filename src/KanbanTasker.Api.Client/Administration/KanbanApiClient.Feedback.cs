using System.Net.Http.Headers;
using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<UserFeedbackDto> SubmitFeedbackAsync(
        SubmitUserFeedbackRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/feedback", request, JsonOptions, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<UserFeedbackDto>(JsonOptions, cancellationToken))!;
    }

    public async Task<FeedbackScreenshotConfigDto> GetFeedbackConfigAsync(
        CancellationToken cancellationToken = default) =>
        await GetJsonAsync<FeedbackScreenshotConfigDto>("api/v1/feedback/config", cancellationToken)
        ?? new FeedbackScreenshotConfigDto();

    public async Task<FeedbackSubmissionDto> CreateFeedbackSubmissionAsync(
        CreateFeedbackSubmissionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "api/v1/feedback/submissions",
            request,
            JsonOptions,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<FeedbackSubmissionDto>(JsonOptions, cancellationToken))!;
    }

    public async Task UploadFeedbackScreenshotAsync(
        FeedbackScreenshotUploadSessionDto session,
        Stream content,
        string contentType,
        Action<AttachmentTransferProgress>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (!content.CanSeek)
        {
            throw new InvalidOperationException("Feedback screenshot uploads require a seekable stream.");
        }

        content.Position = 0;
        var totalBytes = content.Length;
        using var request = new HttpRequestMessage(HttpMethod.Put, session.UploadUrl);
        foreach (var header in session.RequiredHeaders)
        {
            if (!header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        request.Content = new ProgressHttpContent(
            new StreamContent(content),
            progress => onProgress?.Invoke(
                AttachmentTransferProgress.ForUpload(progress.BytesTransferred, progress.TotalBytes)));
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var response = await _blobTransferHttpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        onProgress?.Invoke(AttachmentTransferProgress.ForPhase(AttachmentTransferProgress.Complete, totalBytes, 100));
    }

    public async Task<UserFeedbackDto> CompleteFeedbackSubmissionAsync(
        long feedbackId,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsync(
            $"api/v1/feedback/{feedbackId}/complete",
            null,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<UserFeedbackDto>(JsonOptions, cancellationToken))!;
    }

    public async Task CancelFeedbackSubmissionAsync(
        long feedbackId,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsync(
            $"api/v1/feedback/{feedbackId}/cancel",
            null,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }
}

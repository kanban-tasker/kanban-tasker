using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Client;

public sealed class ApiTimeoutHandler(
    IOptions<ApiClientOptions> options,
    ILogger<ApiTimeoutHandler>? logger = null) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Complete the pipeline task with its real failure/cancellation instead of throwing an
        // expected exception across HttpClient's non-user async boundary. Every runner outcome
        // completes this task; unexpected failures remain explicitly debugger-visible.
        _ = SendAndCompleteAsync(request, cancellationToken, completion);
        return completion.Task;
    }

    [DebuggerDisableUserUnhandledExceptions]
    private async Task SendAndCompleteAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        TaskCompletionSource<HttpResponseMessage> completion)
    {
        try
        {
            var timeout = GetTimeout(request);
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            try
            {
                completion.TrySetResult(await base.SendAsync(request, timeoutSource.Token));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                completion.TrySetCanceled(cancellationToken);
            }
            catch (OperationCanceledException exception) when (timeoutSource.IsCancellationRequested)
            {
                LogUnavailable(request, "Timeout");
                CompleteUnavailable(request, completion, "Request timed out", new TimeoutException(
                    $"API request timed out after {timeout.TotalSeconds:0.#} seconds: {request.Method} {RequestPath(request)}.",
                    exception));
            }
            catch (HttpRequestException exception) when (!cancellationToken.IsCancellationRequested)
            {
                LogUnavailable(request, "Connection");
                CompleteUnavailable(request, completion, "Backend unavailable", new KanbanApiUnavailableException(
                    $"API request could not reach the Kanban backend: {request.Method} {RequestPath(request)}.",
                    exception));
            }
        }
        catch (OperationCanceledException exception)
        {
            Debugger.BreakForUserUnhandledException(exception);
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            Debugger.BreakForUserUnhandledException(exception);
            completion.TrySetException(exception);
        }
    }

    private static void CompleteUnavailable(HttpRequestMessage request,
        TaskCompletionSource<HttpResponseMessage> completion, string reason, Exception exception)
    {
        if (ShouldSuppressUnavailableException(request))
        {
            completion.TrySetResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            {
                RequestMessage = request,
                ReasonPhrase = reason
            });
        }
        else
        {
            completion.TrySetException(exception);
        }
    }

    private static string RequestPath(HttpRequestMessage request) =>
        request.RequestUri?.AbsolutePath ?? request.RequestUri?.ToString() ?? "<unknown>";

    private void LogUnavailable(HttpRequestMessage request, string failureKind)
    {
        try
        {
            logger?.LogWarning("Kanban API request unavailable. Kind={FailureKind}; Method={HttpMethod}.",
                failureKind, request.Method.Method);
        }
        catch (Exception)
        {
            // A diagnostic sink failure must not replace the transport/recovery outcome.
        }
    }

    private TimeSpan GetTimeout(HttpRequestMessage request)
    {
        var value = IsAiRequest(request)
            ? options.Value.AiTimeoutSeconds
            : options.Value.TimeoutSeconds;

        return TimeSpan.FromSeconds(Math.Clamp(value, 1, 300));
    }

    private static bool IsAiRequest(HttpRequestMessage request)
    {
        var path = request.RequestUri?.AbsolutePath ?? string.Empty;
        return path.EndsWith("/ai/chat", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/v1/billing/usage/ai-chat/quote", StringComparison.OrdinalIgnoreCase)
            || (request.Method == HttpMethod.Post
                && path.Contains("/ai/conversations/", StringComparison.OrdinalIgnoreCase)
                && (path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith("/messages/send", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool ShouldSuppressUnavailableException(HttpRequestMessage request)
    {
        return request.Options.TryGetValue(ApiRequestOptions.SuppressUnavailableException, out var suppress) &&
               suppress;
    }
}

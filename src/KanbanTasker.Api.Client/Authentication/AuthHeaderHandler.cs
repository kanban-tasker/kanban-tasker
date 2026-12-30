using KanbanTasker.Shared.Services;
using System.Diagnostics;
using System.Net.Http.Headers;

namespace KanbanTasker.Api.Client;

public sealed class AuthHeaderHandler(IApiAccessTokenProvider tokenProvider, IWorkspaceDataModeService? dataMode = null) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        // This is the outer SDK handler: propagate failed/canceled tasks across HttpClient's
        // framework boundary without treating expected recovery as a debugger-unhandled throw.
        _ = SendAndCompleteAsync(request, cancellationToken, completion);
        return completion.Task;
    }

    [DebuggerDisableUserUnhandledExceptions]
    private async Task SendAndCompleteAsync(HttpRequestMessage request, CancellationToken cancellationToken,
        TaskCompletionSource<HttpResponseMessage> completion)
    {
        try
        {
            completion.TrySetResult(await SendAuthenticatedAsync(request, cancellationToken));
        }
        catch (OperationCanceledException exception)
        {
            completion.TrySetCanceled(exception.CancellationToken);
        }
        catch (Exception exception)
        {
            if (exception is not (HttpRequestException or KanbanApiUnavailableException or TimeoutException))
            {
                Debugger.BreakForUserUnhandledException(exception);
            }

            completion.TrySetException(exception);
        }
    }

    private async Task<HttpResponseMessage> SendAuthenticatedAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Even anonymous requests must stop before opening a connection in local-only mode.
        if (dataMode?.IsLocalOnly == true)
            throw new HttpRequestException("The API is disabled for this local-only installation.");

        if (request.Options.TryGetValue(ApiRequestOptions.Anonymous, out var anonymous) && anonymous)
        {
            request.Headers.Authorization = null;
            return await base.SendAsync(request, cancellationToken);
        }

        string? token;
        var isPinned = request.Options.TryGetValue(ApiRequestOptions.PinnedAccessToken, out var pinnedToken);
        var generation = isPinned ? null : tokenProvider.AuthenticationGeneration;
        var deletionObserver = tokenProvider as IAccountDeletionConflictObserver;
        var deletionGeneration = deletionObserver?.AuthenticationGeneration;
        try
        {
            token = isPinned
                ? pinnedToken
                : await tokenProvider.GetAccessTokenAsync(CancellationToken.None);
            if (!isPinned && tokenProvider.AuthenticationGeneration != generation)
                throw new OperationCanceledException("The initiating cloud session is no longer current.");
        }
        catch (CloudSessionRefreshUnavailableException ex)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
            {
                RequestMessage = request,
                ReasonPhrase = "Cloud session refresh unavailable",
                Content = System.Net.Http.Json.JsonContent.Create(new CloudSessionUnavailableResponse(
                    ex.Message,
                    "cloud_session_refresh_unavailable"))
            };
        }
        catch (CloudEnvironmentAccessDeniedException ex)
        {
            return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden)
            {
                RequestMessage = request,
                ReasonPhrase = "Environment access denied",
                Content = System.Net.Http.Json.JsonContent.Create(new CloudSessionUnavailableResponse(
                    ex.Message,
                    CloudEnvironmentAccessDeniedException.ErrorCode))
            };
        }

        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        else if (isPinned)
        {
            // A receipt-only request must not inherit a client's default account credential.
            request.Headers.Authorization = null;
        }

        var response = await base.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Conflict && !string.IsNullOrWhiteSpace(token))
        {
            // The problem reader buffers content; callers still receive the original error.
            var conflict = await KanbanApiException.FromResponseAsync(response, CancellationToken.None);
            if (conflict.Code == "account_deletion_in_progress")
                deletionObserver?.HandleAccountDeletionInProgress(token, deletionGeneration);
        }
        if (response.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            var exception = await KanbanApiException.FromResponseAsync(response, CancellationToken.None);
            if (CloudEnvironmentAccessDeniedException.Matches(exception))
            {
                // Pinned callers own their original session and handle the denial.
                // Its token alone cannot identify a later same-token authentication.
                if (!isPinned)
                    tokenProvider.HandleEnvironmentAccessDenied(token, generation);
            }
        }

        return response;
    }

    private sealed record CloudSessionUnavailableResponse(string Error, string Code);
}

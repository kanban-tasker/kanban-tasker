namespace KanbanTasker.Api.Billing;

internal static class BillingHttpTransport
{
    public static async Task<HttpResponseMessage> SendTokenAsync(
        HttpClient client,
        HttpRequestMessage request,
        int maximumResponseBytes,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);

        try
        {
            return await SendAsync(client, request, maximumResponseBytes, deadline.Token);
        }
        catch (OperationCanceledException exception) when (
            !cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            // Shared token acquisition owns a deadline independent of its waiters.
            // Preserve that cause even if a waiter's timer has not fired yet.
            throw new TimeoutException("Billing token acquisition timed out.", exception);
        }
    }

    public static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpRequestMessage request,
        int maximumResponseBytes,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumResponseBytes);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            // Includes error/token bodies and unknown-length (chunked) responses.
            // Keep the caller's admission permit until the body finishes or fails.
            await response.Content.LoadIntoBufferAsync(maximumResponseBytes, cancellationToken);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}

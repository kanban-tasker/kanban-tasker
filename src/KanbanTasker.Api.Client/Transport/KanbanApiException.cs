using System.Net;
using System.Text.Json;

namespace KanbanTasker.Api.Client;

public sealed class KanbanApiException(
    HttpStatusCode statusCode,
    string message,
    string? code = null,
    string? feature = null,
    string? billingState = null,
    string? provider = null,
    string? managementMode = null,
    TimeSpan? retryAfter = null) : HttpRequestException(message, null, statusCode)
{
    public string? Code { get; } = code;

    public string? Feature { get; } = feature;

    public string? BillingState { get; } = billingState;

    public string? Provider { get; } = provider;

    public string? ManagementMode { get; } = managementMode;

    public TimeSpan? RetryAfter { get; } = retryAfter;

    public static Task<KanbanApiException> FromResponseAsync(HttpResponseMessage response, CancellationToken cancellationToken) =>
        FromResponseAsync(response, cancellationToken, usesServerSignIn: null);

    internal static async Task<KanbanApiException> FromResponseAsync(
        HttpResponseMessage response, CancellationToken cancellationToken, bool? usesServerSignIn)
    {
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        var (message, code, feature, billingState, provider, managementMode) = ReadProblem(body);
        message = code switch
        {
            CloudEnvironmentAccessDeniedException.ErrorCode => CloudEnvironmentAccessDeniedException.SafeMessage,
            "test_purchase_not_authorized" => "This test purchase is not authorized for this account.",
            _ => message
        };
        // Both the direct async editors and the synchronous workspace services display this text.
        // Only the local sign-in mode selects hosted copy. Preserve the original error metadata.
        if (response.StatusCode == HttpStatusCode.PaymentRequired && usesServerSignIn is bool independent)
            message = independent
                ? CloudAccessMessages.ForServer(feature, code, billingState, message)
                : CloudAccessMessages.ForHosted(feature, code, billingState, message);
        if (response.StatusCode == HttpStatusCode.Conflict && code == "quota_exceeded" && usesServerSignIn == true)
            message = CloudAccessMessages.ForServer(feature, code, billingState, message);

        message = string.IsNullOrWhiteSpace(message)
            ? $"{(int)response.StatusCode} {response.ReasonPhrase}"
            : message;
        var retryAfter = response.Headers.RetryAfter?.Delta ??
            (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
        // A superseded in-memory refill can report the same problem without a Retry-After header.
        if (response.StatusCode == HttpStatusCode.ServiceUnavailable && code == "billing_access_refresh_required"
            && !response.Headers.Contains("Retry-After"))
            retryAfter = TimeSpan.FromSeconds(1);
        if (response.StatusCode == HttpStatusCode.TooManyRequests && (retryAfter is null || retryAfter < TimeSpan.Zero))
            retryAfter = TimeSpan.FromSeconds(60);
        return new KanbanApiException(response.StatusCode, message, code, feature, billingState, provider, managementMode, retryAfter);
    }

    private static (string Message, string? Code, string? Feature, string? BillingState, string? Provider, string? ManagementMode) ReadProblem(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return (string.Empty, null, null, null, null, null);
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (string.Empty, null, null, null, null, null);
            var message = ReadString(root, "detail")
                ?? ReadFirstValidationError(root)
                ?? ReadString(root, "message")
                ?? ReadString(root, "error")
                ?? ReadString(root, "title")
                ?? string.Empty;
            return (
                message,
                ReadString(root, "code"),
                ReadString(root, "feature"),
                ReadString(root, "billingState"),
                ReadString(root, "provider"),
                ReadString(root, "managementMode"));
        }
        catch (JsonException)
        {
            return (string.Empty, null, null, null, null, null);
        }
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static string? ReadFirstValidationError(JsonElement element)
    {
        if (!element.TryGetProperty("errors", out var errors) || errors.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in errors.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var error in property.Value.EnumerateArray())
            {
                if (error.ValueKind == JsonValueKind.String)
                {
                    return error.GetString();
                }
            }
        }

        return null;
    }
}

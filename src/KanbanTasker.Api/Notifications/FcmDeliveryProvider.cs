using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class FcmDeliveryProvider(
    HttpClient httpClient,
    IFcmAccessTokenProvider accessTokenProvider,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider) : IPushDeliveryProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Provider => NotificationConstants.ProviderFcm;

    public async Task<PushDeliveryResult> SendAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        var remainingSeconds = ReminderFreshnessPolicy.GetRemainingWholeSeconds(
            message.ExpiresAt,
            timeProvider.GetUtcNow());
        if (remainingSeconds <= 0)
        {
            return Expired();
        }

        var fcm = options.Value.Push.Fcm;
        var status = FcmConfigurationEvaluator.Evaluate(fcm, timeProvider.GetUtcNow());
        if (!status.IsReady)
        {
            return new PushDeliveryResult(false, false, status.ReasonCode, "FCM is not configured.");
        }

        var accessToken = await accessTokenProvider.GetAccessTokenAsync(cancellationToken);
        remainingSeconds = ReminderFreshnessPolicy.GetRemainingWholeSeconds(
            message.ExpiresAt,
            timeProvider.GetUtcNow());
        if (remainingSeconds <= 0)
        {
            return Expired();
        }

        status = FcmConfigurationEvaluator.Evaluate(fcm, timeProvider.GetUtcNow());
        if (!status.IsReady)
        {
            return new PushDeliveryResult(false, false, status.ReasonCode, "FCM is not configured.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"https://fcm.googleapis.com/v1/projects/{Uri.EscapeDataString(fcm.ProjectId.Trim())}/messages:send")
        {
            Content = JsonContent.Create(
                CreateDataOnlyPayload(endpoint, message, remainingSeconds, fcm.Environment.Trim()),
                options: JsonOptions)
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new PushDeliveryResult(true, false);
        }

        var error = await ReadErrorAsync(response, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound && error.Code == "UNREGISTERED")
            return new(false, true, "fcm_unregistered", "The FCM registration token is no longer valid.");

        if (response.StatusCode == HttpStatusCode.BadRequest && error.InvalidToken)
            return new(false, true, "fcm_invalid_argument", "The FCM registration token is invalid.");

        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge ||
            response.StatusCode == HttpStatusCode.BadRequest && error.InvalidPayload)
            return new(false, false, "fcm_invalid_request", "FCM rejected the payload.", PushDeliveryDisposition.Rejected);

        // Unknown payloads, auth failures and mismatched sender configuration must not revoke a device.
        var code = error.Code switch
        {
            "SENDER_ID_MISMATCH" or "UNAVAILABLE" or "INTERNAL" or "QUOTA_EXCEEDED" or
            "THIRD_PARTY_AUTH_ERROR" or "UNSPECIFIED_ERROR" => $"fcm_{error.Code.ToLowerInvariant()}",
            _ => $"fcm_{(int)response.StatusCode}"
        };
        return new(false, false, code, "FCM delivery was rejected.",
            RetryAfter: PushRetryAfter.Read(response.StatusCode, response.Headers, timeProvider.GetUtcNow()));
    }

    private static object CreateDataOnlyPayload(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        long remainingSeconds,
        string environment)
    {
        var data = new Dictionary<string, string>
        {
            ["type"] = "task_reminder",
            ["environment"] = environment,
            ["workspaceId"] = message.WorkspaceId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["taskId"] = message.TaskId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["reminderJobId"] = message.ReminderJobId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["expiresAt"] = new DateTimeOffset(DateTime.SpecifyKind(message.ExpiresAt, DateTimeKind.Utc)).ToString("O")
        };
        if (endpoint.UserProfileId is > 0)
        {
            data["accountId"] = endpoint.UserProfileId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new
        {
            message = new
            {
                token = endpoint.Address,
                data,
                android = new
                {
                    priority = "high",
                    ttl = $"{Math.Min(remainingSeconds, 2_419_200)}s",
                    collapseKey = $"task-reminder-{message.ReminderJobId}"
                }
            }
        };
    }

    private readonly record struct FcmError(string? Code, bool InvalidToken, bool InvalidPayload);

    private static async Task<FcmError> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.Object ||
                !error.TryGetProperty("details", out var details) ||
                details.ValueKind != JsonValueKind.Array)
            {
                return default;
            }

            // INVALID_ARGUMENT also covers TTL, size, data keys and other request fields.
            // Only trust typed details, and never copy Google's message into a receipt.
            string? code = null;
            var tokenField = false;
            var otherField = false;
            foreach (var detail in details.EnumerateArray())
            {
                switch (Property(detail, "@type"))
                {
                    case "type.googleapis.com/google.firebase.fcm.v1.FcmError":
                        code = Property(detail, "errorCode");
                        break;
                    case "type.googleapis.com/google.rpc.BadRequest" when
                        detail.TryGetProperty("fieldViolations", out var violations) && violations.ValueKind == JsonValueKind.Array:
                        foreach (var violation in violations.EnumerateArray())
                        {
                            if (Property(violation, "field") == "message.token") tokenField = true;
                            else otherField = true;
                        }
                        break;
                }
            }
            var invalidToken = !otherField && (
                tokenField && Property(error, "status") == "INVALID_ARGUMENT" ||
                code == "INVALID_ARGUMENT" &&
                Property(error, "message") == "The registration token is not a valid FCM registration token");
            return new(code, invalidToken, otherField);
        }
        catch (JsonException)
        {
            // Provider bodies are untrusted; status-code classification remains available.
            return default;
        }
    }

    private static string? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static PushDeliveryResult Expired() =>
        new(
            false,
            false,
            NotificationConstants.ReminderErrorDeliveryExpired,
            "The reminder delivery window expired before FCM delivery.",
            PushDeliveryDisposition.Expired);
}

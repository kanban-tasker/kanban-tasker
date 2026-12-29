using System.Net;
using System.Net.Http.Headers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class ApnsDeliveryProvider(
    HttpClient httpClient,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider) : IPushDeliveryProvider
{
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string _cachedJwt = string.Empty;
    private DateTimeOffset _cachedJwtExpiresAt;

    public string Provider => NotificationConstants.ProviderApns;

    public async Task<PushDeliveryResult> SendAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        if (ReminderFreshnessPolicy.GetRemainingWholeSeconds(message.ExpiresAt, timeProvider.GetUtcNow()) <= 0)
        {
            return Expired();
        }

        var apns = options.Value.Push.Apns;
        if (!apns.Enabled)
        {
            return new PushDeliveryResult(false, false, "apns_disabled", "APNs is disabled.");
        }

        if (string.IsNullOrWhiteSpace(apns.TeamId) ||
            string.IsNullOrWhiteSpace(apns.KeyId) ||
            string.IsNullOrWhiteSpace(apns.BundleId) ||
            string.IsNullOrWhiteSpace(apns.PrivateKey))
        {
            return new PushDeliveryResult(false, false, "apns_not_configured", "APNs token authentication is not configured.");
        }

        var payload = JsonSerializer.Serialize(new
        {
            aps = new
            {
                alert = new
                {
                    title = message.Title,
                    body = message.Body
                },
                sound = "default"
            },
            data = new
            {
                workspaceId = message.WorkspaceId,
                taskId = message.TaskId,
                route = message.Route,
                reminderJobId = message.ReminderJobId,
                notifyAt = message.NotifyAt,
                expiresAt = message.ExpiresAt
            }
        });

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ResolveHost(apns, endpoint.ApnsEnvironment)}/3/device/{endpoint.Address}")
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionOrHigher,
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        var jwt = await GetProviderTokenAsync(apns, cancellationToken);
        request.Headers.Authorization = new AuthenticationHeaderValue("bearer", jwt);
        request.Headers.TryAddWithoutValidation("apns-topic", apns.BundleId);
        request.Headers.TryAddWithoutValidation("apns-push-type", "alert");
        request.Headers.TryAddWithoutValidation("apns-priority", "10");
        request.Headers.TryAddWithoutValidation(
            "apns-expiration",
            new DateTimeOffset(DateTime.SpecifyKind(message.ExpiresAt, DateTimeKind.Utc))
                .ToUnixTimeSeconds()
                .ToString(CultureInfo.InvariantCulture));

        if (ReminderFreshnessPolicy.GetRemainingWholeSeconds(message.ExpiresAt, timeProvider.GetUtcNow()) <= 0)
        {
            return Expired();
        }

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new PushDeliveryResult(true, false);
        }

        var reason = ExtractApnsReason(await response.Content.ReadAsStringAsync(cancellationToken));
        // APNs 403 refers to provider credentials. A 404 identifies a bad request path.
        if (response.StatusCode == HttpStatusCode.Gone)
            return new(false, true, "Unregistered", "APNs no longer recognizes the registration.");
        if (response.StatusCode == HttpStatusCode.BadRequest && reason == "BadDeviceToken")
            return new(false, true, "BadDeviceToken", "APNs rejected the device token.");
        if (response.StatusCode == HttpStatusCode.RequestEntityTooLarge ||
            response.StatusCode == HttpStatusCode.BadRequest && reason is "PayloadEmpty" or "BadPayload")
            return new(false, false, "apns_invalid_request", "APNs rejected the payload.", PushDeliveryDisposition.Rejected);
        if (response.StatusCode == HttpStatusCode.BadRequest && reason == "DeviceTokenNotForTopic" ||
            response.StatusCode == HttpStatusCode.Forbidden && reason == "Forbidden")
            return new(false, false, reason, "APNs rejected the notification.", PushDeliveryDisposition.Rejected);

        if (response.StatusCode == HttpStatusCode.Forbidden && reason == "ExpiredProviderToken")
        {
            await _tokenGate.WaitAsync(cancellationToken);
            try
            {
                if (_cachedJwt == jwt) _cachedJwt = string.Empty;
            }
            finally
            {
                _tokenGate.Release();
            }
        }

        var code = reason is "ExpiredProviderToken" or "TooManyRequests" or "ServiceUnavailable" or "InternalServerError"
            ? reason : $"apns_{(int)response.StatusCode}";
        return new(false, false, code, "APNs rejected the notification.",
            RetryAfter: PushRetryAfter.Read(response.StatusCode, response.Headers, timeProvider.GetUtcNow()));
    }

    private static PushDeliveryResult Expired() =>
        new(
            false,
            false,
            NotificationConstants.ReminderErrorDeliveryExpired,
            "The reminder delivery window expired.",
            PushDeliveryDisposition.Expired);

    private async Task<string> GetProviderTokenAsync(ApnsOptions apns, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(_cachedJwt) && _cachedJwtExpiresAt > now.AddMinutes(5))
        {
            return _cachedJwt;
        }

        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            now = timeProvider.GetUtcNow();
            if (!string.IsNullOrWhiteSpace(_cachedJwt) && _cachedJwtExpiresAt > now.AddMinutes(5))
            {
                return _cachedJwt;
            }

            _cachedJwt = CreateProviderToken(apns, now);
            _cachedJwtExpiresAt = now.AddMinutes(50);
            return _cachedJwt;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static string CreateProviderToken(ApnsOptions apns, DateTimeOffset now)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(NormalizePrivateKey(apns.PrivateKey));
        var headerJson = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["alg"] = "ES256",
            ["kid"] = apns.KeyId
        });
        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["iss"] = apns.TeamId,
            ["iat"] = now.ToUnixTimeSeconds()
        });
        var header = Base64UrlEncode(Encoding.UTF8.GetBytes(headerJson));
        var payload = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = $"{header}.{payload}";
        var signature = ecdsa.SignData(
            Encoding.ASCII.GetBytes(signingInput),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace("+", "-", StringComparison.Ordinal)
            .Replace("/", "_", StringComparison.Ordinal);

    private static string NormalizePrivateKey(string privateKey) =>
        privateKey.Replace("\\n", "\n", StringComparison.Ordinal);

    private static string ResolveHost(ApnsOptions apns, ApnsEnvironment? environment) => environment switch
    {
        ApnsEnvironment.Sandbox => "https://api.sandbox.push.apple.com",
        ApnsEnvironment.Production => "https://api.push.apple.com",
        _ => apns.UseSandbox ? "https://api.sandbox.push.apple.com" : "https://api.push.apple.com"
    };

    private static string ExtractApnsReason(string responseBody)
    {
        if (string.IsNullOrWhiteSpace(responseBody))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(responseBody);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String
                ? reason.GetString() ?? string.Empty
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }
}

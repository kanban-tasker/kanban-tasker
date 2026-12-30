using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json.Serialization;
using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public sealed class WnsDeliveryProvider(
    HttpClient httpClient,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider) : IPushDeliveryProvider
{
    private static readonly Uri WnsScope = new("https://wns.windows.com/.default");
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private string _cachedAccessToken = string.Empty;
    private DateTimeOffset _cachedAccessTokenExpiresAt;

    public string Provider => NotificationConstants.ProviderWns;

    public async Task<PushDeliveryResult> SendAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        if (RemainingSeconds(message) <= 0)
        {
            return Expired();
        }

        var wns = options.Value.Push.Wns;
        if (!wns.Enabled)
        {
            return new PushDeliveryResult(false, false, "wns_disabled", "WNS is disabled.");
        }

        if (string.IsNullOrWhiteSpace(wns.TenantId) ||
            string.IsNullOrWhiteSpace(wns.ClientId) ||
            string.IsNullOrWhiteSpace(wns.ClientSecret))
        {
            return new PushDeliveryResult(false, false, "wns_not_configured", "WNS Entra credentials are not configured.");
        }

        return await SendWithTokenRetryAsync(wns, endpoint, message, cancellationToken);
    }

    private async Task<PushDeliveryResult> SendWithTokenRetryAsync(
        WnsOptions wns,
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken)
    {
        var token = await GetAccessTokenAsync(wns, cancellationToken);
        var result = await SendToastAsync(endpoint, message, token, cancellationToken);
        if (result.ErrorCode != "wns_401")
        {
            return result;
        }

        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            _cachedAccessToken = string.Empty;
            _cachedAccessTokenExpiresAt = DateTimeOffset.MinValue;
        }
        finally
        {
            _tokenGate.Release();
        }

        token = await GetAccessTokenAsync(wns, cancellationToken);
        return await SendToastAsync(endpoint, message, token, cancellationToken);
    }

    private async Task<PushDeliveryResult> SendToastAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var remainingSeconds = RemainingSeconds(message);
        if (remainingSeconds <= 0)
        {
            return Expired();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Address)
        {
            Content = new StringContent(CreateToastXml(message), Encoding.UTF8, "text/xml")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation("X-WNS-Type", "wns/toast");
        request.Headers.TryAddWithoutValidation("X-WNS-RequestForStatus", "true");
        request.Headers.TryAddWithoutValidation("X-WNS-Tag", $"kanban-reminder-{message.ReminderJobId}");
        request.Headers.TryAddWithoutValidation("X-WNS-Group", "kanban-tasker");
        request.Headers.TryAddWithoutValidation("X-WNS-TTL", remainingSeconds.ToString(CultureInfo.InvariantCulture));

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
        {
            return new PushDeliveryResult(true, false);
        }

        var permanent = response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
        var rejected = response.StatusCode == HttpStatusCode.RequestEntityTooLarge;
        return new PushDeliveryResult(
            false,
            permanent,
            $"wns_{(int)response.StatusCode}",
            "WNS rejected the notification.",
            rejected ? PushDeliveryDisposition.Rejected : PushDeliveryDisposition.Attempted,
            permanent || rejected ? null : PushRetryAfter.Read(response.StatusCode, response.Headers, timeProvider.GetUtcNow()));
    }

    private async Task<string> GetAccessTokenAsync(WnsOptions wns, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (!string.IsNullOrWhiteSpace(_cachedAccessToken) && _cachedAccessTokenExpiresAt > now.AddMinutes(5))
        {
            return _cachedAccessToken;
        }

        await _tokenGate.WaitAsync(cancellationToken);
        try
        {
            now = timeProvider.GetUtcNow();
            if (!string.IsNullOrWhiteSpace(_cachedAccessToken) && _cachedAccessTokenExpiresAt > now.AddMinutes(5))
            {
                return _cachedAccessToken;
            }

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://login.microsoftonline.com/{Uri.EscapeDataString(wns.TenantId)}/oauth2/v2.0/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = wns.ClientId,
                    ["client_secret"] = wns.ClientSecret,
                    ["grant_type"] = "client_credentials",
                    ["scope"] = WnsScope.ToString()
                })
            };
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var token = await response.Content.ReadFromJsonAsync<WnsTokenResponse>(cancellationToken);
            if (string.IsNullOrWhiteSpace(token?.AccessToken))
            {
                throw new InvalidOperationException("WNS token response did not include an access token.");
            }

            _cachedAccessToken = token.AccessToken;
            _cachedAccessTokenExpiresAt = now.AddSeconds(Math.Max(60, token.ExpiresIn));
            return _cachedAccessToken;
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static string CreateToastXml(PushNotificationMessage message)
    {
        var expiration = Uri.EscapeDataString(DateTime.SpecifyKind(message.ExpiresAt, DateTimeKind.Utc).ToString("O"));
        var launch = $"{PackageDefaults.Scheme}://notifications/reminder?workspaceId={message.WorkspaceId}&taskId={message.TaskId}&reminderJobId={message.ReminderJobId}&expiresAt={expiration}";
        return $"""
            <toast launch="{EscapeXml(launch)}">
              <visual>
                <binding template="ToastGeneric">
                  <text>{EscapeXml(message.Title)}</text>
                  <text>{EscapeXml(message.Body)}</text>
                </binding>
              </visual>
            </toast>
            """;
    }

    private static string EscapeXml(string value) =>
        SecurityElement.Escape(value) ?? string.Empty;

    private int RemainingSeconds(PushNotificationMessage message) =>
        ReminderFreshnessPolicy.GetRemainingWholeSeconds(message.ExpiresAt, timeProvider.GetUtcNow());

    private static PushDeliveryResult Expired() =>
        new(
            false,
            false,
            NotificationConstants.ReminderErrorDeliveryExpired,
            "The reminder delivery window expired.",
            PushDeliveryDisposition.Expired);

    private sealed record WnsTokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);
}

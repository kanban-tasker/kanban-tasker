using System.Net;
using System.Text.Json;
using KanbanTasker.Application.Notifications;
using Microsoft.Extensions.Options;
using WebPush;

namespace KanbanTasker.Api.Notifications;

public sealed class WebPushDeliveryProvider(
    IOptions<NotificationOptions> options,
    IWebPushSender sender,
    TimeProvider timeProvider) : IPushDeliveryProvider
{
    public string Provider => NotificationConstants.ProviderWebPush;

    public async Task<PushDeliveryResult> SendAsync(
        PushEndpointDeliveryTarget endpoint,
        PushNotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        var remainingSeconds = ReminderFreshnessPolicy.GetRemainingWholeSeconds(message.ExpiresAt, timeProvider.GetUtcNow());
        if (remainingSeconds <= 0)
        {
            return Expired();
        }

        var webPushOptions = options.Value.Push.WebPush;
        var configurationStatus = WebPushConfigurationEvaluator.Evaluate(webPushOptions);
        if (!configurationStatus.IsEnabled)
        {
            return new PushDeliveryResult(false, false, "web_push_disabled", "Web Push is disabled.");
        }

        if (!configurationStatus.IsReady)
        {
            return new PushDeliveryResult(false, false, "web_push_not_configured", "Web Push is not configured correctly.");
        }

        PushSubscription subscription;
        try
        {
            subscription = ParseSubscription(endpoint.SubscriptionJson);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or KeyNotFoundException or InvalidOperationException)
        {
            return new PushDeliveryResult(false, true, "invalid_subscription", "Web Push subscription is invalid.");
        }

        var payload = JsonSerializer.Serialize(new
        {
            title = message.Title,
            body = message.Body,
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

        var vapid = new VapidDetails(webPushOptions.Subject, webPushOptions.PublicKey, webPushOptions.PrivateKey);
        try
        {
            remainingSeconds = ReminderFreshnessPolicy.GetRemainingWholeSeconds(message.ExpiresAt, timeProvider.GetUtcNow());
            if (remainingSeconds <= 0)
            {
                return Expired();
            }

            await sender.SendAsync(subscription, payload, vapid, remainingSeconds, cancellationToken);
            return new PushDeliveryResult(true, false);
        }
        catch (WebPushDestinationRejectedException)
        {
            return new PushDeliveryResult(false, true, "invalid_subscription", "Web Push destination is not permitted.");
        }
        catch (HttpRequestException)
        {
            return new PushDeliveryResult(false, false, "web_push_failed", "Web Push transport failed.");
        }
        catch (WebPushException ex) when ((int?)ex.StatusCode is 404 or 410)
        {
            return new PushDeliveryResult(false, true, "subscription_gone", "Web Push subscription is no longer available.");
        }
        catch (WebPushException ex)
        {
            // A rejected payload or expired VAPID JWT says nothing about subscription validity.
            if (ex.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                return new PushDeliveryResult(false, false, "web_push_invalid_request",
                    "Web Push rejected the payload.", PushDeliveryDisposition.Rejected);

            var code = ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "web_push_auth",
                HttpStatusCode.RequestTimeout => "web_push_408",
                HttpStatusCode.TooManyRequests => "web_push_429",
                _ => "web_push_failed"
            };
            return new PushDeliveryResult(false, false, code, "Web Push service failed.",
                RetryAfter: PushRetryAfter.Read(ex.StatusCode, ex.Headers, timeProvider.GetUtcNow()));
        }
    }

    private static PushDeliveryResult Expired() =>
        new(
            false,
            false,
            NotificationConstants.ReminderErrorDeliveryExpired,
            "The reminder delivery window expired.",
            PushDeliveryDisposition.Expired);

    private static PushSubscription ParseSubscription(string subscriptionJson)
    {
        using var document = JsonDocument.Parse(subscriptionJson);
        var root = document.RootElement;
        var endpoint = root.GetProperty("endpoint").GetString();
        var keys = root.GetProperty("keys");
        var p256dh = keys.GetProperty("p256dh").GetString();
        var auth = keys.GetProperty("auth").GetString();
        if (string.IsNullOrWhiteSpace(endpoint) ||
            string.IsNullOrWhiteSpace(p256dh) ||
            string.IsNullOrWhiteSpace(auth))
        {
            throw new JsonException("Web Push subscription endpoint and keys are required.");
        }

        WebPushEndpointPolicy.RequireEndpoint(endpoint);
        return new PushSubscription(endpoint, p256dh, auth);
    }
}

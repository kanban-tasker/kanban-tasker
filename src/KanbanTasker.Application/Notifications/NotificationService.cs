using System.Text.Json;
using KanbanTasker.Application.Identity;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Application.Notifications;

public sealed class NotificationService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    ICurrentUserAccessor currentUserAccessor,
    IOptions<NotificationOptions> options,
    TimeProvider timeProvider) : INotificationService
{
    private const int AddressMaxLength = 4096;
    private const int MetadataJsonMaxLength = 2000;
    private const int MetadataKeyMaxLength = 80;
    private const int MetadataValueMaxLength = 500;
    private const int MetadataEntryLimit = 20;

    public NotificationPushConfigDto GetPushConfig()
    {
        var push = options.Value.Push;
        var webPushStatus = WebPushConfigurationEvaluator.Evaluate(push.WebPush);
        var fcmStatus = FcmConfigurationEvaluator.Evaluate(push.Fcm);
        return new NotificationPushConfigDto(
            webPushStatus.IsEnabled,
            webPushStatus.IsReady,
            webPushStatus.IsReady ? push.WebPush.PublicKey : string.Empty,
            string.IsNullOrWhiteSpace(push.WebPush.ServiceWorkerPath) ? "/push-sw.js" : push.WebPush.ServiceWorkerPath,
            push.Apns.Enabled,
            fcmStatus.IsEnabled,
            fcmStatus.IsReady);
    }

    public async Task<IReadOnlyList<NotificationPushEndpointDto>> GetPushEndpointsAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        return await db.NotificationPushEndpoints.AsNoTracking()
            .Where(endpoint => endpoint.UserProfileId == userProfileId)
            .OrderByDescending(endpoint => endpoint.UpdatedAt)
            .Select(endpoint => ToDto(endpoint))
            .ToListAsync(cancellationToken);
    }

    public async Task<NotificationPushEndpointDto> RegisterPushEndpointAsync(RegisterNotificationPushEndpointRequestDto request, CancellationToken cancellationToken = default)
    {
        var provider = NormalizeProvider(request.Provider);
        EnsureProviderIsReady(provider);
        var deviceId = RequireTrimmed(request.DeviceId, "Device id is required.", 180);
        var deviceType = RequireTrimmed(request.DeviceType, "Device type is required.", 40);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var address = provider switch
        {
            NotificationConstants.ProviderApns => RequireTrimmed(request.Token, "APNs token is required.", 2048),
            NotificationConstants.ProviderWns => RequireTrimmed(request.Token, "WNS channel URI is required.", AddressMaxLength),
            NotificationConstants.ProviderFcm => RequireTrimmed(request.Token, "FCM registration token is required.", 4096),
            _ => ExtractWebPushEndpoint(request.SubscriptionJson)
        };

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        var endpoint = await db.NotificationPushEndpoints.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId &&
                    item.Provider == provider &&
                    item.DeviceId == deviceId,
            cancellationToken);

        if (endpoint == null)
        {
            endpoint = new NotificationPushEndpointEntity
            {
                UserProfileId = userProfileId,
                Provider = provider,
                DeviceId = deviceId,
                CreatedAt = now
            };
            db.NotificationPushEndpoints.Add(endpoint);
        }

        endpoint.DeviceType = deviceType;
        endpoint.Address = address;
        endpoint.SubscriptionJson = provider == NotificationConstants.ProviderWebPush
            ? RequireTrimmed(request.SubscriptionJson, "Web Push subscription is required.", int.MaxValue)
            : string.Empty;
        endpoint.UserAgent = Truncate(request.UserAgent?.Trim() ?? string.Empty, 500);
        endpoint.MetadataJson = SerializeMetadata(request.Metadata);
        endpoint.Status = NotificationConstants.EndpointStatusActive;
        endpoint.FailureCount = 0;
        endpoint.LastErrorCode = string.Empty;
        endpoint.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);

        return ToDto(endpoint);
    }

    public async Task UnregisterPushEndpointAsync(UnregisterNotificationPushEndpointRequestDto request, CancellationToken cancellationToken = default)
    {
        var provider = NormalizeProvider(request.Provider);
        var deviceId = RequireTrimmed(request.DeviceId, "Device id is required.", 180);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        var endpoint = await db.NotificationPushEndpoints.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId &&
                    item.Provider == provider &&
                    item.DeviceId == deviceId,
            cancellationToken);
        if (endpoint == null)
        {
            return;
        }

        endpoint.Status = NotificationConstants.EndpointStatusDisabled;
        endpoint.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task DeletePushEndpointAsync(long endpointId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        var endpoint = await db.NotificationPushEndpoints.SingleOrDefaultAsync(
            item => item.Id == endpointId && item.UserProfileId == userProfileId,
            cancellationToken);
        if (endpoint == null)
        {
            return;
        }

        db.NotificationPushEndpoints.Remove(endpoint);
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<NotificationPreferencesDto> GetPreferencesAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        var existing = await db.NotificationPreferences.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserProfileId == userProfileId, cancellationToken);
        if (existing != null)
            return new NotificationPreferencesDto(existing.DueRemindersPushEnabled, ToUtcOffset(existing.UpdatedAt));

        return await SavePreferencesAsync(db, userProfileId, null, cancellationToken);
    }

    public async Task<NotificationPreferencesDto> UpdatePreferencesAsync(UpdateNotificationPreferencesRequestDto request, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var userProfileId = await ResolveUserProfileIdAsync(db, cancellationToken);
        return await SavePreferencesAsync(db, userProfileId, request.DueRemindersPushEnabled, cancellationToken);
    }

    private async Task<NotificationPreferencesDto> SavePreferencesAsync(
        KanbanDbContext db, int userProfileId, bool? pushEnabled, CancellationToken cancellationToken)
    {
        // Startup reads can race each other or a first opt-out. Recheck after acquiring the profile lock.
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await Account.AccountDeletionMutationAdmission.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var preference = await GetOrCreatePreferencesAsync(db, userProfileId, cancellationToken);
        if (pushEnabled is { } enabled)
        {
            preference.DueRemindersPushEnabled = enabled;
            preference.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new NotificationPreferencesDto(preference.DueRemindersPushEnabled, ToUtcOffset(preference.UpdatedAt));
    }

    private async Task<NotificationPreferenceEntity> GetOrCreatePreferencesAsync(KanbanDbContext db, int userProfileId, CancellationToken cancellationToken)
    {
        var preference = await db.NotificationPreferences.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId,
            cancellationToken);
        if (preference != null)
        {
            return preference;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        preference = new NotificationPreferenceEntity
        {
            UserProfileId = userProfileId,
            DueRemindersPushEnabled = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.NotificationPreferences.Add(preference);
        return preference;
    }

    private async Task<int> ResolveUserProfileIdAsync(KanbanDbContext db, CancellationToken cancellationToken)
    {
        var currentUser = currentUserAccessor.GetCurrentUser();
        if (currentUser.UserProfileId is { } claimedUserProfileId)
        {
            return claimedUserProfileId;
        }

        var resolvedUserProfileId = await db.UserProfiles.AsNoTracking()
            .Where(user => user.Provider == currentUser.Provider && user.SubjectId == currentUser.SubjectId)
            .Select(user => (int?)user.Id)
            .SingleOrDefaultAsync(cancellationToken);
        return resolvedUserProfileId
            ?? throw new InvalidOperationException("Cloud notification endpoints require a provisioned Kanban account.");
    }

    private void EnsureProviderIsReady(string provider)
    {
        if (provider == NotificationConstants.ProviderFcm)
        {
            var fcmStatus = FcmConfigurationEvaluator.Evaluate(options.Value.Push.Fcm);
            if (!fcmStatus.IsReady)
            {
                throw new PushProviderUnavailableException(provider, "fcm_unavailable");
            }

            return;
        }

        if (provider != NotificationConstants.ProviderWebPush)
        {
            return;
        }

        var webPushStatus = WebPushConfigurationEvaluator.Evaluate(options.Value.Push.WebPush);
        if (!webPushStatus.IsReady)
        {
            throw new PushProviderUnavailableException(provider, "web_push_unavailable");
        }
    }

    private static string NormalizeProvider(string provider)
    {
        var normalized = provider.Trim().ToLowerInvariant();
        return normalized is NotificationConstants.ProviderWebPush or NotificationConstants.ProviderApns or NotificationConstants.ProviderWns or NotificationConstants.ProviderFcm
            ? normalized
            : throw new ArgumentException("Unsupported push notification provider.", nameof(provider));
    }

    private static string ExtractWebPushEndpoint(string subscriptionJson)
    {
        var json = RequireTrimmed(subscriptionJson, "Web Push subscription is required.", int.MaxValue);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("endpoint", out var endpointProperty) || endpointProperty.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("Web Push subscription endpoint is required.", nameof(subscriptionJson));
        }

        var endpoint = endpointProperty.GetString();
        WebPushEndpointPolicy.RequireEndpoint(endpoint);
        return endpoint!;
    }

    private static string SerializeMetadata(Dictionary<string, string>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return "{}";
        }

        var cleaned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var serialized = "{}";
        foreach (var pair in metadata.Where(pair => !string.IsNullOrWhiteSpace(pair.Key)).Take(MetadataEntryLimit))
        {
            var key = Truncate(pair.Key.Trim(), MetadataKeyMaxLength);
            var value = Truncate(pair.Value?.Trim() ?? string.Empty, MetadataValueMaxLength);
            cleaned[key] = value;

            var candidate = JsonSerializer.Serialize(cleaned);
            if (candidate.Length <= MetadataJsonMaxLength)
            {
                serialized = candidate;
                continue;
            }

            cleaned.Remove(key);
        }

        return serialized;
    }

    private static string RequireTrimmed(string value, string message, int maxLength)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException(message);
        }

        return Truncate(trimmed, maxLength);
    }

    private static string Truncate(string value, int maxLength) =>
        maxLength == int.MaxValue || value.Length <= maxLength ? value : value[..maxLength];

    private static NotificationPushEndpointDto ToDto(NotificationPushEndpointEntity endpoint) => new(
        endpoint.Id,
        endpoint.Provider,
        endpoint.DeviceType,
        endpoint.DeviceId,
        endpoint.Status,
        ToUtcOffset(endpoint.CreatedAt),
        ToUtcOffset(endpoint.UpdatedAt),
        ToUtcOffset(endpoint.LastDeliveryAt),
        ToUtcOffset(endpoint.LastFailureAt));

    private static DateTimeOffset ToUtcOffset(DateTime value) =>
        new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static DateTimeOffset? ToUtcOffset(DateTime? value) =>
        value is null ? null : ToUtcOffset(value.Value);
}

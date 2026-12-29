namespace KanbanTasker.Shared.Dto;

public sealed record NotificationPushConfigDto(
    bool WebPushEnabled,
    bool WebPushReady,
    string WebPushPublicKey,
    string ServiceWorkerPath,
    bool ApnsEnabled,
    bool FcmEnabled = false,
    bool FcmReady = false);

public sealed record NotificationPushEndpointDto(
    long Id,
    string Provider,
    string DeviceType,
    string DeviceId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastDeliveryAt,
    DateTimeOffset? LastFailureAt);

public sealed record RegisterNotificationPushEndpointRequestDto
{
    public string Provider { get; init; } = string.Empty;
    public string DeviceType { get; init; } = string.Empty;
    public string DeviceId { get; init; } = string.Empty;
    public string Token { get; init; } = string.Empty;
    public string SubscriptionJson { get; init; } = string.Empty;
    public string UserAgent { get; init; } = string.Empty;
    public Dictionary<string, string> Metadata { get; init; } = [];
}

public sealed record UnregisterNotificationPushEndpointRequestDto
{
    public string Provider { get; init; } = string.Empty;
    public string DeviceId { get; init; } = string.Empty;
}

public sealed record NotificationPreferencesDto(
    bool DueRemindersPushEnabled,
    DateTimeOffset UpdatedAt);

public sealed record UpdateNotificationPreferencesRequestDto
{
    public bool? DueRemindersPushEnabled { get; init; }
}

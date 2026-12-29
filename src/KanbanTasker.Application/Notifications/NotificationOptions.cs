namespace KanbanTasker.Application.Notifications;

public sealed class NotificationOptions
{
    public NotificationPushOptions Push { get; set; } = new();
    public ReminderWorkerOptions ReminderWorker { get; set; } = new();
}

public sealed class NotificationPushOptions
{
    public WebPushOptions WebPush { get; set; } = new();
    public ApnsOptions Apns { get; set; } = new();
    public WnsOptions Wns { get; set; } = new();
    public FcmOptions Fcm { get; set; } = new();
}

public sealed class WebPushOptions
{
    public bool Enabled { get; set; }
    public string PublicKey { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public string Subject { get; set; } = "mailto:support@example.invalid";
    public string ServiceWorkerPath { get; set; } = "/push-sw.js";
}

public sealed class ApnsOptions
{
    public bool Enabled { get; set; }
    public string TeamId { get; set; } = string.Empty;
    public string KeyId { get; set; } = string.Empty;
    public string BundleId { get; set; } = string.Empty;
    public string PrivateKey { get; set; } = string.Empty;
    public bool UseSandbox { get; set; } = true;
}

public sealed class WnsOptions
{
    public bool Enabled { get; set; }
    public string TenantId { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
}

public sealed class FcmOptions
{
    public bool Enabled { get; set; }
    public bool ValidateAuthorityOnStartup { get; set; }
    public string ProjectId { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public DateTimeOffset? PrivateSmokeExpiresAt { get; set; }
}

public sealed class ReminderWorkerOptions
{
    public bool Enabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 30;
    public int BatchSize { get; set; } = 50;
    public int LockSeconds { get; set; } = 120;
    public int MaxAttempts { get; set; } = 5;
    public int FreshnessWindowMinutes { get; set; } = 120;
}

namespace KanbanTasker.Application.Email;

public sealed class EmailOptions
{
    public bool Enabled { get; set; }

    public string Provider { get; set; } = "Smtp";

    public string FromAddress { get; set; } = "notifications@example.invalid";

    public string FromName { get; set; } = "Kanban Tasker";

    public string ReplyToAddress { get; set; } = "support@example.invalid";

    public string CloudAppUrl { get; set; } = "https://cloud.example.invalid";

    public string WindowsAppUrl { get; set; } = "https://example.invalid/windows";

    public string PrivacyPolicyUrl { get; set; } = "https://example.invalid/privacy";

    public string SupportEmail { get; set; } = "support@example.invalid";

    public EmailSmtpOptions Smtp { get; set; } = new();

    public EmailPostmarkOptions Postmark { get; set; } = new();

    public EmailOutboxOptions Outbox { get; set; } = new();
}

public sealed class EmailSmtpOptions
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public bool UseStartTls { get; set; } = true;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

public sealed class EmailPostmarkOptions
{
    public string ServerToken { get; set; } = string.Empty;

    public string MessageStream { get; set; } = "outbound";
}

public sealed class EmailOutboxOptions
{
    public int BatchSize { get; set; } = 20;

    public int PollIntervalSeconds { get; set; } = 30;

    public int MaxAttempts { get; set; } = 5;
}

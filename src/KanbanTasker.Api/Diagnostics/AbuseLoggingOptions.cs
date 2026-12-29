namespace KanbanTasker.Api.Diagnostics;

public sealed class AbuseLoggingOptions
{
    public bool Enabled { get; set; } = true;
    public bool HashRemoteIp { get; set; } = true;
}

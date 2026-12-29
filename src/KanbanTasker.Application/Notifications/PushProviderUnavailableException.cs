namespace KanbanTasker.Application.Notifications;

public sealed class PushProviderUnavailableException(string provider, string code)
    : Exception("The requested push provider is unavailable.")
{
    public string Provider { get; } = provider;
    public string Code { get; } = code;
}

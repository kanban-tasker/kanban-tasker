namespace KanbanTasker.Api.Client;

public sealed class CloudSessionRefreshUnavailableException : Exception
{
    public CloudSessionRefreshUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

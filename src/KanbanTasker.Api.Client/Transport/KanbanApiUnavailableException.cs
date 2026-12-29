namespace KanbanTasker.Api.Client;

public sealed class KanbanApiUnavailableException : Exception
{
    public KanbanApiUnavailableException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

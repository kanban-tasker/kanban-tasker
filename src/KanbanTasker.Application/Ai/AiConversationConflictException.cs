namespace KanbanTasker.Application.Ai;

public sealed class AiConversationConflictException(string code, string message, Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    public string Code { get; } = code;
}

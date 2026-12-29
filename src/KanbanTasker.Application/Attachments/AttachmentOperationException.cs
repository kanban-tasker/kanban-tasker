namespace KanbanTasker.Application.Attachments;

public sealed class AttachmentOperationException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

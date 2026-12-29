namespace KanbanTasker.Shared.Models;

public sealed class AiConversationPageQuery
{
    public long? AnchorConversationId { get; set; }
    public long? BeforeConversationId { get; set; }
}

public sealed class AiMessagePageQuery
{
    public long? AnchorMessageId { get; set; }
    public long? BeforeMessageId { get; set; }
}

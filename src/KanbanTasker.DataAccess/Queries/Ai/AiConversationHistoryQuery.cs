using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Queries;

public static class AiConversationHistoryQuery
{
    // Preserve the existing first-80 policy. Paging the UI must not select model context.
    public static async Task<IReadOnlyList<AiConversationContextMessageDto>> ReadAsync(
        KanbanDbContext db,
        long conversationId,
        CancellationToken cancellationToken)
    {
        var query = db.AiConversationMessages.AsNoTracking().Where(message => message.ConversationId == conversationId);
        var ordered = db.Database.IsSqlite()
            ? query.OrderBy(message => SqliteDateFunctions.UtcTicks(message.CreatedAt)).ThenBy(message => message.Id)
            : query.OrderBy(message => message.CreatedAt).ThenBy(message => message.Id);
        return await ordered.Take(80).Select(message => new AiConversationContextMessageDto
        {
            Role = message.Role,
            Content = message.Content
        }).ToListAsync(cancellationToken);
    }
}

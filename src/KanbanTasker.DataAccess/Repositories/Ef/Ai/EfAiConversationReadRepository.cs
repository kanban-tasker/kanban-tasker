using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfAiConversationReadRepository(IDbContextFactory<KanbanDbContext> factory) : IAiConversationReadRepository
{
    public async Task<AiConversationSummaryDto> ReadSummaryAsync(int accountId, int workspaceId, long conversationId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await ReadSummaryAsync(db, accountId, workspaceId, conversationId, cancellationToken);
    }

    public async Task<AiConversationContextDto> ReadContextAsync(int accountId, int workspaceId, long conversationId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var summary = await ReadSummaryAsync(db, accountId, workspaceId, conversationId, cancellationToken);
        var messages = await AiConversationHistoryQuery.ReadAsync(db, conversationId, cancellationToken);
        await ReadSummaryAsync(db, accountId, workspaceId, conversationId, cancellationToken);
        return new(summary, messages, "first-80-created-at-id-v1");
    }

    private static async Task<AiConversationSummaryDto> ReadSummaryAsync(KanbanDbContext db, int accountId, int workspaceId, long conversationId, CancellationToken cancellationToken) =>
        await db.AiConversations.AsNoTracking().Where(conversation => conversation.Id == conversationId &&
            conversation.WorkspaceId == workspaceId && conversation.UserProfileId == accountId &&
            conversation.Workspace!.ArchivedAt == null && conversation.Workspace.DeletionToken == null &&
            conversation.Workspace.Members.Any(member => member.UserProfileId == accountId))
            .Select(conversation => new AiConversationSummaryDto
            {
                Id = conversation.Id,
                WorkspaceId = conversation.WorkspaceId,
                BoardId = conversation.BoardId,
                Title = conversation.Title,
                CreatedAt = conversation.CreatedAt,
                UpdatedAt = conversation.UpdatedAt,
                LastMessageAt = conversation.LastMessageAt
            }).SingleOrDefaultAsync(cancellationToken)
        ?? throw new CollectionPageException("paging_resource_not_found", "The requested conversation was not found.");
}

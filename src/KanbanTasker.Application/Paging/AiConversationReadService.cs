using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Paging;

public sealed class AiConversationReadService(IAiConversationReadRepository repository, IBillingFeatureGate billing)
{
    public async Task<AiConversationSummaryDto> GetSummaryAsync(WorkspaceSession session, long conversationId, CancellationToken cancellationToken)
    {
        await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
        return await repository.ReadSummaryAsync(session.UserProfileId, session.WorkspaceId, conversationId, cancellationToken);
    }

    public async Task<AiConversationContextDto> GetContextAsync(WorkspaceSession session, long conversationId, CancellationToken cancellationToken)
    {
        await billing.EnsureAiAssistantAllowedAsync(session.UserProfileId.ToString(), cancellationToken);
        return await repository.ReadContextAsync(session.UserProfileId, session.WorkspaceId, conversationId, cancellationToken);
    }
}

using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Incremental library reads. Message editing/execution still uses full conversation details.</summary>
public interface IClientPagedAiConversationStore
{
    Task<PageDto<AiConversationSummaryDto>> ListPageAsync(
        PageRequest page,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null,
        WorkspaceDataMode? mode = null, long? anchorConversationId = null, long? beforeConversationId = null);
}

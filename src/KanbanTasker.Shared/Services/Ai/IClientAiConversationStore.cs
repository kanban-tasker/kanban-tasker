using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public interface IClientAiConversationStore
{
    bool ShowsCreditMetadata { get; }

    Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task<AiConversationDetailDto> CreateAsync(
        int? boardId,
        string? title = null,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task<AiConversationDetailDto> GetAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task DeleteAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task DeleteCloudHistoryAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        long conversationId,
        string content,
        string clientMessageId,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages,
        CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);

    Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null);
}

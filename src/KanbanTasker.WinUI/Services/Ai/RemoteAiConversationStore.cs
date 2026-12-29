using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Models;
using KanbanTasker.Presentation.Services;

namespace KanbanTasker.WinUI.Services.Ai;

public sealed partial class RemoteAiConversationStore(
    KanbanApiClient apiClient,
    IWorkspaceSelectionService workspaceSelectionService,
    IBackendSessionService session,
    IApiAccessTokenProvider tokens) : IClientAiConversationStore, IClientPagedAiConversationStore, IClientAiHistoryReader, IClientAiExchangeStore
{
    public bool ShowsCreditMetadata => true;

    public async Task<PageDto<AiConversationSummaryDto>> ListPageAsync(
        PageRequest page, CancellationToken cancellationToken = default,
        ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null,
        long? anchorConversationId = null, long? beforeConversationId = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var capabilities = await apiClient.GetPagingCapabilitiesAsync(cancellationToken, token);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        if (capabilities is not { Version: 1 } || !System.Linq.Enumerable.Contains(capabilities.Collections, "ai-conversations")
            || anchorConversationId.HasValue && !System.Linq.Enumerable.Contains(capabilities.Collections, "ai-conversation-anchors")
            || beforeConversationId.HasValue && !System.Linq.Enumerable.Contains(capabilities.Collections, "ai-conversation-before-anchors"))
            throw new InvalidOperationException("This backend does not yet support the required conversation paging contract.");

        var result = await apiClient.GetAiConversationsPageAsync(workspaceId, page, cancellationToken, token,
            anchorConversationId, beforeConversationId);
        VerifyPageOwner(account, workspaceId, cancellationToken);
        if (System.Linq.Enumerable.Any(result.Items, row => row.WorkspaceId != workspaceId))
            throw new InvalidOperationException("Kora returned conversations outside the requested workspace.");
        return result;
    }

    private void VerifyPageOwner(ClientBillingAccountContext account, int workspaceId, CancellationToken cancellationToken)
    {
        VerifyAccount(account, cancellationToken);
        if (workspaceSelectionService.CurrentWorkspaceId != workspaceId)
            throw new OperationCanceledException("The conversation workspace changed.");
    }

    public async Task<IReadOnlyList<AiConversationSummaryDto>> ListAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var result = await apiClient.GetAiConversationsAsync(workspaceId, cancellationToken, token);
        VerifyAccount(account, cancellationToken);
        return result;
    }

    public async Task<AiConversationDetailDto> CreateAsync(
        int? boardId,
        string? title = null,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var result = await apiClient.CreateAiConversationAsync(
            workspaceId,
            new CreateAiConversationRequestDto { BoardId = boardId, Title = title },
            cancellationToken, token);
        VerifyAccount(account, cancellationToken);
        return result;
    }

    public async Task<AiConversationDetailDto> GetAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var result = await apiClient.GetAiConversationAsync(workspaceId, conversationId, cancellationToken, token);
        VerifyAccount(account, cancellationToken);
        return result;
    }

    public async Task DeleteAsync(long conversationId, CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        await apiClient.DeleteAiConversationAsync(workspaceId, conversationId, cancellationToken, token);
        VerifyAccount(account, cancellationToken);
    }

    public async Task DeleteCloudHistoryAsync(CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        var token = await GetAccountTokenAsync(account, cancellationToken);
        await apiClient.DeleteAllAiConversationsAsync(cancellationToken, token);
        VerifyAccount(account, cancellationToken);
    }

    public async Task<SendAiConversationMessageResponseDto> SendMessageAsync(
        long conversationId,
        string content,
        string clientMessageId,
        int? boardId,
        IReadOnlyList<AiConversationContextMessageDto> contextMessages,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var result = await apiClient.SendAiConversationMessageAsync(
            workspaceId,
            conversationId,
            new SendAiConversationMessageRequestDto
            {
                Content = content,
                ClientMessageId = clientMessageId,
                BoardId = boardId,
                ContextMessages = contextMessages
            },
            cancellationToken, token);
        VerifyAccount(account, cancellationToken);
        return result;
    }

    private ClientBillingAccountContext CaptureAccount()
    {
        var generation = session.AuthenticationGeneration;
        return new(session.GetRememberedUser()?.Id, generation);
    }

    private void VerifyAccount(ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (account.AccountId is not int id) throw new OperationCanceledException("Sign in before using cloud Kora.");
        session.CommitAccountState(id, account.AuthenticationGeneration, () => { });
    }

    private async Task<string> GetAccountTokenAsync(ClientBillingAccountContext account, CancellationToken cancellationToken)
    {
        VerifyAccount(account, cancellationToken);
        var token = await tokens.GetAccessTokenAsync(cancellationToken);
        VerifyAccount(account, cancellationToken);
        if (string.IsNullOrWhiteSpace(token)) throw new OperationCanceledException("Sign in again before using cloud Kora.");
        return token;
    }

    public async Task<ExecuteAiConversationActionResponseDto> ExecuteActionAsync(
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default, ClientBillingAccountContext? account = null, WorkspaceDataMode? mode = null)
    {
        account ??= CaptureAccount();
        VerifyAccount(account, cancellationToken);
        var workspaceId = await RequireWorkspaceIdAsync(cancellationToken);
        var token = await GetAccountTokenAsync(account, cancellationToken);
        var result = await apiClient.ExecuteAiConversationActionAsync(workspaceId, conversationId, actionId, cancellationToken, token);
        VerifyAccount(account, cancellationToken);
        return result;
    }

    private async Task<int> RequireWorkspaceIdAsync(CancellationToken cancellationToken)
    {
        await workspaceSelectionService.InitializeAsync();
        return workspaceSelectionService.CurrentWorkspaceId
            ?? throw new InvalidOperationException("Select a workspace before using Kora conversation history.");
    }
}

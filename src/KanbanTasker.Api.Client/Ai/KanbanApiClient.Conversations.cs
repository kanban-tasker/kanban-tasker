using System.Net;
using System.Net.Http.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AiChatResponse> ChatAsync(AiChatRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/ai/chat", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AiChatResponse>(cancellationToken))!;
    }

    public async Task<AiChatResponse> ChatAsync(int workspaceId, AiChatRequest request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/workspaces/{workspaceId}/ai/chat", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AiChatResponse>(cancellationToken))!;
    }

    public async Task<AiToolResult> ExecuteAiActionAsync(AiToolCall request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/ai/actions/execute", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AiToolResult>(cancellationToken))!;
    }

    public async Task<AiToolResult> ExecuteAiActionAsync(int workspaceId, AiToolCall request, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync($"api/v1/workspaces/{workspaceId}/ai/actions/execute", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AiToolResult>(cancellationToken))!;
    }

    public async Task<IReadOnlyList<AiConversationSummaryDto>> GetAiConversationsAsync(
        int workspaceId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(page => GetAiConversationsPageAsync(workspaceId, page,
            cancellationToken, accountAccessToken), cancellationToken);

    public async Task<AiConversationDetailDto> CreateAiConversationAsync(
        int workspaceId,
        CreateAiConversationRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/ai/conversations",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AiConversationDetailDto>(cancellationToken))!;
    }

    public async Task<AiConversationDetailDto> GetAiConversationAsync(
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<AiConversationDetailDto>(
            $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}",
            cancellationToken, accountAccessToken: accountAccessToken) ?? throw new KanbanApiException(HttpStatusCode.NotFound, "AI conversation was not found.");

    public async Task DeleteAiConversationAsync(
        int workspaceId,
        long conversationId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete, $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteAllAiConversationsAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete, "api/v1/ai/conversations", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<SendAiConversationMessageResponseDto> SendAiConversationMessageAsync(
        int workspaceId,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/messages",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<SendAiConversationMessageResponseDto>(cancellationToken))!;
    }

    public async Task<ExecuteAiConversationActionResponseDto> ExecuteAiConversationActionAsync(
        int workspaceId,
        long conversationId,
        long actionId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/actions/{actionId}/execute",
            null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ExecuteAiConversationActionResponseDto>(cancellationToken))!;
    }

    public async Task<BillingUsageQuoteResponseDto> QuoteAiChatUsageAsync(
        AiChatRequest request,
        CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/billing/usage/ai-chat/quote", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BillingUsageQuoteResponseDto>(cancellationToken))!;
    }
}

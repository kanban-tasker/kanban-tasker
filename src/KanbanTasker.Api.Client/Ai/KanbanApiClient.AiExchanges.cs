using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<AiConversationExchangeResultDto> SendAiConversationMessageIncrementalAsync(
        int workspaceId,
        long conversationId,
        SendAiConversationMessageRequestDto request,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post,
            $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/messages/send",
            JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AiConversationExchangeResultDto>(cancellationToken)
            ?? throw new InvalidDataException("The AI exchange response is empty.");
    }

    public async Task<AiConversationExchangeStatusDto> GetAiConversationExchangeStatusAsync(
        int workspaceId,
        long conversationId,
        string clientMessageId,
        CancellationToken cancellationToken = default,
        string? accountAccessToken = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientMessageId);
        return await GetJsonAsync<AiConversationExchangeStatusDto>(
            $"api/v1/workspaces/{workspaceId}/ai/conversations/{conversationId}/messages/status?clientMessageId={Uri.EscapeDataString(clientMessageId)}",
            cancellationToken, accountAccessToken: accountAccessToken)
            ?? throw new InvalidDataException("The AI exchange status response is empty.");
    }
}

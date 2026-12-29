using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Application.Ai;

public interface IAiDirectChatService
{
    Task<AiChatResponse> SendAsync(WorkspaceSession session, AiChatRequest request, string requestIdentity, CancellationToken cancellationToken);
    Task<AiDirectChatStatus> GetStatusAsync(WorkspaceSession session, string requestIdentity, CancellationToken cancellationToken);
}

public sealed record AiDirectChatStatus(string State, AiChatResponse? Result = null, int? RetryAfterSeconds = null);

public interface IAiDirectResponseProtector
{
    string Protect(int accountId, int workspaceId, string identityHash, string response);
    string Unprotect(int accountId, int workspaceId, string identityHash, string protectedResponse);
}

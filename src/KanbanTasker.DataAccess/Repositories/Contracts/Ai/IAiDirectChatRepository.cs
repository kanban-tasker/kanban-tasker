namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAiDirectChatRepository
{
    Task<DirectChatReceipt?> FindAsync(int accountId, int workspaceId, string identityHash, CancellationToken cancellationToken);
    Task<DirectChatAcceptance> AcceptAsync(DirectChatAcceptanceRequest request, CancellationToken cancellationToken);
    Task ProviderStartingAsync(long operationId, string token, string reservationJson, CancellationToken cancellationToken);
    Task PersistResponseAsync(long operationId, string token, string protectedResponse, string commitJson,
        TimeSpan responseRetention, CancellationToken cancellationToken);
}

public sealed record DirectChatAcceptanceRequest(int AccountId, int WorkspaceId, string IdentityHash,
    string RequestHash, string AttemptToken, string ReservationRequestJson, int? BoardId = null);

public sealed record DirectChatReceipt(long Id, long AccountingOperationId, string RequestHash,
    string Status, string ProtectedResponse, bool ResponseExpired, string FailureCode = "");

public sealed record DirectChatAcceptance(DirectChatReceipt Receipt, bool Accepted);

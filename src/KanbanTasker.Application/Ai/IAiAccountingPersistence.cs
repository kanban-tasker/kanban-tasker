using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Ai;

/// <summary>Durable accounting transitions. No provider call or mutable entity crosses this port.</summary>
public interface IAiAccountingPersistence
{
    Task<AiAccountingAccepted> AcceptAsync(AiAccountingAcceptance acceptance, CancellationToken cancellationToken);

    Task<IReadOnlyList<long>> PrepareRecoveryBatchAsync(CancellationToken cancellationToken);

    Task<bool> TryClaimAsync(long id, string token, CancellationToken cancellationToken);

    Task<bool> RenewAsync(long id, string token, CancellationToken cancellationToken);

    Task<AiAccountingSnapshot?> ReadOwnedAsync(long id, string token, CancellationToken cancellationToken);

    Task<AiAccountingSnapshot?> FindForExchangeAsync(long exchangeId, CancellationToken cancellationToken);

    Task RecordProviderStartingAsync(long id, string token, AiAccountingReservationWrite reservation,
        CancellationToken cancellationToken);

    Task PersistReplyAsync(long id, string token, AiAccountingReplyWrite reply,
        CancellationToken cancellationToken);

    Task RecordReleasePendingAsync(long id, string token, string reservationJson,
        CancellationToken cancellationToken);

    Task CompleteCommitAsync(long id, string token, int? quantity, string usageEventId,
        CancellationToken cancellationToken);

    Task CompleteReleaseAsync(long id, string token, CancellationToken cancellationToken);

    Task RejectReservationAsync(long id, string token, CancellationToken cancellationToken);

    Task DeferAsync(long id, string token, CancellationToken cancellationToken);

    Task<IReadOnlyList<AiLegacyAccountingCandidate>> FindLegacyDueAsync(CancellationToken cancellationToken);

    Task<AiLegacyAccountingCandidate> ReadLegacyAsync(long exchangeId, int accountId, int workspaceId,
        CancellationToken cancellationToken);

    Task<AiAccountingSnapshot> AdoptLegacyAsync(AiLegacyAccountingAdoption adoption,
        CancellationToken cancellationToken);
}

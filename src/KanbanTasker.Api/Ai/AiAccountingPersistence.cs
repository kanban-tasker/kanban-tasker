using KanbanTasker.Application.Ai;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.DataAccess.Repositories.Ef;

namespace KanbanTasker.Api.Ai;

/// <summary>Composition bridge: Application owns the port; DataAccess never references Application.</summary>
public sealed class AiAccountingPersistence(EfAiAccountingRepository repository) : IAiAccountingPersistence
{
    public Task<AiAccountingAccepted> AcceptAsync(AiAccountingAcceptance acceptance, CancellationToken ct) =>
        repository.AcceptAsync(acceptance, ct);

    public Task<IReadOnlyList<long>> PrepareRecoveryBatchAsync(CancellationToken ct) =>
        repository.PrepareRecoveryBatchAsync(ct);

    public Task<bool> TryClaimAsync(long id, string token, CancellationToken ct) =>
        repository.TryClaimAsync(id, token, ct);

    public Task<bool> RenewAsync(long id, string token, CancellationToken ct) =>
        repository.RenewAsync(id, token, ct);

    public Task<AiAccountingSnapshot?> ReadOwnedAsync(long id, string token, CancellationToken ct) =>
        repository.ReadOwnedAsync(id, token, ct);

    public Task<AiAccountingSnapshot?> FindForExchangeAsync(long exchangeId, CancellationToken ct) =>
        repository.FindForExchangeAsync(exchangeId, ct);

    public Task RecordProviderStartingAsync(long id, string token, AiAccountingReservationWrite reservation,
        CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.RecordProviderStartingAsync(id, token, reservation, ct));

    public Task PersistReplyAsync(long id, string token, AiAccountingReplyWrite reply, CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.PersistReplyAsync(id, token, reply, ct));

    public Task RecordReleasePendingAsync(long id, string token, string reservationJson, CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.RecordReleasePendingAsync(id, token, reservationJson, ct));

    public Task CompleteCommitAsync(long id, string token, int? quantity, string usageEventId, CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.CompleteCommitAsync(id, token, quantity, usageEventId, ct));

    public Task CompleteReleaseAsync(long id, string token, CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.CompleteReleaseAsync(id, token, ct));

    public Task RejectReservationAsync(long id, string token, CancellationToken ct) =>
        TranslateOwnershipAsync(() => repository.RejectReservationAsync(id, token, ct));

    public Task DeferAsync(long id, string token, CancellationToken ct) =>
        repository.DeferAsync(id, token, ct);

    public Task<IReadOnlyList<AiLegacyAccountingCandidate>> FindLegacyDueAsync(CancellationToken ct) =>
        repository.FindLegacyDueAsync(ct);

    public Task<AiLegacyAccountingCandidate> ReadLegacyAsync(long exchangeId, int accountId, int workspaceId,
        CancellationToken ct) =>
        repository.ReadLegacyAsync(exchangeId, accountId, workspaceId, ct);

    public Task<AiAccountingSnapshot> AdoptLegacyAsync(AiLegacyAccountingAdoption adoption, CancellationToken ct) =>
        repository.AdoptLegacyAsync(adoption, ct);

    private static async Task TranslateOwnershipAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (AiAccountingOwnershipException)
        {
            throw new AiConversationConflictException("ai_request_in_progress", "This AI attempt no longer owns its operation.");
        }
    }
}

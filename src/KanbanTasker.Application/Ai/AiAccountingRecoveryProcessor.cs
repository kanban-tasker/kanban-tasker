using System.Text.Json;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Workers;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Application.Ai;

/// <summary>Reconciles accepted accounting only. It never invokes an AI provider or a tool.</summary>
public sealed class AiAccountingRecoveryProcessor(
    IAiAccountingPersistence persistence,
    IDurableBillingUsageGate billing,
    IWorkerShutdown? shutdown = null)
{
    public async Task RecoverDueAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        await new AiLegacyAccountingRecovery(persistence, billing).AdoptDueAsync(claims.Token);
        var due = await persistence.PrepareRecoveryBatchAsync(claims.Token);
        foreach (var id in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            await TryRecoverAsync(id, cancellationToken);
        }
    }

    public async Task<bool> TryRecoverAsync(long id, CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        var token = "v1:" + Guid.NewGuid().ToString("N");
        if (!await persistence.TryClaimAsync(id, token, claims.Token)) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await using var lease = new AiAccountingLease(persistence, id, token, deadline.Token);
        try
        {
            await ReconcileOwnedAsync(id, token, lease.Token);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            await DeferOwnedAsync(id, token);
            return false;
        }
    }

    internal async Task ReconcileOwnedAsync(long id, string token, CancellationToken cancellationToken)
    {
        var operation = await persistence.ReadOwnedAsync(id, token, cancellationToken)
            ?? throw new AiConversationConflictException("ai_request_in_progress", "The accounting attempt is no longer active.");
        if (operation.Status is "response_persisted" or "commit_pending")
        {
            await CommitAsync(operation, token, cancellationToken);
            return;
        }
        await ReleaseAsync(operation, token, cancellationToken);
    }

    private async Task CommitAsync(AiAccountingSnapshot operation, string token, CancellationToken cancellationToken)
    {
        var prepared = Read<PreparedAiUsageCommit>(operation.CommitRequestJson, 16000);
        var reservation = Read<BillingUsageReservation>(operation.ReservationJson, 4000);
        ValidateReservation(operation, reservation);
        if (prepared.Version != 1 || prepared.IsEnabled != reservation.IsEnabled
            || prepared.Request.ReservationId != reservation.ReservationId)
            throw new InvalidDataException("Inconsistent accounting commit recovery state.");
        if (prepared.AccountId is not null && prepared.AccountId != reservation.AccountId)
            throw new InvalidDataException("Inconsistent accounting commit owner.");
        // Old frozen records predate this local routing field. The provider payload stays unchanged.
        var commit = await billing.CommitPreparedAsync(prepared with { AccountId = reservation.AccountId }, cancellationToken);
        await persistence.CompleteCommitAsync(operation.Id, token, commit?.CommittedQuantity,
            commit?.UsageEventId ?? string.Empty, cancellationToken);
    }

    private async Task ReleaseAsync(AiAccountingSnapshot operation, string token, CancellationToken cancellationToken)
    {
        if (operation.Status is not ("reservation_pending" or "provider_in_progress" or "release_pending"))
            throw new InvalidDataException("Unsupported accounting recovery stage.");
        BillingUsageReservation reservation;
        if (string.IsNullOrEmpty(operation.ReservationJson))
        {
            var prepared = Read<PreparedAiUsageReservation>(operation.ReservationRequestJson, 16000);
            if (prepared.Version != 1 || prepared.AccountId != operation.UserProfileId.ToString())
                throw new InvalidDataException("Inconsistent reservation recovery owner.");
            // The original idempotency key and complete payload recover a lost response.
            try
            {
                reservation = await billing.ReservePreparedAsync(prepared, cancellationToken);
            }
            catch (Exception exception) when (exception is IBillingReservationFailure { ReservationDefinitelyRejected: true })
            {
                await RejectReservationOwnedAsync(operation.Id, token, cancellationToken);
                return;
            }
        }
        else
        {
            reservation = Read<BillingUsageReservation>(operation.ReservationJson, 4000);
        }
        ValidateReservation(operation, reservation);
        await persistence.RecordReleasePendingAsync(operation.Id, token, Write(reservation, 4000), cancellationToken);
        await billing.ReleaseAsync(reservation, "ai_execution_interrupted", cancellationToken);
        await persistence.CompleteReleaseAsync(operation.Id, token, cancellationToken);
    }

    internal Task RejectReservationOwnedAsync(long id, string token, CancellationToken cancellationToken) =>
        persistence.RejectReservationAsync(id, token, cancellationToken);

    internal async Task DeferOwnedAsync(long id, string token)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await persistence.DeferAsync(id, token, timeout.Token);
        }
        catch
        {
            // The expiring database lease remains the recovery path if this write is unavailable.
        }
    }

    private static void ValidateReservation(AiAccountingSnapshot operation, BillingUsageReservation reservation)
    {
        if (reservation.AccountId != operation.UserProfileId.ToString() || string.IsNullOrWhiteSpace(reservation.ReservationId))
            throw new InvalidDataException("Inconsistent accounting reservation owner.");
    }

    internal static T Read<T>(string json, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > maximumLength)
            throw new InvalidDataException("Invalid accounting recovery payload length.");
        return JsonSerializer.Deserialize<T>(json, new JsonSerializerOptions { MaxDepth = 32 })
            ?? throw new InvalidDataException("Missing accounting recovery payload.");
    }

    internal static string Write<T>(T value, int maximumLength)
    {
        var json = JsonSerializer.Serialize(value);
        if (json.Length > maximumLength) throw new InvalidDataException("Accounting recovery payload is too large.");
        return json;
    }
}

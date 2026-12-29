using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Api.BillingEvents;

public sealed partial class BillingProductEventProcessor
{
    public async Task<int> RecoverDueAsync(CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        dbContext.Database.SetCommandTimeout(5);
        var expired = await BillingInboxOwnership.Exhaustible(dbContext).AsNoTracking()
            .OrderBy(item => item.Id).Select(item => item.Id).Take(100).ToListAsync(claims.Token);
        foreach (var id in expired) await BillingInboxOwnership.ExhaustAsync(dbContext, id, claims.Token);
        var due = await BillingInboxOwnership.Due(dbContext).AsNoTracking().OrderBy(item => item.Id)
            .Select(item => item.Id).Take(25).ToListAsync(claims.Token);
        var processed = 0;
        foreach (var id in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (claims.IsCancellationRequested) break;
            await ProcessRecordedAsync(id, cancellationToken);
            processed++;
        }
        return processed;
    }

    internal async Task<BillingProductEventResponse> ProcessRecordedAsync(long id, CancellationToken cancellationToken)
    {
        using var claims = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, shutdown?.StoppingToken ?? default);
        dbContext.Database.SetCommandTimeout(5);
        var token = "v1:" + Guid.NewGuid().ToString("N");
        if (await BillingInboxOwnership.ClaimAsync(dbContext, id, token, claims.Token) != 1)
        {
            var status = await dbContext.BillingProductEventInboxMessages.AsNoTracking().Where(item => item.Id == id)
                .Select(item => item.Status).SingleOrDefaultAsync(cancellationToken);
            return status switch
            {
                "processed" => new("duplicate"),
                "exhausted" => new("failed", "Billing event recovery requires operator review."),
                null => new("rejected", "Billing event was not recorded."),
                _ => new("accepted")
            };
        }

        var owned = await BillingInboxOwnership.Owned(dbContext, id, token).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (owned is null) return new("accepted");
        try
        {
            var envelope = BillingProductEventIdentity.Restore(owned);
            if (ValidateEnvelope(envelope) is not null ||
                !int.TryParse(envelope.AccountId, NumberStyles.None, CultureInfo.InvariantCulture, out var accountId) || accountId <= 0)
            {
                throw new InvalidDataException("The recorded Billing event requires operator review.");
            }

            var user = await dbContext.UserProfiles.AsNoTracking().SingleOrDefaultAsync(profile => profile.Id == accountId, cancellationToken);
            var note = user is null ? "Kanban user profile was not found." :
                string.IsNullOrWhiteSpace(GetRecipientEmail(user)) ? "No recipient email is available." : string.Empty;
            if (note.Length == 0 && envelope.EventType != "plan_access.changed")
            {
                // This stages a database outbox row; it does not send email or call Billing.
                await EnqueueEmailAsync(user!, envelope, cancellationToken);
            }

            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            if (await BillingInboxOwnership.CompleteAsync(dbContext, id, token, note, cancellationToken) != 1)
            {
                DetachPendingEffects();
                return new("accepted");
            }
            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new("accepted");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RecordFailureAsync(owned, token);
            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning("Billing inbox recovery failed. InboxId={InboxId}; ErrorType={ErrorType}", id, exception.GetType().Name);
            return await RecordFailureAsync(owned, token);
        }
    }

    private async Task<BillingProductEventResponse> RecordFailureAsync(BillingProductEventInboxEntity owned, string token)
    {
        DetachPendingEffects();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var delay = Math.Min(900, 30 * (1 << Math.Min(owned.AttemptCount - 1, 5)));
            if (await BillingInboxOwnership.FailAsync(dbContext, owned.Id, token, delay, deadline.Token) == 0 &&
                await dbContext.BillingProductEventInboxMessages.AsNoTracking()
                    .AnyAsync(item => item.Id == owned.Id && item.Status == "processed", deadline.Token))
            {
                return new("duplicate");
            }
        }
        catch (Exception exception)
        {
            // An accepted row survives loss of this request; expired ownership is polled again.
            logger.LogWarning("Billing inbox failure persistence deferred. InboxId={InboxId}; ErrorType={ErrorType}",
                owned.Id, exception.GetType().Name);
        }
        return new("failed", "Billing product event was recorded but side effects failed.");
    }

    private void DetachPendingEffects()
    {
        foreach (var entry in dbContext.ChangeTracker.Entries<TransactionalEmailOutboxMessageEntity>()
                     .Where(entry => entry.State == EntityState.Added).ToArray())
        {
            entry.State = EntityState.Detached;
        }
        foreach (var entry in dbContext.ChangeTracker.Entries<BillingProductEventInboxEntity>().ToArray())
        {
            entry.State = EntityState.Detached;
        }
    }
}

using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfAccountDeletionOperationRepository(IDbContextFactory<KanbanDbContext> factory)
    : IAccountDeletionOperationRepository
{
    public async Task<AccountDeletionOperationEntity?> FindForAccountAsync(int accountId, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.AccountDeletionOperations.AsNoTracking().SingleOrDefaultAsync(item => item.UserProfileId == accountId, cancellationToken);
    }

    public async Task<AccountDeletionAcceptance> AcceptAsync(AccountDeletionAcceptanceRequest request, CancellationToken cancellationToken)
    {
        if (request.AccountId < 1 || string.IsNullOrWhiteSpace(request.ProtectedPayload) || request.ProtectedPayload.Length > 128_000
            || request.PayloadLifetime <= TimeSpan.Zero || request.PayloadLifetime > TimeSpan.FromDays(7)
            || request.InitialStage is not (AccountDeletionStage.BillingPending or AccountDeletionStage.AppleExchangePending))
            throw new ArgumentException("Invalid bounded account-deletion acceptance.", nameof(request));
        AccountDeletionOwnership.ValidateToken(request.AttemptToken);
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, request.AccountId, cancellationToken);
        var existing = await db.AccountDeletionOperations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserProfileId == request.AccountId, cancellationToken);
        if (existing is not null) return new(existing, false);

        if (request.ExpectedAppleIdentities is { } expectedIdentities)
        {
            var currentIdentities = await db.UserIdentities.AsNoTracking()
                .Where(identity => identity.UserProfileId == request.AccountId && identity.Provider == "apple")
                .Select(identity => new AccountDeletionAppleIdentity(identity.Issuer, identity.Subject)).ToListAsync(cancellationToken);
            if (!currentIdentities.ToHashSet().SetEquals(expectedIdentities))
                throw new UnauthorizedAccessException("Linked Apple identities changed. Refresh deletion authorization.");
        }
        var now = new DateTimeOffset(await DatabaseClock.GetUtcNowAsync(db, cancellationToken));
        if (request.AppleGrant is { } grant) await ConsumeGrantAsync(db, request.AccountId, grant, now, cancellationToken);
        var profile = await db.UserProfiles.SingleAsync(item => item.Id == request.AccountId, cancellationToken);
        if (profile.DeletionRequestedAt is not null)
            throw new InvalidDataException("Account deletion admission has no matching recovery operation.");
        profile.DeletionRequestedAt = now;
        var operation = new AccountDeletionOperationEntity
        {
            UserProfileId = request.AccountId, ProtectedPayload = request.ProtectedPayload,
            Stage = AccountDeletionStages.Name(request.InitialStage),
            BillingRequestId = "kanban-deletion-" + Guid.NewGuid().ToString("N"),
            PayloadExpiresAt = now.Add(request.PayloadLifetime),
            AttemptToken = request.RequireReceiptAcknowledgement ? string.Empty : request.AttemptToken,
            LockedUntil = request.RequireReceiptAcknowledgement ? null : now.AddSeconds(AccountDeletionOwnership.LeaseSeconds),
            AttemptCount = request.RequireReceiptAcknowledgement ? 0 : 1,
            CreatedAt = now, UpdatedAt = now,
            Status = request.RequireReceiptAcknowledgement ? "awaiting_receipt" : "processing"
        };
        db.AccountDeletionOperations.Add(operation);
        AddAcceptanceAudit(db, operation, request.AuditContext);
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(operation, true);
    }

    private static async Task ConsumeGrantAsync(KanbanDbContext db, int accountId, AccountDeletionGrantClaim claim,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var grant = await db.AppleDeletionReauthorizationGrants.AsNoTracking().SingleOrDefaultAsync(item =>
            item.Id == claim.GrantId && item.UserProfileId == accountId && item.UserSessionId == claim.UserSessionId, cancellationToken);
        var session = await db.UserSessions.AsNoTracking().SingleOrDefaultAsync(item => item.Id == claim.UserSessionId
            && item.UserProfileId == accountId && item.SessionKey == claim.SessionKey, cancellationToken);
        if (grant is null || grant.ConsumedAt is not null || grant.ExpiresAt <= now
            || session is null || session.RevokedAt is not null || session.ExpiresAt <= now)
            throw new UnauthorizedAccessException("Apple deletion authorization is no longer valid.");
        if (!await db.UserIdentities.AnyAsync(item => item.UserProfileId == accountId && item.Provider == "apple"
                && item.Issuer == grant.AppleIssuer && item.Subject == grant.AppleSubject, cancellationToken))
            throw new UnauthorizedAccessException("The Apple identity is no longer linked to this account.");
        var changed = await db.AppleDeletionReauthorizationGrants.Where(item => item.Id == grant.Id && item.ConsumedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ConsumedAt, now)
                .SetProperty(item => item.ProtectedAuthorizationCode, string.Empty), cancellationToken);
        if (changed != 1) throw new UnauthorizedAccessException("Apple deletion authorization was already claimed.");
    }
}

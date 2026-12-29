using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Mcp;

public sealed record McpAuthorizationTransactionSnapshot(string ProtectedRequest, int? UserProfileId, DateTimeOffset ExpiresAt);

/// <summary>
/// Persistent browser/account binding and single-use approval. No OAuth protocol
/// validation or authentication is inferred from possession of a handle.
/// </summary>
public sealed class McpAuthorizationTransactionStore(McpDbContext db, TimeProvider timeProvider)
{
    public async Task CreateAsync(string handleHash, string browserBindingHash, string protectedRequest,
        Guid recoveryEpoch, CancellationToken cancellationToken)
    {
        ValidateHash(handleHash);
        ValidateHash(browserBindingHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedRequest);
        if (protectedRequest.Length > 16384 || recoveryEpoch == Guid.Empty)
        {
            throw new ArgumentException("The authorization transaction exceeds its permitted bounds.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await McpStorageCapacity.LockAsync(db, 1, cancellationToken);
        var now = timeProvider.GetUtcNow();
        if (await db.AuthorizationTransactions.Take(McpStorageCapacity.MaximumTransactions).CountAsync(cancellationToken)
                >= McpStorageCapacity.MaximumTransactions ||
            await db.AuthorizationTransactions.Where(item => item.BrowserBindingHash == browserBindingHash &&
                item.ExpiresAt > now && item.ConsumedAt == null)
                .Take(McpStorageCapacity.MaximumBrowserTransactions).CountAsync(cancellationToken)
                >= McpStorageCapacity.MaximumBrowserTransactions)
        {
            throw new McpStorageCapacityException();
        }

        db.AuthorizationTransactions.Add(new McpAuthorizationTransactionEntity
        {
            HandleHash = handleHash,
            BrowserBindingHash = browserBindingHash,
            ProtectedRequest = protectedRequest,
            RecoveryEpoch = recoveryEpoch,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(10)
        });

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public Task<McpAuthorizationTransactionSnapshot?> ReadAsync(string handleHash, string browserBindingHash,
        Guid recoveryEpoch, CancellationToken cancellationToken)
    {
        return Active(handleHash, browserBindingHash, recoveryEpoch)
            .Select(item => new McpAuthorizationTransactionSnapshot(item.ProtectedRequest, item.UserProfileId, item.ExpiresAt))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> BindAccountAsync(string handleHash, string browserBindingHash, Guid recoveryEpoch,
        int verifiedProfileId, string sessionBindingHash, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verifiedProfileId);
        ValidateHash(sessionBindingHash);

        // One conditional statement prevents simultaneous account switches from each
        // claiming the same browser transaction. Reopening the same session is harmless.
        var changed = await Active(handleHash, browserBindingHash, recoveryEpoch)
            .Where(item => item.UserProfileId == null ||
                (item.UserProfileId == verifiedProfileId && item.SessionBindingHash == sessionBindingHash))
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.UserProfileId, verifiedProfileId)
                .SetProperty(item => item.SessionBindingHash, sessionBindingHash), cancellationToken);

        return changed == 1;
    }

    public async Task<bool> ConsumeAsync(string handleHash, string browserBindingHash, Guid recoveryEpoch,
        int verifiedProfileId, string sessionBindingHash, CancellationToken cancellationToken)
    {
        if (db.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("Consent consumption must share the grant-creation transaction.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(verifiedProfileId);
        ValidateHash(sessionBindingHash);
        var consumedAt = timeProvider.GetUtcNow();
        var changed = await Active(handleHash, browserBindingHash, recoveryEpoch)
            .Where(item => item.UserProfileId == verifiedProfileId && item.SessionBindingHash == sessionBindingHash)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ConsumedAt, consumedAt), cancellationToken);

        return changed == 1;
    }

    public async Task<bool> DeclineAsync(McpConsentBinding binding, CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var consumed = await ConsumeAsync(binding.HandleHash, binding.BrowserBindingHash, binding.RecoveryEpoch,
            binding.UserProfileId, binding.SessionBindingHash, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return consumed;
    }

    private IQueryable<McpAuthorizationTransactionEntity> Active(string handleHash, string browserBindingHash, Guid epoch)
    {
        ValidateHash(handleHash);
        ValidateHash(browserBindingHash);
        var now = timeProvider.GetUtcNow();

        return db.AuthorizationTransactions.AsNoTracking().Where(item => item.HandleHash == handleHash &&
            item.BrowserBindingHash == browserBindingHash && item.RecoveryEpoch == epoch &&
            item.ExpiresAt > now && item.ConsumedAt == null);
    }

    private static void ValidateHash(string hash)
    {
        if (hash.Length != 64 || hash.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new ArgumentException("An authorization binding must be a SHA-256 hexadecimal digest.", nameof(hash));
        }
    }
}

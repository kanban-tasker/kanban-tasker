using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace KanbanTasker.DataAccess.Mcp;

public sealed record McpPruneResult(int ConsentTransactions, int ExpiredResults, int ExpiredMarkers,
    int Tokens, int Authorizations);

public sealed record McpInvalidationResult(int Grants, int Authorizations, int Tokens, int ConsentTransactions);

/// <summary>
/// Explicit operator maintenance of optional module state. Never migrates, removes
/// application sessions or tasks, or prunes replay evidence from an active grant.
/// </summary>
public sealed class McpMaintenanceStore(McpDbContext db, TimeProvider clock)
{
    public async Task<bool> TryResizeReceiptBudgetAsync(long expectedMaximum, long maximum, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedMaximum);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        var changed = await db.StorageBudgets.Where(item => item.Name == "receipts" &&
                item.Maximum == expectedMaximum && item.Used <= maximum)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Maximum, maximum), cancellationToken);
        return changed == 1;
    }

    public async Task<McpPruneResult> PruneAsync(int batchSize, CancellationToken cancellationToken)
    {
        if (batchSize is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        }

        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var consent = await ExecuteAsync(PruneConsent, now, batchSize, cancellationToken);
        var results = await ExecuteAsync(PruneResults, now, batchSize, cancellationToken);
        var markers = await ExecuteAsync(PruneMarkers, now, batchSize, cancellationToken);
        var tokens = await ExecuteAsync(PruneTokens, now, batchSize, cancellationToken);
        var authorizations = await ExecuteAsync(PruneAuthorizations, now, batchSize, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(consent, results, markers, tokens, authorizations);
    }

    /// <summary>
    /// Run only while every MCP admission/issuance surface is disabled and drained.
    /// The operator must also replace the external recovery epoch before re-enabling.
    /// </summary>
    public async Task<McpInvalidationResult> InvalidateRestoredAuthorityAsync(CancellationToken cancellationToken)
    {
        // Commit the admission stop independently. A later invalidation failure must
        // leave the restored module closed, rather than rolling this control back.
        await new McpRuntimeControlStore(db).ChangeAsync(McpRuntimeChange.DisableAll, cancellationToken);
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var grants = await db.Grants.Where(item => item.RevokedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.RevokedAt, now), cancellationToken);
        var authorizations = await db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreAuthorization>()
            .Where(item => item.Status != "revoked")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "revoked"), cancellationToken);
        var tokens = await db.Set<OpenIddict.EntityFrameworkCore.Models.OpenIddictEntityFrameworkCoreToken>()
            .Where(item => item.Status != "revoked")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "revoked"), cancellationToken);
        var consent = await db.AuthorizationTransactions.ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new(grants, authorizations, tokens, consent);
    }

    private async Task<int> ExecuteAsync(string sql, DateTimeOffset now, int batchSize, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection(),
            (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction()) { CommandTimeout = 5 };
        command.Parameters.AddWithValue(now);
        command.Parameters.AddWithValue(batchSize);

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // SKIP LOCKED keeps maintenance bounded and avoids waiting behind an active
    // consent/mutation. A later operator batch may process a skipped row.
    private const string PruneConsent = """
        WITH candidates AS (
            SELECT ctid FROM mcp."AuthorizationTransactions" WHERE "ExpiresAt" < $1
            ORDER BY "ExpiresAt" FOR UPDATE SKIP LOCKED LIMIT $2)
        DELETE FROM mcp."AuthorizationTransactions" a USING candidates c WHERE a.ctid = c.ctid
        """;

    private const string PruneResults = """
        WITH candidates AS (
            SELECT ctid FROM mcp."OperationReceipts" WHERE "ResultExpiresAt" < $1 AND "TaskVersion" IS NOT NULL
            ORDER BY "ResultExpiresAt" FOR UPDATE SKIP LOCKED LIMIT $2)
        UPDATE mcp."OperationReceipts" r SET "TaskVersion" = NULL FROM candidates c WHERE r.ctid = c.ctid
        """;

    // Keep TaskId in the minimal marker for current object authorization. Result
    // expiry does not erase the key, hash or ownership selector and permit re-execution.
    internal static readonly string PruneMarkers = $$"""
        WITH candidates AS (
            SELECT r.ctid FROM mcp."OperationReceipts" r
            WHERE r."MarkerExpiresAt" < COALESCE($1::timestamptz, transaction_timestamp())
                AND NOT EXISTS (SELECT 1 FROM mcp."Grants" g WHERE g."AuthorizationId" = r."AuthorizationId"
                    AND g."AbsoluteExpiresAt" + interval '{{McpReceiptRetention.TokenSafetyMarginSeconds}} seconds' >= COALESCE($1::timestamptz, transaction_timestamp()))
            ORDER BY r."MarkerExpiresAt" FOR UPDATE OF r SKIP LOCKED LIMIT $2)
        DELETE FROM mcp."OperationReceipts" r USING candidates c WHERE r.ctid = c.ctid
        """;

    // Retain redeemed refresh entries for the entire live grant, so replay detection
    // can revoke its family. Keep inactive authority for a further 30-day audit window.
    private const string PruneTokens = """
        WITH candidates AS (
            SELECT t.ctid FROM mcp."OpenIddictTokens" t WHERE t."CreationDate" < $1 - interval '30 days'
                AND (EXISTS (SELECT 1 FROM mcp."Grants" g WHERE g."AuthorizationId" = t."AuthorizationId"
                    AND (g."RevokedAt" < $1 - interval '30 days'
                        OR g."AbsoluteExpiresAt" < $1 - interval '30 days'
                        OR g."InactivityExpiresAt" < $1 - interval '30 days'))
                    OR (t."ExpirationDate" < $1 - interval '30 days' AND NOT EXISTS
                        (SELECT 1 FROM mcp."Grants" g WHERE g."AuthorizationId" = t."AuthorizationId")))
            ORDER BY t."CreationDate" FOR UPDATE OF t SKIP LOCKED LIMIT $2)
        DELETE FROM mcp."OpenIddictTokens" t USING candidates c WHERE t.ctid = c.ctid
        """;

    private const string PruneAuthorizations = """
        WITH candidates AS (
            SELECT a.ctid FROM mcp."OpenIddictAuthorizations" a
            WHERE a."CreationDate" < $1 - interval '30 days'
                AND NOT EXISTS (SELECT 1 FROM mcp."OpenIddictTokens" t WHERE t."AuthorizationId" = a."Id")
                AND (EXISTS (SELECT 1 FROM mcp."Grants" g WHERE g."AuthorizationId" = a."Id"
                    AND (g."RevokedAt" < $1 - interval '30 days'
                        OR g."AbsoluteExpiresAt" < $1 - interval '30 days'
                        OR g."InactivityExpiresAt" < $1 - interval '30 days'))
                    OR NOT EXISTS (SELECT 1 FROM mcp."Grants" g WHERE g."AuthorizationId" = a."Id"))
            ORDER BY a."CreationDate" FOR UPDATE OF a SKIP LOCKED LIMIT $2)
        DELETE FROM mcp."OpenIddictAuthorizations" a USING candidates c WHERE a.ctid = c.ctid
        """;
}

using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfListItemTagProjectionRepository(IDbContextFactory<KanbanDbContext> factory)
    : IListItemTagProjectionRepository
{
    public async Task<IReadOnlyList<int>> FindPendingAsync(int maximum, CancellationToken cancellationToken)
    {
        if (maximum is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(maximum));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.ListItemTagProjectionStates.AsNoTracking()
            .Where(state => state.WorkflowVersion == 1 && state.Status == "pending" && state.NextAttemptAt <= DateTime.UtcNow &&
                db.Lists.Any(list => list.Id == state.ListId && list.WorkspaceId != null &&
                    db.WorkspaceMembers.Any(member => member.WorkspaceId == list.WorkspaceId)))
            .OrderBy(state => state.LastProcessedAt).ThenBy(state => state.ListId)
            .Take(maximum).Select(state => state.ListId).ToArrayAsync(cancellationToken);
    }

    public async Task<ListItemTagProjectionOutcome> AdvanceAsync(int listId, int batchSize,
        Func<string, IReadOnlyList<ListItemTagMembership>> parse, int maximumRetryAgeHours, CancellationToken cancellationToken)
    {
        if (batchSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(batchSize));
        if (maximumRetryAgeHours is < 1 or > 168) throw new ArgumentOutOfRangeException(nameof(maximumRetryAgeHours));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(10);
        var workspaceId = await db.Lists.Where(list => list.Id == listId)
            .Select(list => list.WorkspaceId).SingleOrDefaultAsync(cancellationToken);
        if (workspaceId is null) return ListItemTagProjectionOutcome.Missing;
        var profiles = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId.Value, cancellationToken);
        if (profiles.Length == 0) return ListItemTagProjectionOutcome.Missing;
        await using var transaction = await ProfileMutationLock.BeginAsync(db, profiles, cancellationToken);
        if (!await SameScopeAsync(db, listId, workspaceId.Value, profiles, cancellationToken))
            return ListItemTagProjectionOutcome.Pending;
        var revisionScope = "workspace:" + workspaceId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!await LockStateAsync(db, listId, revisionScope, cancellationToken)) return ListItemTagProjectionOutcome.Missing;
        var state = await db.ListItemTagProjectionStates.AsNoTracking().SingleAsync(row => row.ListId == listId, cancellationToken);
        if (state.Status != "pending") return Outcome(state.Status);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        if (state.NextAttemptAt > now) return ListItemTagProjectionOutcome.Pending;
        if (state.FailureCount > 0 && state.LastProcessedAt <= now.AddHours(-maximumRetryAgeHours))
        {
            if (await CurrentState(db, state).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "attention")
                    .SetProperty(row => row.FailureCode, "list_item_tags_retry_age_exceeded"), cancellationToken) != 1)
                throw new InvalidOperationException("List tag projection generation changed before retry exhaustion.");
            await transaction.CommitAsync(cancellationToken);
            return ListItemTagProjectionOutcome.Attention;
        }
        var revision = await db.CollectionRevisions.Where(row => row.Scope == revisionScope)
            .Select(row => row.Revision).SingleAsync(cancellationToken);
        try
        {
            var outcome = await ProcessBatchAsync(db, state, batchSize, parse, revisionScope, revision, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return outcome;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new ListItemTagProjectionFailureException(listId, state.InvalidationVersion, state.ItemCursor,
                state.FailureCount, exception);
        }
    }

    public async Task<bool> RecordFailureAsync(int listId, long invalidationVersion, int itemCursor, int failureCount, int maximumAttempts,
        CancellationToken cancellationToken)
    {
        if (maximumAttempts is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        return await db.ListItemTagProjectionStates.Where(row => row.ListId == listId && row.WorkflowVersion == 1 &&
                row.InvalidationVersion == invalidationVersion && row.ItemCursor == itemCursor && row.FailureCount == failureCount &&
                row.Status == "pending" && row.NextAttemptAt <= DateTime.UtcNow)
            .ExecuteUpdateAsync(set => set
                .SetProperty(row => row.FailureCount, row => row.FailureCount + 1)
                .SetProperty(row => row.Status, row => row.FailureCount + 1 >= maximumAttempts ? "attention" : "pending")
                .SetProperty(row => row.FailureCode, "list_item_tags_processing_failed")
                .SetProperty(row => row.NextAttemptAt, row => DateTime.UtcNow.AddSeconds(
                    row.FailureCount == 0 ? 30 : row.FailureCount == 1 ? 60 : row.FailureCount == 2 ? 120 : 300))
                // Preserve the first failure time across retry deferrals.
                .SetProperty(row => row.LastProcessedAt, row => row.FailureCount == 0 ? DateTime.UtcNow : row.LastProcessedAt), cancellationToken) == 1;
    }

    private static async Task<bool> SameScopeAsync(KanbanDbContext db, int listId, int workspaceId,
        int[] profiles, CancellationToken token)
    {
        if (!await db.Lists.AnyAsync(list => list.Id == listId && list.WorkspaceId == workspaceId, token)) return false;
        var current = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, token);
        return profiles.SequenceEqual(current);
    }

    private static async Task<bool> LockStateAsync(KanbanDbContext db, int listId, string scope, CancellationToken token) =>
        await db.CollectionRevisions.Where(row => row.Scope == scope)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Revision, row => row.Revision), token) == 1 &&
        await db.ListItemTagProjectionStates.Where(row => row.ListId == listId && row.WorkflowVersion == 1)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, row => row.Status), token) == 1;

    private static async Task<ListItemTagProjectionOutcome> ProcessBatchAsync(KanbanDbContext db,
        ListItemTagProjectionStateEntity state, int batchSize, Func<string, IReadOnlyList<ListItemTagMembership>> parse,
        string revisionScope, long revision, DateTime now, CancellationToken token)
    {
        var sources = await db.ListItems.AsNoTracking().Where(item => item.ListId == state.ListId && item.Id > state.ItemCursor)
            .OrderBy(item => item.Id).Take(batchSize).Select(item => new Source(item.Id, item.Tags.Substring(0, 2001)))
            .ToArrayAsync(token);
        if (sources.Any(item => item.Tags.Length > 2000))
        {
            if (await CurrentState(db, state).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "attention")
                    .SetProperty(row => row.FailureCode, "list_item_tags_source_exceeds_bound")
                    .SetProperty(row => row.LastProcessedAt, now), token) != 1)
                throw new InvalidOperationException("List tag projection generation changed before source rejection.");
            return ListItemTagProjectionOutcome.Attention;
        }
        var prepared = Prepare(state.ListId, sources, parse);
        foreach (var source in prepared)
        {
            await db.ListItemTagMemberships.Where(row => row.ItemId == source.Id).ExecuteDeleteAsync(token);
            db.ListItemTagMemberships.AddRange(source.Rows);
        }
        await db.SaveChangesAsync(token);
        if (!await db.CollectionRevisions.AnyAsync(row => row.Scope == revisionScope && row.Revision == revision, token))
            throw new InvalidOperationException("List tag projection source changed before completion.");
        var complete = prepared.Count == sources.Length && sources.Length < batchSize;
        var cursor = prepared.Count == 0 ? state.ItemCursor : prepared[^1].Id;
        if (await CurrentState(db, state).ExecuteUpdateAsync(set => set
                .SetProperty(row => row.ItemCursor, cursor)
                .SetProperty(row => row.Status, complete ? "ready" : "pending")
                .SetProperty(row => row.CompletedVersion, complete ? state.InvalidationVersion : state.CompletedVersion)
                .SetProperty(row => row.FailureCount, 0)
                .SetProperty(row => row.FailureCode, string.Empty)
                .SetProperty(row => row.NextAttemptAt, DateTime.UnixEpoch)
                .SetProperty(row => row.LastProcessedAt, now), token) != 1)
            throw new InvalidOperationException("List tag projection generation changed before completion.");
        return complete ? ListItemTagProjectionOutcome.Ready : ListItemTagProjectionOutcome.Pending;
    }

    private static List<Prepared> Prepare(int listId, Source[] sources,
        Func<string, IReadOnlyList<ListItemTagMembership>> parse)
    {
        var prepared = new List<Prepared>();
        var membershipCount = 0;
        foreach (var source in sources)
        {
            var tokens = parse(source.Tags);
            if (tokens.Count is < 1 or > 1000 || tokens.Any(token => token.Value.Length > 2000 ||
                    token.NormalizedValue.Length > 2000 || token.KeyHash.Length != 64 || token.SortPrefix.Length > 128))
                throw new InvalidOperationException("List tag parser exceeded its bounded contract.");
            if (prepared.Count > 0 && membershipCount + tokens.Count > 2000) break;
            membershipCount += tokens.Count;
            prepared.Add(new(source.Id, tokens.Select((value, ordinal) => new ListItemTagMembershipEntity
            {
                ItemId = source.Id, ListId = listId, Ordinal = ordinal, IsUntagged = value.IsUntagged,
                Value = value.Value, NormalizedValue = value.NormalizedValue, KeyHash = value.KeyHash, SortPrefix = value.SortPrefix
            }).ToArray()));
        }
        return prepared;
    }

    private static IQueryable<ListItemTagProjectionStateEntity> CurrentState(KanbanDbContext db,
        ListItemTagProjectionStateEntity state) => db.ListItemTagProjectionStates.Where(row => row.ListId == state.ListId &&
            row.WorkflowVersion == 1 && row.Status == "pending" && row.InvalidationVersion == state.InvalidationVersion);

    private static ListItemTagProjectionOutcome Outcome(string status) => status switch
    {
        "ready" => ListItemTagProjectionOutcome.Ready,
        "attention" => ListItemTagProjectionOutcome.Attention,
        _ => ListItemTagProjectionOutcome.Pending
    };

    private sealed record Source(int Id, string Tags);
    private sealed record Prepared(int Id, IReadOnlyList<ListItemTagMembershipEntity> Rows);
}

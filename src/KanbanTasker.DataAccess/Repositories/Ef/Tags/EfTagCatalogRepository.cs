using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTagCatalogRepository(IDbContextFactory<KanbanDbContext> factory) : ITagCatalogRepository
{
    public async Task<IReadOnlyList<int>> FindPendingAsync(int maximum, CancellationToken cancellationToken)
    {
        if (maximum is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(maximum));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        return await db.TagCatalogStates.AsNoTracking().Where(state => state.Status == "pending" && state.WorkflowVersion == 1
                && state.NextAttemptAt <= DateTime.UtcNow
                && db.WorkspaceMembers.Any(member => member.WorkspaceId == state.WorkspaceId))
            .OrderBy(state => state.LastProcessedAt).ThenBy(state => state.WorkspaceId)
            .Select(state => state.WorkspaceId).Take(maximum).ToArrayAsync(cancellationToken);
    }

    public async Task<bool> RecordFailureAsync(int workspaceId, long invalidationVersion, int maximumAttempts, CancellationToken cancellationToken)
    {
        if (maximumAttempts is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(maximumAttempts));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(5);
        // A failed old generation cannot mark a subsequently corrected source as poison.
        return await db.TagCatalogStates.Where(state => state.WorkspaceId == workspaceId && state.Status == "pending"
                && state.InvalidationVersion == invalidationVersion && state.NextAttemptAt <= DateTime.UtcNow)
            .ExecuteUpdateAsync(update => update
                .SetProperty(state => state.FailureCount, state => state.FailureCount + 1)
                .SetProperty(state => state.Status, state => state.FailureCount + 1 >= maximumAttempts ? "attention" : "pending")
                .SetProperty(state => state.FailureCode, "tag_catalog_processing_failed")
                .SetProperty(state => state.NextAttemptAt, state => DateTime.UtcNow.AddSeconds(
                    state.FailureCount == 0 ? 30 : state.FailureCount == 1 ? 60 : state.FailureCount == 2 ? 120 : state.FailureCount == 3 ? 240 : 300))
                .SetProperty(state => state.LastProcessedAt, state => DateTime.UtcNow), cancellationToken) == 1;
    }

    public async Task<TagCatalogBatchOutcome> AdvanceAsync(int workspaceId, int batchSize,
        Func<string, IReadOnlyList<TagCatalogName>> mapNames, CancellationToken cancellationToken)
    {
        if (batchSize is < 1 or > 200) throw new ArgumentOutOfRangeException(nameof(batchSize));
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        db.Database.SetCommandTimeout(10);
        var profiles = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (profiles.Length == 0) return TagCatalogBatchOutcome.Missing;
        await using var transaction = await ProfileMutationLock.BeginAsync(db, profiles, cancellationToken);
        var currentProfiles = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (!profiles.SequenceEqual(currentProfiles))
            return TagCatalogBatchOutcome.Pending;
        var scope = "workspace:" + workspaceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (await db.CollectionRevisions.Where(revision => revision.Scope == scope)
            .ExecuteUpdateAsync(update => update.SetProperty(revision => revision.Revision, revision => revision.Revision), cancellationToken) != 1)
            return TagCatalogBatchOutcome.Missing;
        if (await db.TagCatalogStates.Where(state => state.WorkspaceId == workspaceId && state.WorkflowVersion == 1)
            .ExecuteUpdateAsync(update => update.SetProperty(state => state.Status, state => state.Status), cancellationToken) != 1)
            return TagCatalogBatchOutcome.Missing;
        var state = await db.TagCatalogStates.SingleAsync(row => row.WorkspaceId == workspaceId, cancellationToken);
        if (state.Status != "pending") return Outcome(state);
        if (!await db.TagCatalogStates.AnyAsync(row => row.WorkspaceId == workspaceId && row.NextAttemptAt <= DateTime.UtcNow, cancellationToken))
            return TagCatalogBatchOutcome.Pending;
        try
        {
            await ProcessBatchAsync(db, state, batchSize, mapNames, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            await db.TagCatalogStates.Where(row => row.WorkspaceId == workspaceId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LastProcessedAt, row => DateTime.UtcNow), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new TagCatalogBatchFailureException(workspaceId, state.InvalidationVersion, exception);
        }
        return Outcome(state);
    }

    private static async Task ProcessBatchAsync(KanbanDbContext db, TagCatalogStateEntity state, int batchSize,
        Func<string, IReadOnlyList<TagCatalogName>> mapNames, CancellationToken cancellationToken)
    {
        var tasks = !state.TasksComplete;
        var rows = tasks
            ? await db.Tasks.AsNoTracking().Where(row => row.Board!.WorkspaceId == state.WorkspaceId && row.Id > state.TaskCursor)
                .OrderBy(row => row.Id).Take(batchSize).Select(row => new Source(row.Id,
                    row.Tags.Substring(0, 2001))).ToListAsync(cancellationToken)
            : await db.ListItems.AsNoTracking().Where(row => row.List!.WorkspaceId == state.WorkspaceId && row.Id > state.ItemCursor)
                .OrderBy(row => row.Id).Take(batchSize).Select(row => new Source(row.Id,
                    row.Tags.Substring(0, 2001))).ToListAsync(cancellationToken);
        var prepared = PrepareBatch(rows, mapNames);
        var invalid = prepared.Sources.Any(row => row.Tags.Length > 2000) ? "tag_catalog_source_exceeds_bound"
            : !db.Database.IsSqlite() && prepared.Names.Any(name => name.Name.Length > 120 || name.NormalizedName.Length > 120)
                ? "tag_catalog_name_exceeds_storage" : null;
        if (invalid is not null)
        {
            state.Status = "attention";
            state.FailureCode = invalid;
            return;
        }
        await UpsertAsync(db, state.WorkspaceId, prepared.Names, cancellationToken);
        AdvanceCursor(state, tasks, prepared.Sources, prepared.Sources.Count == rows.Count && rows.Count < batchSize);
        state.FailureCount = 0;
        state.FailureCode = string.Empty;
        state.NextAttemptAt = DateTime.UnixEpoch;
    }

    private static PreparedBatch PrepareBatch(IReadOnlyList<Source> rows, Func<string, IReadOnlyList<TagCatalogName>> mapNames)
    {
        var names = new List<TagCatalogName>();
        var consumed = 0;
        foreach (var row in rows)
        {
            var mapped = mapNames(row.Tags);
            if (consumed > 0 && names.Count + mapped.Count > 2000) break;
            names.AddRange(mapped);
            consumed++;
        }
        return new(rows.Take(consumed).ToArray(), names.DistinctBy(name => name.NormalizedName, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static void AdvanceCursor(TagCatalogStateEntity state, bool tasks, IReadOnlyList<Source> batch, bool complete)
    {
        if (tasks)
        {
            if (batch.Count > 0) state.TaskCursor = batch[^1].Id;
            state.TasksComplete = complete;
        }
        else
        {
            if (batch.Count > 0) state.ItemCursor = batch[^1].Id;
            state.ItemsComplete = complete;
        }
        if (state.TasksComplete && state.ItemsComplete) state.Status = "ready";
    }

    private static TagCatalogBatchOutcome Outcome(TagCatalogStateEntity state) => state.Status switch
    {
        "ready" => TagCatalogBatchOutcome.Ready,
        "attention" => TagCatalogBatchOutcome.Attention,
        _ => TagCatalogBatchOutcome.Pending
    };

    private static async Task UpsertAsync(KanbanDbContext db, int workspaceId, IReadOnlyList<TagCatalogName> names,
        CancellationToken cancellationToken)
    {
        foreach (var batch in names.Chunk(200))
        {
            var keys = batch.Select(name => name.NormalizedName).ToArray();
            var existing = (await db.Tags.AsNoTracking().Where(tag => tag.WorkspaceId == workspaceId && keys.Contains(tag.NormalizedName))
                .Select(tag => tag.NormalizedName).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var name in batch.Where(name => existing.Add(name.NormalizedName)))
                db.Tags.Add(new() { WorkspaceId = workspaceId, Name = name.Name, NormalizedName = name.NormalizedName,
                    ColorHex = name.ColorHex, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow });
        }
    }

    private sealed record Source(int Id, string Tags);
    private sealed record PreparedBatch(IReadOnlyList<Source> Sources, IReadOnlyList<TagCatalogName> Names);
}

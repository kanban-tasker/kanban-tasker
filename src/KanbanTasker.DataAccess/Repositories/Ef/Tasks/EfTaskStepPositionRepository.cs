using System.Globalization;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed class EfTaskStepPositionRepository(IDbContextFactory<KanbanDbContext> factory) : ITaskStepPositionRepository
{
    public async Task<TaskStepPositionResultDto> MoveAsync(int accountId, int workspaceId, int taskId, int stepId,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var members = await ReadAuthorizedMembersAsync(db, accountId, workspaceId, cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, members, cancellationToken);
        await RequireCurrentWorkspaceAsync(db, members, accountId, workspaceId, taskId, cancellationToken);
        var scope = $"workspace:{workspaceId}";
        var revision = await ReadRevisionAsync(db, scope, cancellationToken);
        if (revision != request.CollectionVersion) throw Changed();
        var step = await db.Steps.SingleOrDefaultAsync(row => row.Id == stepId && row.TaskId == taskId, cancellationToken)
            ?? throw Missing();
        var others = db.Steps.Where(row => row.TaskId == taskId && row.Id != stepId);
        if (request.Direction.HasValue)
        {
            var resolved = await ResolveDirectionAsync(others, step, request.Direction.Value, cancellationToken);
            if (resolved is null)
            {
                await transaction.CommitAsync(cancellationToken);
                return new(step.ToDto(), revision);
            }
            request = resolved;
        }
        step = await ApplyPositionAsync(db, others, step, taskId, stepId, request, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        var nextRevision = await ReadRevisionAsync(db, scope, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(step.ToDto(), nextRevision);
    }

    private static async Task<int[]> ReadAuthorizedMembersAsync(KanbanDbContext db, int accountId, int workspaceId,
        CancellationToken cancellationToken)
    {
        var members = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (!members.Contains(accountId)) throw Missing();
        return members;
    }

    private static async Task RequireCurrentWorkspaceAsync(KanbanDbContext db, int[] members, int accountId,
        int workspaceId, int taskId, CancellationToken cancellationToken)
    {
        await ProfileMutationLock.RequireActiveActorAsync(db, accountId, cancellationToken);
        var currentMembers = await ProfileMutationLock.GetWorkspaceProfileIdsAsync(db, workspaceId, cancellationToken);
        if (!members.SequenceEqual(currentMembers)) throw Changed();
        if (!await db.Tasks.AnyAsync(task => task.Id == taskId && task.Board!.WorkspaceId == workspaceId &&
                task.Board.Workspace!.ArchivedAt == null && task.Board.Workspace.DeletionToken == null, cancellationToken))
            throw Missing();
    }

    private static async Task<TaskStepEntity> ApplyPositionAsync(KanbanDbContext db, IQueryable<TaskStepEntity> others,
        TaskStepEntity step, int taskId, int stepId, TaskStepPositionRequestDto request, CancellationToken cancellationToken)
    {
        var neighbors = await ReadNeighborsAsync(others, request, cancellationToken);
        if (NeedsNormalization(neighbors) ||
            (NeedsShift(neighbors) && await others.AnyAsync(row => row.Position == int.MaxValue, cancellationToken)))
        {
            await NormalizeAsync(db, taskId, cancellationToken);
            db.ChangeTracker.Clear();
            step = await db.Steps.SingleAsync(row => row.Id == stepId && row.TaskId == taskId, cancellationToken);
            neighbors = await ReadNeighborsAsync(others, request, cancellationToken);
        }
        step.Position = await AllocatePositionAsync(others, neighbors, cancellationToken);
        return step;
    }

    private static async Task<TaskStepPositionRequestDto?> ResolveDirectionAsync(
        IQueryable<TaskStepEntity> others, TaskStepEntity step, int direction, CancellationToken cancellationToken)
    {
        var target = direction < 0
            ? await others.Where(row => row.Position < step.Position || (row.Position == step.Position && row.Id < step.Id))
                .OrderByDescending(row => row.Position).ThenByDescending(row => row.Id).AsNoTracking().FirstOrDefaultAsync(cancellationToken)
            : await others.Where(row => row.Position > step.Position || (row.Position == step.Position && row.Id > step.Id))
                .OrderBy(row => row.Position).ThenBy(row => row.Id).AsNoTracking().FirstOrDefaultAsync(cancellationToken);
        if (target is null) return null;
        if (direction < 0)
        {
            var predecessor = await others.Where(row => row.Position < target.Position || (row.Position == target.Position && row.Id < target.Id))
                .OrderByDescending(row => row.Position).ThenByDescending(row => row.Id)
                .Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
            return new() { BeforeStepId = target.Id, AfterStepId = predecessor };
        }
        var successor = await others.Where(row => row.Position > target.Position || (row.Position == target.Position && row.Id > target.Id))
            .OrderBy(row => row.Position).ThenBy(row => row.Id)
            .Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
        return new() { BeforeStepId = successor, AfterStepId = target.Id };
    }

    private static async Task<Neighbors> ReadNeighborsAsync(IQueryable<TaskStepEntity> others,
        TaskStepPositionRequestDto request, CancellationToken cancellationToken)
    {
        var before = request.BeforeStepId.HasValue
            ? await others.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.BeforeStepId, cancellationToken) ?? throw Changed()
            : null;
        var after = request.AfterStepId.HasValue
            ? await others.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.AfterStepId, cancellationToken) ?? throw Changed()
            : null;
        var candidates = after is null ? others : others.Where(row => row.Position > after.Position ||
            (row.Position == after.Position && row.Id > after.Id));
        var successor = await candidates.OrderBy(row => row.Position).ThenBy(row => row.Id)
            .Select(row => (int?)row.Id).FirstOrDefaultAsync(cancellationToken);
        if (successor != before?.Id) throw Changed();
        return new(before, after);
    }

    private static bool NeedsNormalization(Neighbors neighbors) =>
        neighbors.After?.Position == int.MaxValue || neighbors.Before?.Position == int.MaxValue ||
        (neighbors.After is not null && neighbors.Before is not null && neighbors.Before.Position <= neighbors.After.Position);

    private static bool NeedsShift(Neighbors neighbors) => neighbors.Before is not null &&
        !(neighbors.After is null && neighbors.Before.Position > 0) &&
        !(neighbors.After is not null && (long)neighbors.Before.Position - neighbors.After.Position > 1);

    private static async Task<int> AllocatePositionAsync(IQueryable<TaskStepEntity> others, Neighbors neighbors,
        CancellationToken cancellationToken)
    {
        if (neighbors.Before is null) return (neighbors.After?.Position ?? -1) + 1;
        if (neighbors.After is null && neighbors.Before.Position > 0) return neighbors.Before.Position - 1;
        if (neighbors.After is not null && (long)neighbors.Before.Position - neighbors.After.Position > 1)
            return (int)(neighbors.After.Position + ((long)neighbors.Before.Position - neighbors.After.Position) / 2);
        var target = neighbors.Before.Position;
        await others.Where(row => row.Position >= target).ExecuteUpdateAsync(setters => setters
            .SetProperty(row => row.Position, row => row.Position + 1), cancellationToken);
        return target;
    }

    private static async Task NormalizeAsync(KanbanDbContext db, int taskId, CancellationToken cancellationToken)
    {
        if (await db.Steps.LongCountAsync(row => row.TaskId == taskId, cancellationToken) >= int.MaxValue)
            throw new CollectionPageException("paging_request_invalid", "The checklist ordering limit was reached.");
        // O(n) provider work, not a full application-side permutation. Row numbers
        // preserve the legacy Position,Id order and reserve space for one shift.
        FormattableString sql = db.Database.ProviderName switch
        {
            "Npgsql.EntityFrameworkCore.PostgreSQL" => $"""
                WITH ordered AS (SELECT "Id", (row_number() OVER (ORDER BY "Position", "Id") - 1)::integer AS position
                  FROM "TaskSteps" WHERE "TaskId" = {taskId})
                UPDATE "TaskSteps" AS step SET "Position" = ordered.position FROM ordered WHERE step."Id" = ordered."Id";
                """,
            "Microsoft.EntityFrameworkCore.SqlServer" => $"""
                WITH ordered AS (SELECT [Id], CAST(row_number() OVER (ORDER BY [Position], [Id]) - 1 AS int) AS position
                  FROM [TaskSteps] WHERE [TaskId] = {taskId})
                UPDATE step SET [Position] = ordered.position FROM [TaskSteps] AS step INNER JOIN ordered ON step.[Id] = ordered.[Id];
                """,
            "Microsoft.EntityFrameworkCore.Sqlite" => $"""
                WITH ordered AS MATERIALIZED (SELECT "Id", row_number() OVER (ORDER BY "Position", "Id") - 1 AS position
                  FROM "TaskSteps" WHERE "TaskId" = {taskId})
                UPDATE "TaskSteps" SET "Position" = (SELECT position FROM ordered WHERE ordered."Id" = "TaskSteps"."Id")
                  WHERE "Id" IN (SELECT "Id" FROM ordered);
                """,
            _ => throw new NotSupportedException("Checklist positioning requires a supported relational provider.")
        };
        await db.Database.ExecuteSqlInterpolatedAsync(sql, cancellationToken);
    }

    private static async Task<string> ReadRevisionAsync(KanbanDbContext db, string scope, CancellationToken cancellationToken) =>
        (await db.CollectionRevisions.Where(row => row.Scope == scope).Select(row => (long?)row.Revision)
            .SingleOrDefaultAsync(cancellationToken))?.ToString(CultureInfo.InvariantCulture) ?? throw Changed();

    private sealed record Neighbors(TaskStepEntity? Before, TaskStepEntity? After);
    private static CollectionPageException Missing() => new("paging_resource_not_found", "The checklist entry was not found.");
    private static CollectionPageException Changed() => new("paging_collection_changed", "The checklist order changed. Refresh and retry.");
}

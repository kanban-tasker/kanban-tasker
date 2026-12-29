using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Mapping;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.Application.Lists;

public sealed partial class WorkspaceListService
{
    public Task<TaskDto> ConvertItemToTaskAsync(int workspaceId, int listId, int itemId,
        ConvertListItemToTaskRequest request, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ConvertItemToTaskAsync(listId, itemId, request, cancellationToken));

    public async Task<TaskDto> ConvertItemToTaskAsync(int listId, int itemId,
        ConvertListItemToTaskRequest request, CancellationToken cancellationToken = default)
    {
        ValidateConversion(request);
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        var hash = ConversionHash(session.WorkspaceId, listId, itemId, request);
        var replay = await ReadConversionReplayAsync(db, session, request, hash, now, cancellationToken);
        if (replay is not null) return replay;

        var item = await db.ListItems.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == itemId &&
            candidate.ListId == listId && candidate.ArchivedAt == null &&
            db.Lists.Any(list => list.Id == candidate.ListId && list.WorkspaceId == session.WorkspaceId && list.ArchivedAt == null),
            cancellationToken) ?? throw new WorkspaceListException(WorkspaceListException.ConversionSourceNotFound,
                "The list item is no longer available.");
        var board = await db.Boards.SingleOrDefaultAsync(candidate => candidate.Id == request.BoardId &&
            candidate.WorkspaceId == session.WorkspaceId && candidate.ArchivedAt == null,
            cancellationToken) ?? throw DestinationNotFound();
        var column = await ResolveConversionColumnAsync(db, session.WorkspaceId, request, cancellationToken);
        await EnsureTaskCreationAllowedAsync(db, transaction.ProfileIds, cancellationToken);
        var task = CreateConvertedTask(item, request.BoardId, column.Name, now);
        task.Board = board;
        task.PositionKey = await ListItemConversionQueries.GetAppendPositionAsync(db, request.BoardId, column.Name, cancellationToken);
        db.Tasks.Add(task);
        await db.SaveChangesAsync(cancellationToken);
        if (request.OperationId is { } operationId)
        {
            db.ListItemConversionReceipts.Add(new()
            {
                UserProfileId = session.UserProfileId, OperationId = operationId, RequestHash = hash,
                WorkspaceId = session.WorkspaceId, ListId = listId, ItemId = itemId,
                BoardId = request.BoardId, ColumnId = column.Id!.Value, TaskId = task.Id,
                LiveTaskId = task.Id,
                CompletedAt = now, ExpiresAt = now.AddDays(30)
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        var converted = await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, task.ToDto(), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return converted;
    }

    public Task<ListItemConversionStatusDto> GetConversionStatusAsync(int workspaceId, int listId, int itemId,
        Guid operationId, CancellationToken cancellationToken = default) =>
        WithWorkspaceAsync(workspaceId, () => ReadConversionStatusAsync(listId, itemId, operationId, cancellationToken));

    private async Task<ListItemConversionStatusDto> ReadConversionStatusAsync(int listId, int itemId,
        Guid operationId, CancellationToken cancellationToken)
    {
        if (operationId == Guid.Empty) throw InvalidConversion();
        var session = await GetSessionAsync(cancellationToken);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        // The membership gate is repeated here; a lost HTTP response is not permission to bypass revocation.
        await using var transaction = await WorkspaceQuotaMutation.BeginAsync(db, session, cancellationToken);
        var receipt = await db.ListItemConversionReceipts.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserProfileId == session.UserProfileId && candidate.OperationId == operationId &&
            candidate.WorkspaceId == session.WorkspaceId && candidate.ListId == listId && candidate.ItemId == itemId,
            cancellationToken);
        if (receipt is null) return new(operationId, "notFound");
        var now = await DatabaseClock.GetUtcNowAsync(db, cancellationToken);
        if (receipt.ExpiresAt <= now) return new(operationId, "expired", null, Utc(receipt.CompletedAt), Utc(receipt.ExpiresAt));
        var exists = receipt.LiveTaskId == receipt.TaskId && await db.Tasks.AnyAsync(task => task.Id == receipt.LiveTaskId && task.BoardId == receipt.BoardId &&
            db.Boards.Any(board => board.Id == task.BoardId && board.WorkspaceId == session.WorkspaceId), cancellationToken);
        return new(operationId, exists ? "completed" : "resultUnavailable", exists ? receipt.TaskId : null,
            Utc(receipt.CompletedAt), Utc(receipt.ExpiresAt));
    }

    private static async Task<TaskDto?> ReadConversionReplayAsync(KanbanDbContext db, WorkspaceSession session,
        ConvertListItemToTaskRequest request, string hash, DateTime now, CancellationToken cancellationToken)
    {
        if (request.OperationId is not { } operationId) return null;
        var receipt = await db.ListItemConversionReceipts.AsNoTracking().SingleOrDefaultAsync(candidate =>
            candidate.UserProfileId == session.UserProfileId && candidate.OperationId == operationId, cancellationToken);
        if (receipt is null) return null;
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(receipt.RequestHash), Encoding.UTF8.GetBytes(hash)))
            throw new WorkspaceListException(WorkspaceListException.ConversionRequestConflict,
                "This operation identity belongs to a different conversion request.");
        if (receipt.ExpiresAt <= now)
            throw new WorkspaceListException(WorkspaceListException.ConversionReceiptExpired,
                "Conversion recovery has expired. Do not submit it again automatically.");
        if (receipt.LiveTaskId != receipt.TaskId) throw ConversionResultUnavailable();
        var task = await db.Tasks.AsNoTracking()
            .Include(candidate => candidate.Board)
            .Include(candidate => candidate.Steps).Include(candidate => candidate.ActivityEntries)
            .Include(candidate => candidate.NoteVersions).Include(candidate => candidate.Attachments)
            .Include(candidate => candidate.BlockingDependencies).Include(candidate => candidate.BlockedByDependencies)
            .AsSplitQuery()
            .SingleOrDefaultAsync(candidate => candidate.Id == receipt.LiveTaskId && candidate.BoardId == receipt.BoardId &&
                db.Boards.Any(board => board.Id == candidate.BoardId && board.WorkspaceId == session.WorkspaceId), cancellationToken);
        return task is null ? throw ConversionResultUnavailable()
            : await TagDisplayProjection.PopulateAsync(db, session.WorkspaceId, task.ToDto(), cancellationToken);
    }

    private sealed record ConversionColumn(string Name, int? Id);

    private static async Task<ConversionColumn> ResolveConversionColumnAsync(KanbanDbContext db, int workspaceId,
        ConvertListItemToTaskRequest request, CancellationToken cancellationToken)
    {
        if (request.UseDefaultColumnWhenEmpty)
            return await ResolveEmptyBoardConversionColumnAsync(db, workspaceId, request.BoardId, cancellationToken);
        if (request.ExpectedColumnId is not { } columnId)
            return new(await ResolveColumnAsync(db, workspaceId, request.BoardId, request.ColumnName, cancellationToken), null);
        return await db.Columns.AsNoTracking().Where(column => column.Id == columnId && column.BoardId == request.BoardId)
            .Select(column => new ConversionColumn(column.ColumnName, column.Id))
            .SingleOrDefaultAsync(cancellationToken) ?? throw DestinationNotFound();
    }

    private static async Task<ConversionColumn> ResolveEmptyBoardConversionColumnAsync(KanbanDbContext db, int workspaceId,
        int boardId, CancellationToken cancellationToken)
    {
        // The caller holds the same workspace mutation lock as column writes. A
        // concurrent configuration change must not silently select another column.
        if (await db.Columns.AnyAsync(column => column.BoardId == boardId, cancellationToken))
            throw DestinationNotFound();

        // With emptiness proven, the existing initializer creates only five defaults.
        await ResolveColumnAsync(db, workspaceId, boardId, null, cancellationToken);
        return await db.Columns.AsNoTracking().Where(column => column.BoardId == boardId)
            .OrderBy(column => column.Position).ThenBy(column => column.Id)
            .Select(column => new ConversionColumn(column.ColumnName, column.Id))
            .FirstAsync(cancellationToken);
    }

    private static TaskEntity CreateConvertedTask(TaskListItemEntity item, int boardId, string column, DateTimeOffset now) => new()
    {
        BoardId = boardId, Title = item.Title, Description = item.Notes, Category = column,
        ColorKey = "None", Tags = item.Tags, CreatedAt = now, UpdatedAt = now, DueAt = item.DueAt,
        RecurrenceKind = item.RecurrenceKind, RecurrenceInterval = item.RecurrenceInterval,
        RecurrenceBehavior = "RegenerateOnComplete"
    };

    private static void ValidateConversion(ConvertListItemToTaskRequest request)
    {
        if (request.BoardId <= 0 || request.ExpectedColumnId is <= 0 || request.OperationId == Guid.Empty)
            throw InvalidConversion();
        if (request.UseDefaultColumnWhenEmpty)
        {
            if (request.OperationId is null || request.ExpectedColumnId is not null || request.ColumnName is not null)
                throw InvalidConversion();
        }
        else if (request.OperationId is not null && request.ExpectedColumnId is null)
            throw InvalidConversion();
    }

    private static string ConversionHash(int workspaceId, int listId, int itemId, ConvertListItemToTaskRequest request)
    {
        var identity = request.UseDefaultColumnWhenEmpty
            ? FormattableString.Invariant($"list-conversion:empty:v1:{workspaceId}:{listId}:{itemId}:{request.BoardId}")
            : FormattableString.Invariant($"list-conversion:v1:{workspaceId}:{listId}:{itemId}:{request.BoardId}:{request.ExpectedColumnId}");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static WorkspaceListException InvalidConversion() => new(WorkspaceListException.ConversionRequestInvalid,
        "Recoverable conversion requires a valid board, a nonempty operation identity and either an exact column or an explicit empty-board default.");

    private static WorkspaceListException DestinationNotFound() => new(WorkspaceListException.ConversionDestinationNotFound,
        "The conversion destination is no longer available.");

    private static WorkspaceListException ConversionResultUnavailable() => new(WorkspaceListException.ConversionResultUnavailable,
        "The conversion completed, but its result is no longer available. Do not repeat it.");

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}

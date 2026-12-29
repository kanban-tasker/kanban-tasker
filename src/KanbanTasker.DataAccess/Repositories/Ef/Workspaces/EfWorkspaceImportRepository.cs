using System.Text.Json;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using Microsoft.EntityFrameworkCore;

namespace KanbanTasker.DataAccess.Repositories.Ef;

public sealed partial class EfWorkspaceImportRepository(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IWorkspaceImportBatchWriter batchWriter) : IWorkspaceImportRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<WorkspaceImportAttachmentDto>> GetCountedAttachmentRetriesAsync(int userProfileId,
        IReadOnlyList<string> uploadIds, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var result = new List<WorkspaceImportAttachmentDto>();
        // Bounded batches also stay below SQL Server's parameter limit. Never inspect another account's retry keys.
        foreach (var batch in uploadIds.Chunk(500))
            result.AddRange(await db.Attachments.AsNoTracking()
                .Where(row => row.UploadedByUserProfileId == userProfileId && row.DeletedAt == null
                    && (row.UploadStatus == "active" || row.UploadStatus == "pending") && batch.Contains(row.ClientUploadId))
                .Select(row => new WorkspaceImportAttachmentDto(row.ClientUploadId, row.FileName, row.ContentType, row.SizeBytes, row.Sha256))
                .ToListAsync(cancellationToken));
        return result;
    }

    public async Task<WorkspaceImportCapacityDto> GetCapacityAsync(int userProfileId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        return new(
            await PlanUsageQueries.ActiveWorkspaces(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveBoards(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveTasks(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveLists(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveListItems(db, userProfileId).CountAsync(cancellationToken),
            await ReusableEmptyWorkspaces(db, userProfileId).CountAsync(cancellationToken));
    }

    public async Task<WorkspaceImportResponseDto> ImportAsync(int userProfileId, WorkspaceImportRequestDto request,
        WorkspaceImportKey? operation, Func<WorkspaceImportUsage, CancellationToken, Task> ensureAllowed,
        CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        if (operation is not null)
        {
            var prior = await ReadReceiptAsync(db, userProfileId, operation.OperationId, cancellationToken);
            if (prior is not null)
            {
                if (prior.RequestHash != operation.RequestHash)
                    throw new WorkspaceImportConflictException("workspace_import_payload_conflict", "This upload attempt has a different saved payload. Resume the original attempt.");
                await transaction.CommitAsync(cancellationToken);
                return prior.Result;
            }
        }
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var reusableWorkspace = request.Workspace.ArchivedAt == null
            ? await FindReusableEmptyWorkspaceAsync(db, userProfileId, cancellationToken) : null;
        await ensureAllowed(new WorkspaceImportUsage(
            await PlanUsageQueries.ActiveWorkspaces(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveBoards(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveTasks(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveLists(db, userProfileId).CountAsync(cancellationToken),
            await PlanUsageQueries.ActiveListItems(db, userProfileId).CountAsync(cancellationToken),
            reusableWorkspace is not null), cancellationToken);
        var name = NormalizeName(request.Workspace.Name);
        var importedBoards = request.Boards.Select(board => new { Board = board, Input = BoardInputPolicy.ValidateImport(board.Name, board.Notes) }).ToList();
        WorkspaceEntity workspace;
        if (reusableWorkspace is not null)
        {
            workspace = reusableWorkspace;
            workspace.Name = name;
            workspace.Description = NormalizeDescription(request.Workspace.Description);
            workspace.Slug = CreateSlug(name);
            workspace.CreatedAt = request.Workspace.CreatedAt == default ? workspace.CreatedAt : request.Workspace.CreatedAt;
            workspace.ArchivedAt = request.Workspace.ArchivedAt;
        }
        else
        {
            workspace = new WorkspaceEntity
            {
                Name = name,
                Description = NormalizeDescription(request.Workspace.Description),
                Slug = CreateSlug(name),
                CreatedAt = request.Workspace.CreatedAt == default ? DateTimeOffset.UtcNow : request.Workspace.CreatedAt,
                ArchivedAt = request.Workspace.ArchivedAt
            };
            db.Workspaces.Add(workspace);
        }

        await db.SaveChangesAsync(cancellationToken);
        var mappings = new WorkspaceImportMappingsDto
        {
            WorkspaceId = workspace.Id
        };

        if (reusableWorkspace is null)
        {
            db.WorkspaceMembers.Add(new WorkspaceMemberEntity
            {
                WorkspaceId = workspace.Id,
                UserProfileId = userProfileId,
                Role = "Owner"
            });
        }

        var tagsByLocalId = new Dictionary<int, TaskTagEntity>();
        foreach (var tag in request.Tags)
        {
            var entity = new TaskTagEntity
            {
                WorkspaceId = workspace.Id,
                Name = tag.Name,
                NormalizedName = string.IsNullOrWhiteSpace(tag.NormalizedName) ? NormalizeTag(tag.Name) : tag.NormalizedName,
                ColorHex = tag.ColorHex,
                CreatedAt = tag.CreatedAt == default ? DateTimeOffset.UtcNow : tag.CreatedAt,
                UpdatedAt = tag.UpdatedAt == default ? DateTimeOffset.UtcNow : tag.UpdatedAt
            };
            db.Tags.Add(entity);
            tagsByLocalId.Add(tag.Id, entity);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (localId, entity) in tagsByLocalId) mappings.Tags[localId] = entity.Id;

        var boardsByLocalId = new Dictionary<int, BoardEntity>();
        foreach (var importedBoard in importedBoards)
        {
            var board = importedBoard.Board;
            var entity = new BoardEntity
            {
                WorkspaceId = workspace.Id,
                Name = importedBoard.Input.Name,
                Notes = importedBoard.Input.Description,
                CreatedAt = board.CreatedAt == default ? DateTimeOffset.UtcNow : board.CreatedAt,
                ArchivedAt = board.ArchivedAt
            };
            db.Boards.Add(entity);
            boardsByLocalId.Add(board.Id, entity);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (localId, entity) in boardsByLocalId) mappings.Boards[localId] = entity.Id;

        var columnsByLocalId = new Dictionary<int, ColumnEntity>();
        foreach (var column in request.Columns.Where(column => mappings.Boards.ContainsKey(column.BoardId)))
        {
            var entity = new ColumnEntity
            {
                BoardId = mappings.Boards[column.BoardId],
                ColumnName = column.ColumnName,
                Position = column.Position,
                MaxTaskLimit = column.MaxTaskLimit,
                Width = column.Width,
                ColorHex = column.ColorHex,
                IsArchive = column.IsArchive,
                IsCompleted = column.IsCompleted,
                IsFuture = column.IsFuture
            };
            db.Columns.Add(entity);
            columnsByLocalId.Add(column.Id, entity);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (localId, entity) in columnsByLocalId) mappings.Columns[localId] = entity.Id;

        if (db.Database.IsNpgsql())
        {
            await ImportPostgresTaskRowsAsync(db, request, mappings, cancellationToken);
        }
        else
        {
            var tasksByLocalId = new Dictionary<int, TaskEntity>();
            foreach (var task in request.Tasks.Where(task => mappings.Boards.ContainsKey(task.BoardId)))
            {
                var entity = new TaskEntity
                {
                    BoardId = mappings.Boards[task.BoardId],
                    CreatedAt = ToStorageUtc(task.CreatedAt),
                    UpdatedAt = ToStorageUtc(task.UpdatedAt),
                    StartAt = ToStorageUtc(task.StartAt),
                    DueAt = ToStorageUtc(task.DueAt),
                    EndAt = ToStorageUtc(task.EndAt),
                    FinishedAt = ToStorageUtc(task.FinishedAt),
                    ArchivedAt = ToStorageUtc(task.ArchivedAt),
                    ReminderOffsetMinutes = task.ReminderOffsetMinutes,
                    Title = task.Title,
                    Description = task.Description,
                    Category = task.Category,
                    PositionKey = task.PositionKey,
                    ColorKey = task.ColorKey,
                    Tags = task.Tags,
                    IsArchived = task.IsArchived,
                    IsTitleCollapsed = task.IsTitleCollapsed,
                    RecurrenceKind = task.RecurrenceKind,
                    RecurrenceBehavior = task.RecurrenceBehavior,
                    RecurrenceInterval = task.RecurrenceInterval,
                    RecurrenceTargetColumn = task.RecurrenceTargetColumn
                };
                db.Tasks.Add(entity);
                tasksByLocalId.Add(task.Id, entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (localId, entity) in tasksByLocalId) mappings.Tasks[localId] = entity.Id;

            foreach (var task in request.Tasks.Where(task => task.RecurrenceSourceTaskId is { } sourceId
                                                             && mappings.Tasks.ContainsKey(task.Id)
                                                             && mappings.Tasks.ContainsKey(sourceId)))
            {
                var entity = tasksByLocalId[task.Id];
                entity.RecurrenceSourceTaskId = mappings.Tasks[task.RecurrenceSourceTaskId!.Value];
            }

            var stepsByLocalId = new Dictionary<int, TaskStepEntity>();
            foreach (var step in request.Steps.Where(step => mappings.Tasks.ContainsKey(step.TaskId)))
            {
                var entity = new TaskStepEntity
                {
                    TaskId = mappings.Tasks[step.TaskId],
                    Title = step.Title,
                    IsComplete = step.IsComplete,
                    Position = step.Position,
                    CompletedAt = ToStorageUtc(step.CompletedAt)
                };
                db.Steps.Add(entity);
                stepsByLocalId.Add(step.Id, entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (localId, entity) in stepsByLocalId) mappings.Steps[localId] = entity.Id;

            var activityEntriesByLocalId = new Dictionary<int, TaskActivityEntryEntity>();
            foreach (var activity in request.ActivityEntries.Where(activity => mappings.Tasks.ContainsKey(activity.TaskId) && activity.DeletedAt == null))
            {
                var entity = new TaskActivityEntryEntity
                {
                    TaskId = mappings.Tasks[activity.TaskId],
                    Body = activity.Body,
                    AuthorUserProfileId = null,
                    AuthorDisplayName = string.IsNullOrWhiteSpace(activity.AuthorDisplayName) ? "You" : activity.AuthorDisplayName,
                    CreatedAt = activity.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(activity.CreatedAt),
                    UpdatedAt = ToStorageUtc(activity.UpdatedAt),
                    DeletedAt = null
                };
                db.TaskActivityEntries.Add(entity);
                activityEntriesByLocalId.Add(activity.Id, entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (localId, entity) in activityEntriesByLocalId) mappings.ActivityEntries[localId] = entity.Id;

            var noteVersionsByLocalId = new Dictionary<int, TaskNoteVersionEntity>();
            foreach (var note in request.NoteVersions.Where(note => mappings.Tasks.ContainsKey(note.TaskId)))
            {
                var entity = new TaskNoteVersionEntity
                {
                    TaskId = mappings.Tasks[note.TaskId],
                    Content = note.Content,
                    DocumentPath = note.DocumentPath,
                    Version = note.Version,
                    CreatedAt = note.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(note.CreatedAt)
                };
                db.NoteVersions.Add(entity);
                noteVersionsByLocalId.Add(note.Id, entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (localId, entity) in noteVersionsByLocalId) mappings.NoteVersions[localId] = entity.Id;
        }

        var dependenciesByLocalId = new Dictionary<int, TaskDependencyEntity>();
        foreach (var dependency in request.Dependencies.Where(dependency =>
                     mappings.Tasks.ContainsKey(dependency.BlockingTaskId)
                     && mappings.Tasks.ContainsKey(dependency.BlockedTaskId)))
        {
            var entity = new TaskDependencyEntity
            {
                BlockingTaskId = mappings.Tasks[dependency.BlockingTaskId],
                BlockedTaskId = mappings.Tasks[dependency.BlockedTaskId],
                CreatedAt = dependency.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(dependency.CreatedAt)
            };
            db.Dependencies.Add(entity);
            dependenciesByLocalId.Add(dependency.Id, entity);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (localId, entity) in dependenciesByLocalId) mappings.Dependencies[localId] = entity.Id;

        var listsByLocalId = new Dictionary<int, TaskListEntity>();
        foreach (var list in request.Lists)
        {
            var entity = new TaskListEntity
            {
                WorkspaceId = workspace.Id,
                Name = list.Name,
                NormalizedName = NormalizeName(list.Name).ToUpperInvariant(),
                Notes = list.Notes,
                ColorHex = list.ColorHex,
                IconKey = list.IconKey,
                SortOrder = list.SortOrder,
                CreatedAt = list.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(list.CreatedAt),
                UpdatedAt = ToStorageUtc(list.UpdatedAt),
                ArchivedAt = ToStorageUtc(list.ArchivedAt)
            };
            db.Lists.Add(entity);
            listsByLocalId.Add(list.Id, entity);
        }
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (localId, entity) in listsByLocalId) mappings.Lists[localId] = entity.Id;

        if (db.Database.IsNpgsql())
        {
            await ImportPostgresListItemsAsync(db, request, mappings, cancellationToken);
        }
        else
        {
            var listItemsByLocalId = new Dictionary<int, TaskListItemEntity>();
            foreach (var item in request.ListItems.Where(item => mappings.Lists.ContainsKey(item.ListId)))
            {
                var entity = new TaskListItemEntity
                {
                    ListId = mappings.Lists[item.ListId],
                    Title = item.Title,
                    Notes = item.Notes,
                    Tags = item.Tags,
                    IsCompleted = item.IsCompleted,
                    SortOrder = item.SortOrder,
                    DueAt = ToStorageUtc(item.DueAt),
                    CompletedAt = ToStorageUtc(item.CompletedAt),
                    CreatedAt = item.CreatedAt == default ? DateTimeOffset.UtcNow : ToStorageUtc(item.CreatedAt),
                    UpdatedAt = ToStorageUtc(item.UpdatedAt),
                    ArchivedAt = ToStorageUtc(item.ArchivedAt),
                    RecurrenceKind = item.RecurrenceKind,
                    RecurrenceInterval = item.RecurrenceInterval
                };
                db.ListItems.Add(entity);
                listItemsByLocalId.Add(item.Id, entity);
            }
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (localId, entity) in listItemsByLocalId) mappings.ListItems[localId] = entity.Id;

            foreach (var item in request.ListItems.Where(item => item.RecurrenceSourceItemId is { } sourceId
                                                             && mappings.ListItems.ContainsKey(item.Id)
                                                             && mappings.ListItems.ContainsKey(sourceId)))
            {
                var entity = listItemsByLocalId[item.Id];
                entity.RecurrenceSourceItemId = mappings.ListItems[item.RecurrenceSourceItemId!.Value];
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        var result = new WorkspaceImportResponseDto
        {
            Workspace = new WorkspaceDto
            {
                Id = workspace.Id,
                Name = workspace.Name,
                Description = workspace.Description,
                Slug = workspace.Slug,
                Role = "Owner",
                CreatedAt = workspace.CreatedAt,
                ArchivedAt = workspace.ArchivedAt,
                BoardCount = mappings.Boards.Count,
                ListCount = mappings.Lists.Count
            },
            Counts = new WorkspaceImportCountsDto
            {
                Boards = mappings.Boards.Count,
                Columns = mappings.Columns.Count,
                Tasks = mappings.Tasks.Count,
                Steps = mappings.Steps.Count,
                ActivityEntries = mappings.ActivityEntries.Count,
                NoteVersions = mappings.NoteVersions.Count,
                Dependencies = mappings.Dependencies.Count,
                Tags = mappings.Tags.Count,
                Lists = mappings.Lists.Count,
                ListItems = mappings.ListItems.Count,
                AttachmentsSkipped = request.AttachmentCount
            },
            Mappings = mappings
        };
        if (operation is not null)
        {
            db.WorkspaceImportReceipts.Add(new WorkspaceImportReceiptEntity
            {
                UserProfileId = userProfileId, OperationId = operation.OperationId, RequestHash = operation.RequestHash,
                WorkspaceId = workspace.Id, ResultJson = JsonSerializer.Serialize(result, JsonOptions), CompletedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<WorkspaceImportOperationResponseDto?> FindOperationAsync(int userProfileId, Guid operationId, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ReadReceiptAsync(db, userProfileId, operationId, cancellationToken);
    }

    private static async Task<WorkspaceImportOperationResponseDto?> ReadReceiptAsync(
        KanbanDbContext db, int userProfileId, Guid operationId, CancellationToken cancellationToken)
    {
        var receipt = await db.WorkspaceImportReceipts.AsNoTracking()
            .SingleOrDefaultAsync(row => row.UserProfileId == userProfileId && row.OperationId == operationId, cancellationToken);
        if (receipt is null) return null;
        var accessible = await db.Workspaces.AnyAsync(workspace => workspace.Id == receipt.WorkspaceId && workspace.ArchivedAt == null &&
            db.WorkspaceMembers.Any(member => member.WorkspaceId == workspace.Id && member.UserProfileId == userProfileId), cancellationToken);
        if (!accessible)
            throw new WorkspaceImportConflictException("workspace_import_target_unavailable", "Previously uploaded data is no longer available. No replacement was created.");
        var result = ReadStoredResult(receipt);
        await VerifyTargetsAsync(db, receipt.WorkspaceId, result, cancellationToken);
        return new WorkspaceImportOperationResponseDto(operationId, receipt.RequestHash, result);
    }

    private static WorkspaceImportResponseDto ReadStoredResult(WorkspaceImportReceiptEntity receipt)
    {
        WorkspaceImportResponseDto? result;
        try { result = JsonSerializer.Deserialize<WorkspaceImportResponseDto>(receipt.ResultJson, JsonOptions); }
        catch (JsonException) { throw InvalidReceipt(); }
        if (result?.Workspace?.Id != receipt.WorkspaceId || result?.Mappings?.WorkspaceId != receipt.WorkspaceId || result?.Counts is null)
            throw InvalidReceipt();
        return result;
    }

    private static async Task VerifyTargetsAsync(KanbanDbContext db, int workspaceId, WorkspaceImportResponseDto result, CancellationToken cancellationToken)
    {
        var maps = result.Mappings;
        var counts = result.Counts;
        var boards = Targets(maps.Boards, counts.Boards);
        var tasks = Targets(maps.Tasks, counts.Tasks);
        var lists = Targets(maps.Lists, counts.Lists);
        await RequireTargetsAsync(db.Boards.Where(item => item.WorkspaceId == workspaceId).Select(item => item.Id), boards, cancellationToken);
        await RequireTargetsAsync(db.Tasks.Where(item => item.Board != null && item.Board.WorkspaceId == workspaceId).Select(item => item.Id), tasks, cancellationToken);
        await RequireTargetsAsync(db.Lists.Where(item => item.WorkspaceId == workspaceId).Select(item => item.Id), lists, cancellationToken);
        var taskTargets = tasks.ToHashSet();
        await RequireRelatedTargetsAsync(db.Columns.Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.BoardId }), Targets(maps.Columns, counts.Columns), boards.ToHashSet(), cancellationToken);
        await RequireRelatedTargetsAsync(db.Steps.Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.TaskId }), Targets(maps.Steps, counts.Steps), taskTargets, cancellationToken);
        await RequireRelatedTargetsAsync(db.TaskActivityEntries.Where(item => item.DeletedAt == null).Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.TaskId }), Targets(maps.ActivityEntries, counts.ActivityEntries), taskTargets, cancellationToken);
        await RequireRelatedTargetsAsync(db.NoteVersions.Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.TaskId }), Targets(maps.NoteVersions, counts.NoteVersions), taskTargets, cancellationToken);
        await RequireRelatedTargetsAsync(db.Dependencies.Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.BlockingTaskId, OtherParentId = item.BlockedTaskId }), Targets(maps.Dependencies, counts.Dependencies), taskTargets, cancellationToken);
        await RequireTargetsAsync(db.Tags.Where(item => item.WorkspaceId == workspaceId).Select(item => item.Id), Targets(maps.Tags, counts.Tags), cancellationToken);
        await RequireRelatedTargetsAsync(db.ListItems.Select(item => new RelatedImportTarget { Id = item.Id, ParentId = item.ListId }), Targets(maps.ListItems, counts.ListItems), lists.ToHashSet(), cancellationToken);
    }

    private static int[] Targets(Dictionary<int, int>? mapping, int count)
    {
        if (mapping is null || mapping.Count != count || mapping.Any(item => item.Key <= 0 || item.Value <= 0) || mapping.Values.Distinct().Count() != mapping.Count)
            throw InvalidReceipt();
        return mapping.Values.ToArray();
    }

    private static async Task RequireTargetsAsync(IQueryable<int> query, int[] expected, CancellationToken cancellationToken)
    {
        foreach (var batch in expected.Chunk(500))
            if (await query.CountAsync(id => batch.Contains(id), cancellationToken) != batch.Length)
                throw MissingTargets();
    }

    private sealed class RelatedImportTarget
    {
        public int Id { get; init; }
        public int ParentId { get; init; }
        public int? OtherParentId { get; init; }
    }

    private static async Task RequireRelatedTargetsAsync(IQueryable<RelatedImportTarget> query, int[] expected,
        IReadOnlySet<int> parents, CancellationToken cancellationToken)
    {
        // Bound SQL parameters independently of archived graph size. Parent IDs are checked in
        // memory against the receipt after their workspace ownership was verified above.
        foreach (var batch in expected.Chunk(500))
        {
            var rows = await query.Where(item => batch.Contains(item.Id)).ToListAsync(cancellationToken);
            if (rows.Count != batch.Length || rows.Any(item => !parents.Contains(item.ParentId)
                || item.OtherParentId is { } other && !parents.Contains(other)))
                throw MissingTargets();
        }
    }

    private static WorkspaceImportConflictException MissingTargets() =>
        new("workspace_import_target_unavailable", "Previously uploaded records were removed or moved. Recovery requires review; no replacement was created.");

    private static WorkspaceImportConflictException InvalidReceipt() =>
        new("workspace_import_receipt_invalid", "The saved upload receipt could not be verified. Preserve the local archive and request recovery.");

    private static Task<WorkspaceEntity?> FindReusableEmptyWorkspaceAsync(
        KanbanDbContext db,
        int userProfileId,
        CancellationToken cancellationToken) =>
        ReusableEmptyWorkspaces(db, userProfileId).OrderBy(workspace => workspace.Id).FirstOrDefaultAsync(cancellationToken);

    private static IQueryable<WorkspaceEntity> ReusableEmptyWorkspaces(KanbanDbContext db, int userProfileId) =>
        db.Workspaces
            .Where(workspace =>
                workspace.ArchivedAt == null &&
                db.WorkspaceMembers.Any(member =>
                    member.UserProfileId == userProfileId &&
                    member.WorkspaceId == workspace.Id && member.Role == "Owner") &&
                !db.WorkspaceMembers.Any(member => member.WorkspaceId == workspace.Id && member.UserProfileId != userProfileId) &&
                !db.Boards.Any(board => board.WorkspaceId == workspace.Id) &&
                !db.Lists.Any(list => list.WorkspaceId == workspace.Id) &&
                !db.Tags.Any(tag => tag.WorkspaceId == workspace.Id) &&
                !db.WorkspaceImportReceipts.Any(receipt => receipt.WorkspaceId == workspace.Id));


    public async Task<int> ResolveProfileAsync(WorkspaceImportIdentity currentUser, CancellationToken cancellationToken)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        if (currentUser.UserProfileId is { } userProfileId)
        {
            var existingUser = await db.UserProfiles.SingleOrDefaultAsync(
                user => user.Id == userProfileId,
                cancellationToken);
            if (existingUser is null)
            {
                throw new UnauthorizedAccessException("The authenticated Kanban user profile no longer exists.");
            }

            existingUser.DisplayName = currentUser.DisplayName;
            existingUser.Email = currentUser.Email;
            existingUser.LastSeenAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return existingUser.Id;
        }

        var user = await db.UserProfiles.SingleOrDefaultAsync(
            item => item.Provider == currentUser.Provider && item.SubjectId == currentUser.SubjectId,
            cancellationToken);
        if (user is not null)
        {
            user.DisplayName = currentUser.DisplayName;
            user.Email = currentUser.Email;
            user.LastSeenAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(cancellationToken);
            return user.Id;
        }

        user = new UserProfileEntity
        {
            Provider = currentUser.Provider,
            SubjectId = currentUser.SubjectId,
            DisplayName = currentUser.DisplayName,
            Email = currentUser.Email
        };
        db.UserProfiles.Add(user);
        await db.SaveChangesAsync(cancellationToken);
        return user.Id;
    }


    private static string NormalizeName(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 160 ? normalized[..160] : normalized;
    }

    private static string NormalizeDescription(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;
        return normalized.Length > 500 ? normalized[..500] : normalized;
    }

    private static string NormalizeTag(string? value) => (value ?? string.Empty).Trim().ToUpperInvariant();

    private static DateTimeOffset ToStorageUtc(DateTimeOffset value) => value.ToUniversalTime();

    private static DateTimeOffset? ToStorageUtc(DateTimeOffset? value) => value?.ToUniversalTime();

    private static string CreateSlug(string name)
    {
        var slug = new string(name.ToLowerInvariant().Select(character => char.IsLetterOrDigit(character) ? character : '-').ToArray());
        slug = string.Join('-', slug.Split('-', StringSplitOptions.RemoveEmptyEntries));
        return $"{(string.IsNullOrWhiteSpace(slug) ? "workspace" : slug)}-{Guid.NewGuid():N}";
    }
}

using KanbanTasker.DataAccess.Entities;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.DataAccess.Mapping;

public static class KanbanEntityMapper
{
    public static BoardDto ToDto(this BoardEntity entity, bool includeTasks = true) =>
        new()
        {
            Id = entity.Id,
            WorkspaceId = entity.WorkspaceId,
            Name = entity.Name,
            Notes = entity.Notes,
            CreatedAt = entity.CreatedAt,
            ArchivedAt = entity.ArchivedAt,
            Tasks = includeTasks
                ? entity.Tasks.Select(task => task.ToDto()).ToList()
                : []
        };

    public static BoardEntity ToEntity(this BoardDto dto) =>
        new()
        {
            Id = dto.Id,
            WorkspaceId = dto.WorkspaceId,
            Name = dto.Name,
            Notes = dto.Notes,
            CreatedAt = dto.CreatedAt,
            ArchivedAt = dto.ArchivedAt
        };

    public static void Apply(this BoardEntity entity, BoardDto dto)
    {
        entity.Name = dto.Name;
        entity.WorkspaceId = dto.WorkspaceId;
        entity.Notes = dto.Notes;
        entity.CreatedAt = dto.CreatedAt;
        entity.ArchivedAt = dto.ArchivedAt;
    }

    public static TaskListDto ToDto(this TaskListEntity entity, bool includeItems = true) =>
        new()
        {
            Id = entity.Id,
            WorkspaceId = entity.WorkspaceId,
            Name = entity.Name,
            Notes = entity.Notes,
            ColorHex = entity.ColorHex,
            IconKey = entity.IconKey,
            SortOrder = entity.SortOrder,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            ArchivedAt = entity.ArchivedAt,
            Items = includeItems
                ? entity.Items.OrderBy(item => item.SortOrder).Select(item => item.ToDto()).ToList()
                : []
        };

    public static TaskListEntity ToEntity(this TaskListDto dto) =>
        new()
        {
            Id = dto.Id,
            WorkspaceId = dto.WorkspaceId,
            Name = dto.Name,
            NormalizedName = NormalizeName(dto.Name),
            Notes = dto.Notes,
            ColorHex = dto.ColorHex,
            IconKey = dto.IconKey,
            SortOrder = dto.SortOrder,
            CreatedAt = dto.CreatedAt,
            UpdatedAt = dto.UpdatedAt,
            ArchivedAt = dto.ArchivedAt
        };

    public static void Apply(this TaskListEntity entity, TaskListDto dto)
    {
        entity.Name = dto.Name;
        entity.NormalizedName = NormalizeName(dto.Name);
        entity.Notes = dto.Notes;
        entity.ColorHex = dto.ColorHex;
        entity.IconKey = dto.IconKey;
        entity.SortOrder = dto.SortOrder;
        entity.UpdatedAt = dto.UpdatedAt;
        entity.ArchivedAt = dto.ArchivedAt;
    }

    public static TaskListItemDto ToDto(this TaskListItemEntity entity) =>
        new()
        {
            Id = entity.Id,
            ListId = entity.ListId,
            Title = entity.Title,
            Notes = entity.Notes,
            Tags = entity.Tags,
            IsCompleted = entity.IsCompleted,
            SortOrder = entity.SortOrder,
            DueAt = entity.DueAt,
            CompletedAt = entity.CompletedAt,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            ArchivedAt = entity.ArchivedAt,
            RecurrenceKind = entity.RecurrenceKind,
            RecurrenceInterval = entity.RecurrenceInterval,
            RecurrenceSourceItemId = entity.RecurrenceSourceItemId,
            List = entity.List?.ToDto(includeItems: false)
        };

    public static TaskListItemEntity ToEntity(this TaskListItemDto dto) =>
        new()
        {
            Id = dto.Id,
            ListId = dto.ListId,
            Title = dto.Title,
            Notes = dto.Notes,
            Tags = dto.Tags,
            IsCompleted = dto.IsCompleted,
            SortOrder = dto.SortOrder,
            DueAt = dto.DueAt,
            CompletedAt = dto.CompletedAt,
            CreatedAt = dto.CreatedAt,
            UpdatedAt = dto.UpdatedAt,
            ArchivedAt = dto.ArchivedAt,
            RecurrenceKind = dto.RecurrenceKind,
            RecurrenceInterval = dto.RecurrenceInterval,
            RecurrenceSourceItemId = dto.RecurrenceSourceItemId
        };

    public static void Apply(this TaskListItemEntity entity, TaskListItemDto dto)
    {
        entity.Title = dto.Title;
        entity.Notes = dto.Notes;
        entity.Tags = dto.Tags;
        entity.IsCompleted = dto.IsCompleted;
        entity.SortOrder = dto.SortOrder;
        entity.DueAt = dto.DueAt;
        entity.CompletedAt = dto.CompletedAt;
        entity.UpdatedAt = dto.UpdatedAt;
        entity.ArchivedAt = dto.ArchivedAt;
        entity.RecurrenceKind = dto.RecurrenceKind;
        entity.RecurrenceInterval = dto.RecurrenceInterval;
        entity.RecurrenceSourceItemId = dto.RecurrenceSourceItemId;
    }

    public static ColumnDto ToDto(this ColumnEntity entity) =>
        new()
        {
            Id = entity.Id,
            BoardId = entity.BoardId,
            ColumnName = entity.ColumnName,
            Position = entity.Position,
            MaxTaskLimit = entity.MaxTaskLimit,
            Width = entity.Width,
            ColorHex = entity.ColorHex,
            IsArchive = entity.IsArchive,
            IsCompleted = entity.IsCompleted,
            IsFuture = entity.IsFuture
        };

    public static ColumnEntity ToEntity(this ColumnDto dto) =>
        new()
        {
            Id = dto.Id,
            BoardId = dto.BoardId,
            ColumnName = dto.ColumnName,
            Position = dto.Position,
            MaxTaskLimit = dto.MaxTaskLimit,
            Width = dto.Width,
            ColorHex = dto.ColorHex,
            IsArchive = dto.IsArchive,
            IsCompleted = dto.IsCompleted,
            IsFuture = dto.IsFuture
        };

    public static void Apply(this ColumnEntity entity, ColumnDto dto)
    {
        entity.ColumnName = dto.ColumnName;
        entity.Position = dto.Position;
        entity.MaxTaskLimit = dto.MaxTaskLimit;
        entity.Width = dto.Width;
        entity.ColorHex = dto.ColorHex;
        entity.IsArchive = dto.IsArchive;
        entity.IsCompleted = dto.IsCompleted;
        entity.IsFuture = dto.IsFuture;
    }

    public static TaskDto ToDto(this TaskEntity entity) =>
        new()
        {
            Id = entity.Id,
            BoardId = entity.BoardId,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            StartAt = entity.StartAt,
            DueAt = entity.DueAt,
            EndAt = entity.EndAt,
            FinishedAt = entity.FinishedAt,
            ArchivedAt = entity.ArchivedAt,
            DateCreated = entity.CreatedAt?.ToString("O") ?? string.Empty,
            DueDate = entity.DueAt?.ToString("d") ?? string.Empty,
            StartDate = entity.StartAt?.ToString("d") ?? string.Empty,
            FinishDate = entity.EndAt?.ToString("d") ?? string.Empty,
            TimeDue = entity.DueAt?.ToString("HH:mm") ?? string.Empty,
            ReminderTime = ToReminderLabel(entity.ReminderOffsetMinutes),
            ReminderOffsetMinutes = entity.ReminderOffsetMinutes,
            Title = entity.Title,
            Description = entity.Description,
            Category = entity.Category,
            PositionKey = entity.PositionKey,
            ColorKey = entity.ColorKey,
            Tags = entity.Tags,
            IsArchived = entity.IsArchived,
            IsTitleCollapsed = entity.IsTitleCollapsed,
            RecurrenceKind = entity.RecurrenceKind,
            RecurrenceBehavior = entity.RecurrenceBehavior,
            RecurrenceInterval = entity.RecurrenceInterval,
            RecurrenceTargetColumn = entity.RecurrenceTargetColumn,
            RecurrenceSourceTaskId = entity.RecurrenceSourceTaskId,
            Board = entity.Board?.ToDto(includeTasks: false),
            Attachments = entity.Attachments.Select(attachment => attachment.ToDto()).ToList(),
            Steps = entity.Steps.Select(step => step.ToDto()).ToList(),
            NoteVersions = entity.NoteVersions.Select(version => version.ToDto()).ToList(),
            BlockingDependencies = entity.BlockingDependencies.Select(dependency => dependency.ToDto()).ToList(),
            BlockedByDependencies = entity.BlockedByDependencies.Select(dependency => dependency.ToDto()).ToList()
        };

    public static TaskEntity ToEntity(this TaskDto dto) =>
        new()
        {
            Id = dto.Id,
            BoardId = dto.BoardId,
            CreatedAt = dto.CreatedAt,
            UpdatedAt = dto.UpdatedAt,
            StartAt = dto.StartAt,
            DueAt = dto.DueAt,
            EndAt = dto.EndAt,
            FinishedAt = dto.FinishedAt,
            ArchivedAt = dto.ArchivedAt,
            ReminderOffsetMinutes = dto.ReminderOffsetMinutes,
            Title = dto.Title,
            Description = dto.Description,
            Category = dto.Category,
            PositionKey = dto.PositionKey,
            ColorKey = dto.ColorKey,
            Tags = dto.Tags,
            IsArchived = dto.IsArchived,
            IsTitleCollapsed = dto.IsTitleCollapsed,
            RecurrenceKind = dto.RecurrenceKind,
            RecurrenceBehavior = dto.RecurrenceBehavior,
            RecurrenceInterval = dto.RecurrenceInterval,
            RecurrenceTargetColumn = dto.RecurrenceTargetColumn,
            RecurrenceSourceTaskId = dto.RecurrenceSourceTaskId
        };

    public static void Apply(this TaskEntity entity, TaskDto dto)
    {
        entity.BoardId = dto.BoardId;
        entity.CreatedAt = dto.CreatedAt;
        entity.UpdatedAt = dto.UpdatedAt;
        entity.StartAt = dto.StartAt;
        entity.DueAt = dto.DueAt;
        entity.EndAt = dto.EndAt;
        entity.FinishedAt = dto.FinishedAt;
        entity.ArchivedAt = dto.ArchivedAt;
        entity.ReminderOffsetMinutes = dto.ReminderOffsetMinutes;
        entity.Title = dto.Title;
        entity.Description = dto.Description;
        entity.Category = dto.Category;
        entity.PositionKey = dto.PositionKey;
        entity.ColorKey = dto.ColorKey;
        entity.Tags = dto.Tags;
        entity.IsArchived = dto.IsArchived;
        entity.IsTitleCollapsed = dto.IsTitleCollapsed;
        entity.RecurrenceKind = dto.RecurrenceKind;
        entity.RecurrenceBehavior = dto.RecurrenceBehavior;
        entity.RecurrenceInterval = dto.RecurrenceInterval;
        entity.RecurrenceTargetColumn = dto.RecurrenceTargetColumn;
        entity.RecurrenceSourceTaskId = dto.RecurrenceSourceTaskId;
    }

    public static TaskAttachmentDto ToDto(this TaskAttachmentEntity entity) =>
        new()
        {
            Id = entity.Id,
            WorkspaceId = entity.WorkspaceId,
            TaskId = entity.TaskId,
            UploadedByUserProfileId = entity.UploadedByUserProfileId,
            FileName = entity.FileName,
            OriginalFileName = entity.OriginalFileName,
            ContentType = entity.ContentType,
            SizeBytes = entity.SizeBytes,
            IsCloudAttachment =
                string.Equals(entity.StorageProvider, "azure_blob", StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(entity.BlobName),
            Sha256 = entity.Sha256,
            StorageProvider = entity.StorageProvider,
            BlobContainer = entity.BlobContainer,
            BlobName = entity.BlobName,
            StoragePath = entity.StoragePath,
            UploadStatus = entity.UploadStatus,
            ClientUploadId = entity.ClientUploadId,
            CreatedAt = entity.CreatedAt,
            UploadExpiresAt = entity.UploadExpiresAt,
            CompletedAt = entity.CompletedAt,
            StorageETag = entity.StorageETag,
            UploadFailureReasonCode = entity.UploadFailureReasonCode,
            DeletedAt = entity.DeletedAt
        };

    public static TaskAttachmentEntity ToEntity(this TaskAttachmentDto dto) =>
        new()
        {
            Id = dto.Id,
            WorkspaceId = dto.WorkspaceId,
            TaskId = dto.TaskId,
            UploadedByUserProfileId = dto.UploadedByUserProfileId,
            FileName = dto.FileName,
            OriginalFileName = string.IsNullOrWhiteSpace(dto.OriginalFileName) ? dto.FileName : dto.OriginalFileName,
            ContentType = dto.ContentType,
            SizeBytes = dto.SizeBytes,
            Sha256 = dto.Sha256,
            StorageProvider = dto.StorageProvider,
            BlobContainer = dto.BlobContainer,
            BlobName = dto.BlobName,
            StoragePath = dto.StoragePath,
            UploadStatus = dto.UploadStatus,
            ClientUploadId = dto.ClientUploadId,
            CreatedAt = dto.CreatedAt,
            UploadExpiresAt = dto.UploadExpiresAt,
            CompletedAt = dto.CompletedAt,
            StorageETag = dto.StorageETag,
            UploadFailureReasonCode = dto.UploadFailureReasonCode,
            DeletedAt = dto.DeletedAt
        };

    public static TaskStepDto ToDto(this TaskStepEntity entity) =>
        new()
        {
            Id = entity.Id,
            TaskId = entity.TaskId,
            Title = entity.Title,
            IsComplete = entity.IsComplete,
            Position = entity.Position,
            CompletedAt = entity.CompletedAt
        };

    public static TaskStepEntity ToEntity(this TaskStepDto dto) =>
        new()
        {
            Id = dto.Id,
            TaskId = dto.TaskId,
            Title = dto.Title,
            IsComplete = dto.IsComplete,
            Position = dto.Position,
            CompletedAt = dto.CompletedAt
        };

    public static TaskActivityEntryDto ToDto(this TaskActivityEntryEntity entity) =>
        new()
        {
            Id = entity.Id,
            TaskId = entity.TaskId,
            Body = entity.DeletedAt == null ? entity.Body : string.Empty,
            AuthorUserProfileId = entity.AuthorUserProfileId,
            AuthorDisplayName = entity.AuthorDisplayName,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt,
            DeletedAt = entity.DeletedAt
        };

    public static TaskActivityEntryEntity ToEntity(this TaskActivityEntryDto dto) =>
        new()
        {
            Id = dto.Id,
            TaskId = dto.TaskId,
            Body = dto.Body,
            AuthorUserProfileId = dto.AuthorUserProfileId,
            AuthorDisplayName = dto.AuthorDisplayName,
            CreatedAt = dto.CreatedAt,
            UpdatedAt = dto.UpdatedAt,
            DeletedAt = dto.DeletedAt
        };

    public static TaskNoteVersionDto ToDto(this TaskNoteVersionEntity entity) =>
        new()
        {
            Id = entity.Id,
            TaskId = entity.TaskId,
            Content = entity.Content,
            DocumentPath = entity.DocumentPath,
            Version = entity.Version,
            CreatedAt = entity.CreatedAt
        };

    public static TaskNoteVersionEntity ToEntity(this TaskNoteVersionDto dto) =>
        new()
        {
            Id = dto.Id,
            TaskId = dto.TaskId,
            Content = dto.Content,
            DocumentPath = dto.DocumentPath,
            Version = dto.Version,
            CreatedAt = dto.CreatedAt
        };

    public static TaskDependencyDto ToDto(this TaskDependencyEntity entity) =>
        new()
        {
            Id = entity.Id,
            BlockingTaskId = entity.BlockingTaskId,
            BlockedTaskId = entity.BlockedTaskId,
            CreatedAt = entity.CreatedAt
        };

    public static TaskDependencyEntity ToEntity(this TaskDependencyDto dto) =>
        new()
        {
            Id = dto.Id,
            BlockingTaskId = dto.BlockingTaskId,
            BlockedTaskId = dto.BlockedTaskId,
            CreatedAt = dto.CreatedAt
        };

    public static TaskTagDto ToDto(this TaskTagEntity entity) =>
        new()
        {
            Id = entity.Id,
            WorkspaceId = entity.WorkspaceId,
            Name = entity.Name,
            NormalizedName = entity.NormalizedName,
            ColorHex = entity.ColorHex,
            CreatedAt = entity.CreatedAt,
            UpdatedAt = entity.UpdatedAt
        };

    public static TaskTagEntity ToEntity(this TaskTagDto dto) =>
        new()
        {
            Id = dto.Id,
            WorkspaceId = dto.WorkspaceId,
            Name = dto.Name,
            NormalizedName = dto.NormalizedName,
            ColorHex = dto.ColorHex,
            CreatedAt = dto.CreatedAt,
            UpdatedAt = dto.UpdatedAt
        };

    public static TaskNotificationDto ToDto(this TaskNotificationEntity entity) =>
        new()
        {
            Id = entity.Id,
            TaskId = entity.TaskId,
            NotifyAt = entity.NotifyAt,
            DeliveredAt = entity.DeliveredAt,
            NotificationKey = entity.NotificationKey
        };

    public static TaskNotificationEntity ToEntity(this TaskNotificationDto dto) =>
        new()
        {
            Id = dto.Id,
            TaskId = dto.TaskId,
            NotifyAt = dto.NotifyAt,
            DeliveredAt = dto.DeliveredAt,
            NotificationKey = dto.NotificationKey
        };

    private static string ToReminderLabel(int offsetMinutes) =>
        offsetMinutes switch
        {
            < 0 => "None",
            0 => "At Time of Due Date",
            5 => "5 Minutes Before",
            10 => "10 Minutes Before",
            15 => "15 Minutes Before",
            60 => "1 Hour Before",
            120 => "2 Hours Before",
            1440 => "1 Day Before",
            2880 => "2 Days Before",
            _ => $"{offsetMinutes} Minutes Before"
        };

    private static string NormalizeName(string name) => name.Trim().ToUpperInvariant();
}

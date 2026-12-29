using System;

namespace KanbanTasker.Shared.Services;

public sealed record BackupMetadata(DateTimeOffset? LastModified, long SizeBytes, string Location);

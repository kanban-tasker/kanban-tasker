using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace KanbanTasker.Shared.Services;

public sealed class LocalCloudMigrationResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public LocalCloudMigrationAnalysis Analysis { get; set; } = new();
    public DateTimeOffset? CompletedAt { get; set; }
    public string BackupPath { get; set; } = string.Empty;
}


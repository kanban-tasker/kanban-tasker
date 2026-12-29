using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public interface ILegacyKanbanMigrationService
{
    IReadOnlyList<string> GetCandidatePaths();
    string? FindImportableLegacyDatabase();
    bool IsLegacyDatabaseReadable(string path);
    Task<LegacyKanbanMigrationResult> ImportAsync(string sourcePath, CancellationToken cancellationToken = default);
}

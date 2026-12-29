using System.Text.Json;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Services.CloudMigration;

internal static class CloudMigrationReceiptEquality
{
    public static bool Equivalent(WorkspaceImportOperationResponseDto? left, WorkspaceImportOperationResponseDto? right) =>
        left is not null && right is not null &&
        // Dictionary insertion order is not part of receipt identity. Keep every value checked.
        JsonElement.DeepEquals(JsonSerializer.SerializeToElement(left), JsonSerializer.SerializeToElement(right));
}

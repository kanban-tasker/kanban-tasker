using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Read-only import destination discovery, never complete editable board models.</summary>
public interface IClientTodoDestinationReader
{
    Task<bool> SupportsDestinationPagingAsync(MicrosoftTodoImportContext owner);
    Task<PageDto<WorkspaceDto>> ReadWorkspacesAsync(string query, PageRequest page, MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorWorkspaceId = null, int? beforeWorkspaceId = null);
    Task<WorkspaceDto?> ReadWorkspaceAsync(int workspaceId, MicrosoftTodoImportContext owner);
    Task<PageDto<BoardSummaryDto>> ReadBoardsAsync(int workspaceId, string query, PageRequest page, MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorBoardId = null, int? beforeBoardId = null);
    Task<BoardMetadataDto?> ReadBoardAsync(int workspaceId, int boardId, MicrosoftTodoImportContext owner);
    Task<PageDto<ConfiguredColumnDto>> ReadColumnsAsync(int workspaceId, int boardId, string query, PageRequest page, MicrosoftTodoImportContext owner, CancellationToken cancellationToken, int? anchorColumnId = null, int? beforeColumnId = null);
    Task<ConfiguredColumnSelectionDto> ReadColumnAsync(int workspaceId, int boardId, int columnId, MicrosoftTodoImportContext owner, CancellationToken cancellationToken);
    Task<ConfiguredColumnSelectionDto> ReadColumnSelectionAsync(int workspaceId, int boardId, string? name, MicrosoftTodoImportContext owner, CancellationToken cancellationToken);
}

/// <summary>Checks screen-owned destination admission immediately before dispatching a cloud import.</summary>
public interface IClientTodoDestinationWriter
{
    Task<RowOpResult<TaskDto>> CopyToOwnedDestinationAsync(MicrosoftTodoTaskCacheDto task,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination);
    Task<MicrosoftTodoBulkResultDto> AddToOwnedDestinationAsync(IReadOnlyList<MicrosoftTodoTaskCacheDto> tasks,
        MicrosoftTodoAddOptions options, MicrosoftTodoImportContext owner, Action verifyDestination);
}

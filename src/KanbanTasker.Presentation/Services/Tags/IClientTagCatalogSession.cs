using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Presentation.Services;

/// <summary>An owner-fenced tag operation. Null sessions mean local mode or an absent capability endpoint only.</summary>
public interface IClientTagCatalogSessionFactory
{
    Task<IClientTagCatalogSession?> OpenTagSessionAsync(int workspaceId, CancellationToken cancellationToken = default);
}

public interface IClientTagCatalogSession : IDisposable
{
    int WorkspaceId { get; }
    bool IsCurrent { get; }
    Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken cancellationToken,
        int? anchorTagId = null, int? beforeTagId = null);
    Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken cancellationToken);
    Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken cancellationToken);
    Task DeleteAsync(int tagId, CancellationToken cancellationToken);
}

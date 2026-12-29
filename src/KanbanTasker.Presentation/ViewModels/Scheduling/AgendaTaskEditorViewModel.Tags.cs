using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AgendaTaskEditorViewModel
{
    private async Task<IReadOnlyList<TaskTagDto>> LoadEditorTagMetadataAsync(TaskDto task, EditorOwner owner, int version)
    {
        VerifyEditorOwner(owner, version);
        if (!owner.Cloud)
        {
            var localTags = LocalTagScope.Capture(_tagServices, _workspaceId);
            var result = await Task.Run(() => localTags.GetTags().OrderBy(tag => tag.Name).ToList());
            VerifyEditorOwner(owner, version);
            return result;
        }

        var workspaceId = _workspaceId ?? throw new InvalidOperationException("The task workspace is unavailable.");
        if (task.TagDisplay is { } display)
        {
            return display.Where(entry => entry.WorkspaceId == workspaceId && entry.TagId is not null)
                .Select(entry => new TaskTagDto
                {
                    Id = entry.TagId!.Value, WorkspaceId = entry.WorkspaceId,
                    Name = entry.RawName, ColorHex = entry.ColorHex ?? string.Empty
                }).ToArray();
        }

        var token = await GetEditorTokenAsync(owner, version);
        var capabilities = await _apiClient.GetPagingCapabilitiesAsync(accountAccessToken: token);
        VerifyEditorOwner(owner, version);
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("tags"))
            throw new InvalidOperationException("This backend does not support bounded tag metadata.");
        var tags = await SelectedTagBatchReader.ReadAsync(SplitTags(task.Tags), workspaceId,
            async (names, cancellationToken) =>
            {
                VerifyEditorOwner(owner, version);
                var selected = await _apiClient.GetTagSelectionAsync(workspaceId, names, cancellationToken, token);
                VerifyEditorOwner(owner, version);
                return selected;
            }, CancellationToken.None);
        VerifyEditorOwner(owner, version);
        if (tags.Any(tag => tag.WorkspaceId != workspaceId))
            throw new InvalidDataException("The tag metadata belongs to another workspace.");
        return tags;
    }

    public void RemoveTaskTag(string name)
    {
        if (!IsOpen) return;
        try { VerifyEditorOwner(); }
        catch (OperationCanceledException) { return; }
        ApplyTags(SplitTags(CurrentTask.Tags).Where(tag => !StringComparer.OrdinalIgnoreCase.Equals(tag, name)));
    }

    public bool TryApplyTagSelection(TaskDto editorTask, IReadOnlyList<TaskTagDto> selectedTags)
    {
        if (!IsOpen || !ReferenceEquals(editorTask, CurrentTask)) return false;
        try { VerifyEditorOwner(); }
        catch (OperationCanceledException) { return false; }
        if (_editorOwner!.Cloud && selectedTags.Any(tag => tag.WorkspaceId is int workspace && workspace != _workspaceId))
            return false;

        ReplaceTagCatalog(selectedTags);
        ApplyTags(selectedTags.Select(tag => tag.Name));
        return true;
    }
}

using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class TaskScheduleViewModel
{
    private long _quickColumnGeneration;
    private int? _quickColumnBoard;

    public ConfiguredColumnPicker QuickColumnPicker { get; } = new();

    public async Task RefreshQuickColumnsAsync(AgendaBoardSummaryDto board, string query = "")
    {
        var selected = _quickColumnBoard == board.Id ? QuickColumnPicker.SelectedName : null;
        if (!UsesAgendaPaging)
        {
            var localGeneration = ++_quickColumnGeneration;
            _quickColumnBoard = board.Id;
            QuickColumnPicker.Clear();
            var names = await GetColumnNamesAsync(board.Id);
            if (localGeneration != _quickColumnGeneration) return;
            var rows = names.Select((name, index) => new ConfiguredColumnDto(index + 1, board.Id, name, index)).ToArray();
            await QuickColumnPicker.ResetAsync(query, selected,
                (search, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>(
                    rows.Where(row => row.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray(), null, "legacy",
                    rows.Count(row => row.Name.Contains(search, StringComparison.OrdinalIgnoreCase)))),
                (name, _) => Task.FromResult(new ConfiguredColumnSelectionDto(
                    rows.FirstOrDefault(row => row.Name == name) ?? rows.FirstOrDefault(),
                    rows.FirstOrDefault(row => !string.IsNullOrWhiteSpace(row.Name))?.Name ?? "Open")),
                () => localGeneration == _quickColumnGeneration && !UsesAgendaPaging);
            return;
        }

        var owner = RequireQuickTaskOwner(board);
        if ((!CanUseQuickBoard || SelectedQuickBoard?.Id != board.Id) && !await SelectQuickBoardAsync(board)) return;
        if (!IsCurrent(owner)) return;
        var generation = ++_quickColumnGeneration;
        _quickColumnBoard = board.Id;
        var boardIntent = _quickBoardSelectionIntent;
        QuickColumnPicker.RetireDifferentOwner(new(board.WorkspaceId, board.Id, owner.Account));
        void Verify()
        {
            if (generation != _quickColumnGeneration || !IsCurrent(owner) || !CanUseQuickBoard
                || boardIntent != _quickBoardSelectionIntent || SelectedQuickBoard?.Id != board.Id)
                throw new OperationCanceledException();
        }
        var token = await QuickTaskTokenAsync(owner);
        Verify();
        var capabilities = await _pagingApi!.GetPagingCapabilitiesAsync(accountAccessToken: token);
        Verify();
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("configured-columns")
            || !capabilities.Collections.Contains("configured-column-anchors"))
            throw new InvalidOperationException("This backend does not support configured column paging.");
        await QuickColumnPicker.ResetBoundedAsync(new(board.WorkspaceId, board.Id, owner.Account), query, selected, async (search, page, cancellationToken) =>
        {
            Verify();
            var result = await _pagingApi.GetConfiguredColumnsPageAsync(board.WorkspaceId, board.Id,
                search, new() { PageSize = 50, Cursor = page.Cursor }, cancellationToken, token, page.AnchorTaskId, page.BeforeTaskId);
            Verify();
            return result;
        }, async (name, cancellationToken) =>
        {
            Verify();
            var result = await _pagingApi.GetConfiguredColumnSelectionAsync(board.WorkspaceId, board.Id,
                name, cancellationToken, token);
            Verify();
            return result;
        }, () => generation == _quickColumnGeneration && IsCurrent(owner), async (id, cancellationToken) =>
        {
            Verify();
            var result = await _pagingApi.GetConfiguredColumnByIdAsync(board.WorkspaceId, board.Id, id, cancellationToken, token);
            Verify();
            return result;
        });
    }

    public void CancelQuickColumnReads()
    {
        _quickColumnGeneration++;
        _quickColumnBoard = null;
        QuickColumnPicker.Clear();
    }
}

using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AgendaTaskEditorViewModel
{
    private bool _usesColumnPaging;
    private string _columnSearch = string.Empty;

    public ConfiguredColumnPicker ColumnPicker { get; } = new();
    public bool UsesColumnPaging { get => _usesColumnPaging; private set => SetProperty(ref _usesColumnPaging, value); }
    public string ColumnSearch { get => _columnSearch; set => SetProperty(ref _columnSearch, value); }
    public IAsyncRelayCommand LoadMoreColumnsCommand { get; private set; } = null!;
    public IAsyncRelayCommand RefreshColumnsCommand { get; private set; } = null!;

    private void InitializeColumnPaging()
    {
        LoadMoreColumnsCommand = new AsyncRelayCommand(LoadMoreEditorColumnsAsync, () => ColumnPicker.CanLoadMore && !IsSaving);
        RefreshColumnsCommand = new AsyncRelayCommand(RefreshEditorColumnsAsync, () => IsOpen && !IsSaving);
        ColumnPicker.PropertyChanged += (_, _) =>
        {
            LoadMoreColumnsCommand.NotifyCanExecuteChanged();
            OnBusyChanged();
            if (UsesColumnPaging && IsOpen && ColumnPicker.IsAccessDenied) SuspendForAccessLoss();
        };
        ColumnPicker.WindowChanged += (_, _) =>
        {
            if (UsesColumnPaging && _editorOwner is { } owner && IsColumnOwnerCurrent(owner, _loadVersion)
                && !ColumnPicker.IsAccessDenied) ReplaceColumns(ColumnPicker.Names.ToArray(), CurrentTask.Category);
        };
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(IsOpen) or nameof(IsSaving))
            {
                LoadMoreColumnsCommand.NotifyCanExecuteChanged();
                RefreshColumnsCommand.NotifyCanExecuteChanged();
            }
        };
    }

    private async Task<List<string>> ReadEditorColumnsAsync(int workspaceId, TaskDto task, string token,
        EditorOwner owner, int version)
    {
        var capabilities = await _apiClient.GetPagingCapabilitiesAsync(accountAccessToken: token);
        VerifyEditorOwner(owner, version);
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("configured-columns")
            || !capabilities.Collections.Contains("configured-column-anchors"))
            throw new InvalidOperationException("This backend does not support configured column paging.");
        UsesColumnPaging = true;
        await ColumnPicker.ResetBoundedAsync(new(workspaceId, task.BoardId, owner.Account), ColumnSearch.Trim(), string.IsNullOrWhiteSpace(task.Category) ? null : task.Category,
            async (query, page, cancellationToken) =>
            {
                VerifyEditorOwner(owner, version);
                var result = await _apiClient.GetConfiguredColumnsPageAsync(workspaceId, task.BoardId, query,
                    new() { PageSize = 50, Cursor = page.Cursor }, cancellationToken, token, page.AnchorTaskId, page.BeforeTaskId);
                VerifyEditorOwner(owner, version);
                return result;
            }, async (name, cancellationToken) =>
            {
                VerifyEditorOwner(owner, version);
                var result = await _apiClient.GetConfiguredColumnSelectionAsync(workspaceId, task.BoardId, name, cancellationToken, token);
                VerifyEditorOwner(owner, version);
                return result;
            }, () => IsColumnOwnerCurrent(owner, version), async (id, cancellationToken) =>
            {
                VerifyEditorOwner(owner, version);
                var result = await _apiClient.GetConfiguredColumnByIdAsync(workspaceId, task.BoardId, id, cancellationToken, token);
                VerifyEditorOwner(owner, version);
                return result;
            });
        VerifyEditorOwner(owner, version);
        if (!string.IsNullOrEmpty(ColumnPicker.Error)) throw new InvalidOperationException(ColumnPicker.Error);
        return ColumnPicker.Names.ToList();
    }

    private bool IsColumnOwnerCurrent(EditorOwner owner, int version)
    {
        try { VerifyEditorOwner(owner, version); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private async Task LoadMoreEditorColumnsAsync()
    {
        if (!UsesColumnPaging || _editorOwner is not { } owner || IsSaving) return;
        var version = _loadVersion;
        var draft = CurrentTask;
        await ColumnPicker.LoadMoreAsync();
        if (!IsColumnOwnerCurrent(owner, version) || !ReferenceEquals(draft, CurrentTask)) return;
        if (ColumnPicker.IsAccessDenied) { SuspendForAccessLoss(); return; }
        if (string.IsNullOrEmpty(ColumnPicker.Error)) ReplaceColumns(ColumnPicker.Names.ToArray(), draft.Category);
    }

    private async Task RefreshEditorColumnsAsync()
    {
        if (!UsesColumnPaging || _editorOwner is not { } owner || IsSaving || _workspaceId is not int workspaceId) return;
        var version = _loadVersion;
        var draft = CurrentTask;
        try
        {
            var token = await GetEditorTokenAsync(owner, version);
            var columns = await ReadEditorColumnsAsync(workspaceId, draft, token, owner, version);
            VerifyEditorOwner(owner, version);
            if (ReferenceEquals(draft, CurrentTask)) ReplaceColumns(columns, draft.Category);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!IsColumnOwnerCurrent(owner, version)) return;
            if (ColumnPicker.IsAccessDenied) SuspendForAccessLoss();
            else StatusText = "Columns could not refresh. Your task draft is unchanged. Try again.";
        }
    }
}

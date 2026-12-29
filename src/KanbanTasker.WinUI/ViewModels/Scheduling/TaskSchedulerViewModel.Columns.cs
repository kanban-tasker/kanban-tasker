using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.WinUI.ViewModels;

public sealed partial class TaskSchedulerViewModel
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
        RefreshColumnsCommand = new AsyncRelayCommand(RefreshEditorColumnsAsync, () => IsEditorOpen && !IsSaving);
        ColumnPicker.PropertyChanged += (_, _) =>
        {
            LoadMoreColumnsCommand.NotifyCanExecuteChanged();
            SaveTaskCommand.NotifyCanExecuteChanged();
            if (UsesColumnPaging && IsEditorOpen && ColumnPicker.IsAccessDenied) SuspendCloudEditor();
        };
        ColumnPicker.WindowChanged += (_, _) =>
        {
            if (UsesColumnPaging && _cloudEditorOwner is { } owner && IsColumnOwnerCurrent(owner, _openEditorVersion)
                && !ColumnPicker.IsAccessDenied) ReplaceCloudColumns(ColumnPicker.Names, CurrentTask.Category);
        };
        PropertyChanged += (_, change) =>
        {
            if (change.PropertyName is nameof(IsEditorOpen) or nameof(IsSaving))
            {
                LoadMoreColumnsCommand.NotifyCanExecuteChanged();
                RefreshColumnsCommand.NotifyCanExecuteChanged();
            }
        };
    }

    private async Task<IReadOnlyList<string>> ReadEditorColumnsAsync(int workspaceId, int boardId,
        string? selectedName, string token, ScheduleOwner owner, int version, TaskDto? capturedDraft = null)
    {
        var capabilities = await _scheduleApi!.GetPagingCapabilitiesAsync(accountAccessToken: token);
        VerifyCloudEditor(owner, version);
        if (capturedDraft is not null)
        {
            if (!ReferenceEquals(capturedDraft, CurrentTask)) throw new OperationCanceledException();
            selectedName = capturedDraft.Category;
        }
        if (capabilities is not { Version: 1 } || !capabilities.Collections.Contains("configured-columns")
            || !capabilities.Collections.Contains("configured-column-anchors"))
            throw new InvalidOperationException("This backend does not support configured column paging.");
        UsesColumnPaging = true;
        await ColumnPicker.ResetBoundedAsync(new(workspaceId, boardId, owner.Account), ColumnSearch.Trim(), selectedName,
            async (query, page, cancellationToken) =>
            {
                VerifyCloudEditor(owner, version);
                var result = await _scheduleApi.GetConfiguredColumnsPageAsync(workspaceId, boardId, query,
                    new() { PageSize = 50, Cursor = page.Cursor }, cancellationToken, token, page.AnchorTaskId, page.BeforeTaskId);
                VerifyCloudEditor(owner, version);
                return result;
            }, async (name, cancellationToken) =>
            {
                VerifyCloudEditor(owner, version);
                var result = await _scheduleApi.GetConfiguredColumnSelectionAsync(workspaceId, boardId, name, cancellationToken, token);
                VerifyCloudEditor(owner, version);
                return result;
            }, () => IsColumnOwnerCurrent(owner, version), async (id, cancellationToken) =>
            {
                VerifyCloudEditor(owner, version);
                var result = await _scheduleApi.GetConfiguredColumnByIdAsync(workspaceId, boardId, id, cancellationToken, token);
                VerifyCloudEditor(owner, version);
                return result;
            });
        VerifyCloudEditor(owner, version);
        if (!string.IsNullOrEmpty(ColumnPicker.Error)) throw new InvalidOperationException(ColumnPicker.Error);
        return ColumnPicker.Names.ToArray();
    }

    private bool IsColumnOwnerCurrent(ScheduleOwner owner, int version)
    {
        try { VerifyCloudEditor(owner, version); return true; }
        catch (OperationCanceledException) { return false; }
    }

    private void ReplaceCloudColumns(IEnumerable<string> names, string? category)
    {
        var choices = names.ToList();
        if (!string.IsNullOrWhiteSpace(category) && !choices.Contains(category, StringComparer.Ordinal)) choices.Insert(0, category);
        LoadColumns(choices);
        // A ComboBox may clear its two-way selection while its items change.
        if (category is not null) CurrentTask.Category = category;
    }

    private async Task LoadMoreEditorColumnsAsync()
    {
        if (!UsesColumnPaging || _cloudEditorOwner is not { } owner || IsSaving) return;
        var version = _openEditorVersion;
        var draft = CurrentTask;
        await ColumnPicker.LoadMoreAsync();
        if (!IsColumnOwnerCurrent(owner, version) || !ReferenceEquals(draft, CurrentTask)) return;
        if (ColumnPicker.IsAccessDenied) { SuspendCloudEditor(); return; }
        if (string.IsNullOrEmpty(ColumnPicker.Error)) ReplaceCloudColumns(ColumnPicker.Names, draft.Category);
    }

    private async Task RefreshEditorColumnsAsync()
    {
        if (!UsesColumnPaging || _cloudEditorOwner is not { } owner || IsSaving) return;
        var version = _openEditorVersion;
        var draft = CurrentTask;
        try
        {
            var token = await CloudEditorTokenAsync(owner, version);
            if (!ReferenceEquals(draft, CurrentTask)) return;
            var names = await ReadEditorColumnsAsync(_cloudEditorWorkspace, draft.BoardId, draft.Category, token, owner, version, draft);
            VerifyCloudEditor(owner, version);
            if (ReferenceEquals(draft, CurrentTask)) ReplaceCloudColumns(names, draft.Category);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!IsColumnOwnerCurrent(owner, version)) return;
            if (ColumnPicker.IsAccessDenied) SuspendCloudEditor();
            else LoadErrorMessage = "Columns could not refresh. Your task draft is unchanged. Try again.";
        }
    }

    private void SuspendCloudEditor()
    {
        _cloudDetailsReady = false;
        _cloudEditorOwner = null;
        ColumnPicker.Clear();
        ColumnNames.Clear();
        // Hide revoked content without invoking normal close, which discards the unsent draft.
        SetProperty(ref _isEditorOpen, false, nameof(IsEditorOpen));
        ResetEditorOpenState();
        LoadErrorMessage = "This task is no longer accessible. Your unsent draft has not been submitted.";
    }
}

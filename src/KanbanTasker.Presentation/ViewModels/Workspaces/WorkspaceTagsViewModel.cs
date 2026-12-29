using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class WorkspaceTagsViewModel(
    IWorkspaceTagCatalogService catalogService,
    IWorkspaceTagCatalogChangedNotifier catalogChangedNotifier) : Observable, IDisposable
{
    public const string DefaultColorHex = "#4F8EF7";
    private readonly List<TaskTagDto> _catalog = [];
    private TaskTagDto? _selectedTag;
    private string _searchText = string.Empty;
    private string _draftName = string.Empty;
    private string _draftColorHex = DefaultColorHex;
    private string _originalName = string.Empty;
    private string _originalColorHex = DefaultColorHex;
    private string _errorMessage = string.Empty;
    private bool _isLoading;
    private bool _isSaving;
    private bool _isNew;
    private bool _canRetryLoad;
    private long _editorSelectionGeneration;
    private long _editorGeneration;
    private long _localReadGeneration;

    public long EditorGeneration => _editorGeneration;

    public ObservableCollection<TaskTagDto> VisibleTags { get; } = [];

    public int WorkspaceId { get; private set; }

    public string WorkspaceName { get; private set; } = "Workspace";

    public TaskTagDto? SelectedTag
    {
        get => _selectedTag;
        private set
        {
            if (SetProperty(ref _selectedTag, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                OnPropertyChanged(nameof(CanDelete));
            }
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                if (_pagedSession is not null) _ = RefreshPagesAsync();
                else ApplyFilter();
            }
        }
    }

    public string DraftName
    {
        get => _draftName;
        set
        {
            if (SetProperty(ref _draftName, value ?? string.Empty))
            {
                _editorGeneration++;
                NotifyDraftChanged();
            }
        }
    }

    public string DraftColorHex
    {
        get => _draftColorHex;
        set
        {
            var normalized = (value ?? string.Empty).Trim().ToUpperInvariant();
            if (SetProperty(ref _draftColorHex, normalized))
            {
                _editorGeneration++;
                NotifyDraftChanged();
            }
        }
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool CanRetryLoad
    {
        get => _canRetryLoad;
        private set => SetProperty(ref _canRetryLoad, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                NotifyOperationChanged();
            }
        }
    }

    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (SetProperty(ref _isSaving, value))
            {
                NotifyOperationChanged();
            }
        }
    }

    public bool IsBusy => IsLoading || IsSaving;

    public bool HasSelection => SelectedTag != null || _isNew;

    public string EditorTitle => _isNew ? "New tag" : "Edit tag";

    public string EditorDescription => _isNew
        ? "Create a reusable tag for tasks and list items in this workspace."
        : "Rename or recolor this reusable workspace tag.";

    public bool CanDelete => SelectedTag?.Id > 0 && !IsBusy && CanEditCurrentScope;

    public bool IsDirty =>
        HasSelection &&
        (!string.Equals(DraftName, _originalName, StringComparison.Ordinal) ||
         !string.Equals(DraftColorHex, _originalColorHex, StringComparison.OrdinalIgnoreCase));

    public bool CanSave =>
        HasSelection &&
        !IsBusy &&
        CanEditCurrentScope &&
        DraftName.Trim().Length is > 0 and <= 120 &&
        IsValidColor(DraftColorHex);

    public async Task InitializeAsync(
        int workspaceId,
        string workspaceName,
        CancellationToken cancellationToken = default)
    {
        ResetPagedScope();
        WorkspaceId = workspaceId;
        WorkspaceName = string.IsNullOrWhiteSpace(workspaceName) ? "Workspace" : workspaceName.Trim();
        OnPropertyChanged(nameof(WorkspaceName));
        await LoadAsync(cancellationToken);
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (await TryLoadPagesAsync(cancellationToken)) return;
        var scope = _scopeGeneration;
        var workspaceId = WorkspaceId;
        var read = ++_localReadGeneration;
        var editor = _editorGeneration;
        bool Current() => scope == _scopeGeneration && read == _localReadGeneration;
        IsLoading = true;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        try
        {
            var tags = await catalogService.GetTagsAsync(workspaceId, cancellationToken);
            if (!Current()) return;
            _catalog.Clear();
            _catalog.AddRange(tags.OrderBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase));
            ApplyFilter();

            if (SelectedTag != null && editor == _editorGeneration)
            {
                var refreshed = _catalog.FirstOrDefault(tag => tag.Id == SelectedTag.Id);
                if (refreshed != null)
                {
                    Select(refreshed);
                }
                else
                {
                    ClearSelection();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            if (!Current()) return;
            ErrorMessage = "Workspace tags could not be loaded. Check your connection and try again.";
            CanRetryLoad = true;
        }
        finally
        {
            if (Current()) IsLoading = false;
        }
    }

    public void Select(TaskTagDto tag)
    {
        MarkEditorSelection();
        SelectedTag = tag;
        _isNew = false;
        DraftName = tag.Name;
        DraftColorHex = NormalizeColor(tag.ColorHex);
        _originalName = DraftName;
        _originalColorHex = DraftColorHex;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    public void StartNew()
    {
        MarkEditorSelection();
        SelectedTag = null;
        _isNew = true;
        DraftName = string.Empty;
        DraftColorHex = DefaultColorHex;
        _originalName = string.Empty;
        _originalColorHex = DefaultColorHex;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    public void DiscardChanges()
    {
        _editorGeneration++;
        DraftName = _originalName;
        DraftColorHex = _originalColorHex;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    public void ClearSelection()
    {
        MarkEditorSelection();
        ClearEditor();
    }

    private void MarkEditorSelection()
    {
        _editorSelectionGeneration++;
        _editorGeneration++;
    }

    private void ClearEditor()
    {
        SelectedTag = null;
        _isNew = false;
        SetProperty(ref _draftName, string.Empty, nameof(DraftName));
        SetProperty(ref _draftColorHex, DefaultColorHex, nameof(DraftColorHex));
        _originalName = string.Empty;
        _originalColorHex = DefaultColorHex;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    private void AcknowledgeSavedEditor(TaskTagDto saved, long selection, long editor)
    {
        if (selection != _editorSelectionGeneration) return;
        SelectedTag = saved;
        _isNew = false;
        _originalName = saved.Name;
        _originalColorHex = NormalizeColor(saved.ColorHex);
        if (editor == _editorGeneration)
        {
            SetProperty(ref _draftName, _originalName, nameof(DraftName));
            SetProperty(ref _draftColorHex, _originalColorHex, nameof(DraftColorHex));
        }
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    private void AcknowledgeDeletedEditor(long selection, long editor)
    {
        if (selection != _editorSelectionGeneration) return;
        if (editor == _editorGeneration) { ClearEditor(); return; }
        // A newer draft is now a new tag, never another update to the deleted ID.
        SelectedTag = null;
        _isNew = true;
        _originalName = string.Empty;
        _originalColorHex = DefaultColorHex;
        NotifyDraftChanged();
        NotifyEditorChanged();
    }

    public async Task<WorkspaceTagSaveOutcome> SaveAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditCurrentScope) return WorkspaceTagSaveOutcome.Failed;
        var name = DraftName.Trim();
        if (name.Length == 0)
        {
            ErrorMessage = "Tag name is required.";
            return WorkspaceTagSaveOutcome.Failed;
        }

        if (name.Length > 120)
        {
            ErrorMessage = "Tag names can contain at most 120 characters.";
            return WorkspaceTagSaveOutcome.Failed;
        }

        if (!IsValidColor(DraftColorHex))
        {
            ErrorMessage = "Enter a valid six-digit hex color.";
            return WorkspaceTagSaveOutcome.Failed;
        }

        if (_pagedSession is not null) return await SavePagedAsync(name, cancellationToken);

        if (_catalog.Any(tag =>
                tag.Id != SelectedTag?.Id &&
                tag.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ErrorMessage = "A tag with this name already exists.";
            return WorkspaceTagSaveOutcome.Failed;
        }

        var outcome = SelectedTag?.Id is > 0
            ? WorkspaceTagSaveOutcome.Updated
            : WorkspaceTagSaveOutcome.Created;
        var selection = _editorSelectionGeneration;
        var editor = _editorGeneration;
        var scope = _scopeGeneration;
        var workspaceId = WorkspaceId;
        IsSaving = true;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        try
        {
            var saved = await catalogService.SaveTagAsync(
                workspaceId,
                new TaskTagDto
                {
                    Id = SelectedTag?.Id ?? 0,
                    WorkspaceId = workspaceId,
                    Name = name,
                    ColorHex = DraftColorHex
                },
                cancellationToken);

            catalogChangedNotifier.NotifyChanged(workspaceId);
            if (scope != _scopeGeneration) return WorkspaceTagSaveOutcome.Failed;

            var index = _catalog.FindIndex(tag => tag.Id == saved.Id);
            if (index >= 0)
            {
                _catalog[index] = saved;
            }
            else
            {
                _catalog.Add(saved);
            }

            _catalog.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
            ApplyFilter();
            AcknowledgeSavedEditor(saved, selection, editor);
            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (scope != _scopeGeneration) return WorkspaceTagSaveOutcome.Failed;
            ErrorMessage = SafeMutationMessage(exception, "The tag could not be saved.");
            return WorkspaceTagSaveOutcome.Failed;
        }
        finally
        {
            if (scope == _scopeGeneration) IsSaving = false;
        }
    }

    public async Task<bool> DeleteAsync(CancellationToken cancellationToken = default)
    {
        if (_pagedSession is not null) return await DeletePagedAsync(cancellationToken);
        if (SelectedTag?.Id is not > 0)
        {
            return false;
        }

        var selection = _editorSelectionGeneration;
        var editor = _editorGeneration;
        var scope = _scopeGeneration;
        var workspaceId = WorkspaceId;
        var deletedId = SelectedTag.Id;
        IsSaving = true;
        ErrorMessage = string.Empty;
        CanRetryLoad = false;
        try
        {
            await catalogService.DeleteTagAsync(workspaceId, deletedId, cancellationToken);
            catalogChangedNotifier.NotifyChanged(workspaceId);
            if (scope != _scopeGeneration) return false;
            _catalog.RemoveAll(tag => tag.Id == deletedId);
            ApplyFilter();
            AcknowledgeDeletedEditor(selection, editor);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (scope != _scopeGeneration) return false;
            ErrorMessage = SafeMutationMessage(exception, "The tag could not be deleted.");
            return false;
        }
        finally
        {
            if (scope == _scopeGeneration) IsSaving = false;
        }
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        var matches = query.Length == 0
            ? _catalog
            : _catalog.Where(tag => tag.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

        VisibleTags.Clear();
        foreach (var tag in matches)
        {
            VisibleTags.Add(tag);
        }

        OnPropertyChanged(nameof(HasVisibleTags));
    }

    public bool HasVisibleTags => VisibleTags.Count > 0;

    private void NotifyDraftChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CanDelete));
    }

    private void NotifyOperationChanged()
    {
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanDelete));
    }

    private void NotifyEditorChanged()
    {
        OnPropertyChanged(nameof(EditorTitle));
        OnPropertyChanged(nameof(EditorDescription));
    }

    private static string NormalizeColor(string? value) =>
        IsValidColor(value) ? value!.ToUpperInvariant() : DefaultColorHex;

    private static bool IsValidColor(string? value) =>
        value != null && HexColorRegex().IsMatch(value.Trim());

    private static string SafeMutationMessage(Exception exception, string fallback) =>
        exception is ArgumentException or InvalidOperationException
            ? exception.Message
            : fallback;

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexColorRegex();
}

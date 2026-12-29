using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using System;

namespace KanbanTasker.Presentation.Models;

public sealed class MicrosoftTodoTaskItemViewModel : Observable
{
    private readonly Action<MicrosoftTodoTaskCacheDto, bool> _selectionChanged;
    private bool _isSelectedForImport;
    private bool _isImportEnabled;
    private bool _isSynchronizingSelection;

    internal MicrosoftTodoTaskItemViewModel(
        MicrosoftTodoTaskCacheDto task,
        bool isSelectedForImport,
        bool isImportAvailable,
        bool isImportEnabled,
        Action<MicrosoftTodoTaskCacheDto, bool> selectionChanged)
    {
        Task = task;
        _isSelectedForImport = isSelectedForImport;
        IsImportAvailable = isImportAvailable;
        _isImportEnabled = isImportEnabled;
        _selectionChanged = selectionChanged;
    }

    public MicrosoftTodoTaskCacheDto Task { get; }

    public bool IsImportAvailable { get; }

    public bool IsImportEnabled
    {
        get => _isImportEnabled;
        private set => SetProperty(ref _isImportEnabled, value);
    }

    public bool IsSelectedForImport
    {
        get => _isSelectedForImport;
        set
        {
            if (!SetProperty(ref _isSelectedForImport, value) || _isSynchronizingSelection)
            {
                return;
            }

            _selectionChanged(Task, value);
        }
    }

    internal void SetSelectionFromOwner(bool isSelected)
    {
        _isSynchronizingSelection = true;
        try
        {
            IsSelectedForImport = isSelected;
        }
        finally
        {
            _isSynchronizingSelection = false;
        }
    }

    internal void SetImportEnabledFromOwner(bool isImportEnabled) => IsImportEnabled = isImportEnabled;
}

using System.Collections.ObjectModel;
using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Paging;

public sealed record ConfiguredColumnPickerOwner(int WorkspaceId, int BoardId, ClientBillingAccountContext Account);
public sealed record ConfiguredColumnSelectionProof(long Generation, long Intent, int? ColumnId, string Version, string? RequestedName);

/// <summary>Configured destinations with independent exact selection and bounded discovery.</summary>
public sealed class ConfiguredColumnPicker : Observable, IDisposable
{
    private Func<bool>? _ownsRequest;
    private long _generation;
    private string? _selectedName;
    private string? _confirmedSelection;
    private string? _defaultCategory;
    private string? _selectionVersion;
    private string _selectionError = string.Empty;
    private bool _selectionDenied;
    private ConfiguredColumnPickerOwner? _windowOwner;
    private string _windowQuery = string.Empty;
    private Func<string, TaskWindowRead, CancellationToken, Task<PageDto<ConfiguredColumnDto>>>? _readWindow;
    private Func<string?, CancellationToken, Task<ConfiguredColumnSelectionDto>>? _readSelection;
    private ConfiguredColumnDto? _selectedColumn;
    private ConfiguredColumnDto? _firstColumn;
    private bool _proofLoading;
    private long _selectionIntent;
    private int? _visibleColumnId;
    private bool _disposed;
    private bool _missingAnchor;
    private Func<int, CancellationToken, Task<ConfiguredColumnSelectionDto>>? _readById;
    private CancellationTokenSource? _selectionRequest;
    private string? _requestedSelectionName;

    public ConfiguredColumnPicker()
    {
        Pages.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(CanLoadMore));
        };
        Window.StateChanged += (_, _) => NotifyWindowState();
        Window.WindowChanged += (_, _) =>
        {
            PublishWindowNames();
            WindowChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    public IncrementalPageCollection<ConfiguredColumnDto, int> Pages { get; } = new(row => row.Id);
    public ObservableCollection<string> Names { get; } = [];
    public string? SelectedName
    {
        get => _selectedName;
        set
        {
            if (!SetProperty(ref _selectedName, value)) return;
            _selectionIntent++;
            if (_selectedColumn?.Name != value) _selectedColumn = null;
            NotifyWindowState();
        }
    }
    public ReversibleTaskWindowCollection<ConfiguredColumnDto> Window { get; } = new(row => row.Id);
    public bool UsesBoundedPaging => _windowOwner is not null;
    public ConfiguredColumnDto? SelectedColumn => _selectedColumn;
    public string? DefaultCategory => _defaultCategory;
    public string? SelectionVersion => _selectionVersion;
    public int? VisibleColumnId => _visibleColumnId;
    public long WindowGeneration => _generation;
    public bool IsReady => !_disposed && !_proofLoading && _ownsRequest?.Invoke() == true && !IsAccessDenied
        && string.IsNullOrEmpty(Error) && SelectedName is not null
        && (!UsesBoundedPaging || !Window.IsLoading && Window.CollectionVersion == _selectionVersion
            && (_selectedColumn?.Name == SelectedName || _firstColumn is null && SelectedName == _defaultCategory && Window.TotalCount == 0));
    public bool CanLoadMore => !_proofLoading && string.IsNullOrEmpty(_selectionError)
        && (UsesBoundedPaging ? Window.CanLoadMore : Pages.CanLoadMore);
    public bool CanLoadPrevious => UsesBoundedPaging && !_proofLoading && string.IsNullOrEmpty(_selectionError) && Window.CanLoadPrevious;
    public bool IsLoading => _proofLoading || (UsesBoundedPaging ? Window.IsLoading : Pages.IsLoading);
    public bool IsAccessDenied => _selectionDenied || (UsesBoundedPaging ? Window.IsAccessDenied && !_missingAnchor : Pages.IsAccessDenied);
    public string Error => string.IsNullOrEmpty(_selectionError) ? UsesBoundedPaging ? Window.Error : Pages.Error : _selectionError;
    public string CountText => (UsesBoundedPaging ? Window.TotalCount : Pages.TotalCount) is long count
        ? $"{(UsesBoundedPaging ? Window.Items.Count : Pages.Items.Count):N0} of {count:N0} matching columns" : string.Empty;
    public event EventHandler? WindowChanged;

    public bool OwnsWindow(long generation) => !_disposed && generation == _generation && UsesBoundedPaging && _ownsRequest?.Invoke() == true;
    public bool CanUseSelection(string? name) => IsReady && (string.Equals(SelectedName, name, StringComparison.Ordinal)
        || IsDefaultSelection && string.Equals(_requestedSelectionName ?? string.Empty, name ?? string.Empty, StringComparison.Ordinal));
    private bool IsDefaultSelection => SelectedName == _defaultCategory && (_selectedColumn is null
        ? _firstColumn is null && Window.TotalCount == 0 : _selectedColumn.Id == _firstColumn?.Id);
    public ConfiguredColumnSelectionProof? CaptureSelection(string? name) => CanUseSelection(name)
        ? new(_generation, _selectionIntent, _selectedColumn?.Id, _selectionVersion!, name) : null;
    public bool IsSelectionCurrent(ConfiguredColumnSelectionProof? proof) => proof is not null
        && proof.Generation == _generation && proof.Intent == _selectionIntent && proof.ColumnId == _selectedColumn?.Id
        && proof.Version == _selectionVersion && CanUseSelection(proof.RequestedName);
    public void RetireDifferentOwner(ConfiguredColumnPickerOwner owner)
    {
        if (_windowOwner != owner) Clear();
    }
    public void CaptureViewport(int id)
    {
        if (OwnsWindow(_generation) && Window.Items.Any(row => row.Id == id)) _visibleColumnId = id;
    }

    public bool TrySelect(ConfiguredColumnDto row)
    {
        if (_disposed || _proofLoading || !OwnsWindow(_generation) || !string.IsNullOrEmpty(Error)
            || Window.CollectionVersion != _selectionVersion || _windowOwner?.BoardId != row.BoardId
            || !Window.Items.Contains(row)) return false;
        _selectionIntent++;
        SelectedName = row.Name;
        _selectedColumn = row;
        _confirmedSelection = row.Name;
        _requestedSelectionName = row.Name;
        PublishWindowNames();
        NotifyWindowState();
        return true;
    }

    public async Task ResetBoundedAsync(ConfiguredColumnPickerOwner owner, string query, string? selectedName,
        Func<string, TaskWindowRead, CancellationToken, Task<PageDto<ConfiguredColumnDto>>> read,
        Func<string?, CancellationToken, Task<ConfiguredColumnSelectionDto>> selection, Func<bool> ownsRequest,
        Func<int, CancellationToken, Task<ConfiguredColumnSelectionDto>>? readById = null)
    {
        if (_disposed) return;
        if (owner.WorkspaceId <= 0 || owner.BoardId <= 0) throw new ArgumentOutOfRangeException(nameof(owner));
        var selected = _windowOwner == owner && _selectedColumn?.Name == selectedName ? _selectedColumn : null;
        var preserve = _windowOwner == owner && _windowQuery == query && Window.Items.Count > 0;
        if (!preserve) Clear();
        else { _generation++; Window.CancelPendingRead(); }
        CancelSelectionRead();
        _selectionRequest = new();
        var generation = _generation;
        _windowOwner = owner;
        _windowQuery = query;
        _readWindow = read;
        _readSelection = selection;
        _readById = readById;
        _selectedColumn = selected;
        _ownsRequest = ownsRequest;
        _selectionError = string.Empty;
        _selectionDenied = false;
        _missingAnchor = false;
        _proofLoading = true;
        NotifyWindowState();
        try
        {
            if (!OwnsWindow(generation)) return;
            await ConfirmWindowSelectionAsync(selectedName, generation);
            if (!OwnsWindow(generation)) return;
            BindWindow(preserve);
            if (preserve) await Window.RefreshAsync(); else await Window.LoadMoreAsync();
            await RecoverWindowAsync(generation);
            if (OwnsWindow(generation)) PublishWindowNames();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { HandleWindowProofFailure(exception, generation); }
        finally
        {
            CompleteWindowRead(generation);
        }
    }

    private async Task ConfirmWindowSelectionAsync(string? name, long generation)
    {
        var intent = _selectionIntent;
        var selection = _readSelection!;
        var byId = _readById;
        var previous = _selectedColumn?.Name == name ? _selectedColumn : null;
        var token = _selectionRequest?.Token ?? CancellationToken.None;
        var exact = await selection(name, token);
        VerifySelectionIntent(generation, intent);
        ValidateSelection(exact, _windowOwner!.BoardId);
        var selectedById = await ReadExistingSelectionAsync(name, previous, exact, byId, generation, token);
        VerifySelectionIntent(generation, intent);
        var chosen = selectedById ?? exact.Selected ?? exact.FirstConfiguredColumn;
        ValidateColumn(chosen, _windowOwner.BoardId);
        _defaultCategory = exact.DefaultCategory;
        _requestedSelectionName = name;
        _selectionVersion = exact.CollectionVersion;
        _firstColumn = exact.FirstConfiguredColumn;
        _selectedColumn = chosen;
        _confirmedSelection = chosen?.Name ?? exact.DefaultCategory;
        SelectedName = _confirmedSelection;
        _selectedColumn = chosen;
    }

    private void VerifySelectionIntent(long generation, long intent)
    {
        if (!OwnsWindow(generation)) throw new OperationCanceledException();
        if (intent != _selectionIntent) throw new OperationCanceledException("Column selection changed while its proof was loading.");
    }

    private async Task<ConfiguredColumnDto?> ReadExistingSelectionAsync(string? name, ConfiguredColumnDto? previous,
        ConfiguredColumnSelectionDto exact, Func<int, CancellationToken, Task<ConfiguredColumnSelectionDto>>? byId,
        long generation, CancellationToken token)
    {
        if (previous is null || byId is null) return null;
        var identified = await byId(previous.Id, token);
        if (!OwnsWindow(generation)) throw new OperationCanceledException();
        ValidateSelection(identified, _windowOwner!.BoardId);
        if (identified.CollectionVersion != exact.CollectionVersion || identified.DefaultCategory != exact.DefaultCategory
            || identified.FirstConfiguredColumn?.Id != exact.FirstConfiguredColumn?.Id)
            throw new KanbanApiException(HttpStatusCode.Conflict, "Column selection changed.", "paging_collection_changed");
        if (identified.Selected is not { } selected || selected.Id != previous.Id || selected.Name != name)
            throw new InvalidDataException("The selected configured column changed.");
        return selected;
    }

    private static void ValidateSelection(ConfiguredColumnSelectionDto exact, int boardId)
    {
        if (string.IsNullOrWhiteSpace(exact.DefaultCategory) || string.IsNullOrWhiteSpace(exact.CollectionVersion))
            throw new InvalidDataException("Column selection did not match the current board.");
        ValidateColumn(exact.Selected, boardId);
        ValidateColumn(exact.FirstConfiguredColumn, boardId);
        if (exact.FirstConfiguredColumn is { } first && first.Name != exact.DefaultCategory)
            throw new InvalidDataException("Column selection did not match the current board.");
    }

    private static void ValidateColumn(ConfiguredColumnDto? column, int boardId)
    {
        if (column is not null && (column.Id <= 0 || column.BoardId != boardId))
            throw new InvalidDataException("Column selection did not match the current board.");
    }

    private void BindWindow(bool preserve)
    {
        var generation = _generation;
        var read = _readWindow!;
        var query = _windowQuery;
        var owner = _windowOwner!;
        var version = _selectionVersion;
        async Task<PageDto<ConfiguredColumnDto>> Read(TaskWindowRead page, CancellationToken token)
        {
            if (!OwnsWindow(generation)) throw new OperationCanceledException();
            PageDto<ConfiguredColumnDto> result;
            try { result = await read(query, page, token); }
            catch (KanbanApiException exception) when (exception.StatusCode == HttpStatusCode.NotFound
                && exception.Code == "paging_resource_not_found" && (page.AnchorTaskId.HasValue || page.BeforeTaskId.HasValue))
            {
                if (generation == _generation) _missingAnchor = true;
                throw;
            }
            if (!OwnsWindow(generation)) throw new OperationCanceledException();
            if (result.Items.Any(row => row.BoardId != owner.BoardId)
                || result.IsAnchoredWindow != (page.AnchorTaskId.HasValue || page.BeforeTaskId.HasValue))
                throw new InvalidDataException("The configured-column window did not match the request.");
            if (result.CollectionVersion != version)
                throw new KanbanApiException(HttpStatusCode.Conflict, "Column selection changed.", "paging_collection_changed");
            return result;
        }
        TaskWindowBookmark Bookmark() => new(_visibleColumnId, new HashSet<int>());
        if (preserve) Window.Rebind(Read, () => OwnsWindow(generation), Bookmark);
        else Window.Reset(Read, () => OwnsWindow(generation), Bookmark);
    }

    public async Task LoadPreviousAsync()
    {
        if (!CanLoadPrevious) return;
        await ShiftWindowAsync(preceding: true);
    }

    private async Task ShiftWindowAsync(bool preceding)
    {
        var generation = _generation;
        if (preceding) await Window.LoadPreviousAsync(); else await Window.LoadMoreAsync();
        await RecoverWindowAsync(generation);
        if (OwnsWindow(generation)) PublishWindowNames();
        CompleteWindowRead(generation);
    }

    private async Task RecoverWindowAsync(long generation)
    {
        if (!OwnsWindow(generation)) return;
        if (Window.IsAccessDenied && !_missingAnchor)
        {
            RetireWindowAuthority();
            return;
        }
        if (!Window.RequiresRefresh && !_missingAnchor) return;
        try
        {
            _proofLoading = true;
            CancelSelectionRead();
            _selectionRequest = new();
            await ConfirmWindowSelectionAsync(SelectedName, generation);
            if (!OwnsWindow(generation)) return;
            var missing = _missingAnchor;
            _missingAnchor = false;
            BindWindow(preserve: !missing);
            if (missing)
            {
                _visibleColumnId = null;
                await Window.LoadMoreAsync();
            }
            else
            {
                await Window.RefreshAsync();
            }
            if (Window.IsAccessDenied) RetireWindowAuthority();
        }
        catch (OperationCanceledException)
        {
            if (generation == _generation && _missingAnchor) RetireWindowAuthority();
        }
        catch (Exception exception)
        {
            HandleWindowProofFailure(exception, generation);
        }
        finally
        {
            CompleteWindowRead(generation);
        }
    }

    private void HandleWindowProofFailure(Exception exception, long generation)
    {
        if (generation != _generation || _disposed) return;
        if (_ownsRequest?.Invoke() != true || _missingAnchor)
        {
            RetireWindowAuthority();
            return;
        }
        if (exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired
            or HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
        {
            RetireWindowAuthority();
            return;
        }
        _selectionError = "Column selection could not load. Refresh to try again.";
        NotifyWindowState();
    }

    private void CompleteWindowRead(long generation)
    {
        if (generation != _generation || _disposed) return;
        _proofLoading = false;
        _selectionRequest?.Dispose();
        _selectionRequest = null;
        if (_ownsRequest?.Invoke() != true) RetireWindowAuthority();
        NotifyWindowState();
    }

    private void RetireWindowAuthority()
    {
        _generation++;
        CancelSelectionRead();
        _proofLoading = false;
        _selectionError = "Column access could not be confirmed. Refresh to try again.";
        _selectionDenied = true;
        Window.Clear();
        Names.Clear();
        _selectedColumn = _firstColumn = null;
        _selectionVersion = _defaultCategory = _confirmedSelection = null;
        _requestedSelectionName = null;
        SelectedName = null;
        NotifyWindowState();
    }

    private void PublishWindowNames()
    {
        if (!UsesBoundedPaging) return;
        if (Window.IsAccessDenied) { if (!_missingAnchor) RetireWindowAuthority(); return; }
        var names = Window.Items.Select(row => row.Name).Distinct(StringComparer.Ordinal).ToList();
        if (_confirmedSelection is not null && !names.Contains(_confirmedSelection, StringComparer.Ordinal)) names.Insert(0, _confirmedSelection);
        for (var index = 0; index < names.Count; index++)
        {
            var old = Names.IndexOf(names[index]);
            if (old < 0) Names.Insert(index, names[index]); else if (old != index) Names.Move(old, index);
        }
        while (Names.Count > names.Count) Names.RemoveAt(Names.Count - 1);
        NotifyWindowState();
    }

    private void NotifyWindowState()
    {
        foreach (var property in new[] { nameof(Error), nameof(CountText), nameof(CanLoadMore), nameof(CanLoadPrevious),
            nameof(IsReady), nameof(IsLoading), nameof(IsAccessDenied), nameof(SelectedColumn), nameof(UsesBoundedPaging), nameof(SelectionVersion) })
            OnPropertyChanged(property);
    }

    public async Task ResetAsync(string query, string? selectedName,
        Func<string, PageRequest, CancellationToken, Task<PageDto<ConfiguredColumnDto>>> read,
        Func<string?, CancellationToken, Task<ConfiguredColumnSelectionDto>> selection,
        Func<bool> ownsRequest)
    {
        if (_disposed) return;
        Clear();
        var generation = _generation;
        _ownsRequest = ownsRequest;
        bool Current() => generation == _generation && ownsRequest();
        Pages.Reset((cursor, token) => read(query, new() { Cursor = cursor }, token), Current);
        try
        {
            var exact = await selection(selectedName, CancellationToken.None);
            if (!Current()) return;
            if (string.IsNullOrWhiteSpace(exact.DefaultCategory) || string.IsNullOrEmpty(exact.CollectionVersion))
                throw new InvalidDataException();
            _defaultCategory = exact.DefaultCategory;
            _selectionVersion = exact.CollectionVersion;
            _confirmedSelection = exact.Selected?.Name ?? exact.DefaultCategory;
            SelectedName = _confirmedSelection;
            await LoadMoreAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            if (!Current()) return;
            Pages.Clear();
            _selectionDenied = exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized
                or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound };
            Names.Clear();
            SelectedName = null;
            _selectionError = "Column selection could not load. Refresh to try again.";
            OnPropertyChanged(nameof(Error));
        }
    }

    public async Task LoadMoreAsync()
    {
        if (UsesBoundedPaging) { if (CanLoadMore) await ShiftWindowAsync(preceding: false); return; }
        if (!CanLoadMore) return;
        var generation = _generation;
        await Pages.LoadMoreAsync();
        if (generation != _generation || _ownsRequest?.Invoke() != true) return;
        if (Pages.IsAccessDenied)
        {
            Names.Clear();
            SelectedName = null;
            _confirmedSelection = null;
            return;
        }
        if (Pages.CollectionVersion is { } version && version != _selectionVersion)
        {
            Names.Clear();
            SelectedName = null;
            _confirmedSelection = null;
            _selectionError = "Columns changed. Refresh the column selection before continuing.";
            OnPropertyChanged(nameof(Error));
            OnPropertyChanged(nameof(CanLoadMore));
            return;
        }
        var rows = Pages.Items.Select(row => row.Name).ToList();
        if (_confirmedSelection is not null && !rows.Contains(_confirmedSelection, StringComparer.Ordinal))
            rows.Insert(0, _confirmedSelection);
        // Empty configured boards retain the existing default destination; a filtered empty
        // search is not proof that the board has no columns, so require its exact default lookup.
        if (rows.Count == 0 && Pages.IsComplete && !Pages.HasError && _defaultCategory is not null)
            rows.Add(_defaultCategory);
        var names = rows.Distinct(StringComparer.Ordinal).ToArray();
        for (var index = 0; index < names.Length; index++)
        {
            var old = Names.IndexOf(names[index]);
            if (old < 0) Names.Insert(index, names[index]);
            else if (old != index) Names.Move(old, index);
        }
        while (Names.Count > names.Length) Names.RemoveAt(Names.Count - 1);
        if (SelectedName is null || !Names.Contains(SelectedName)) SelectedName = Names.FirstOrDefault();
    }

    public void Clear()
    {
        _generation++;
        CancelSelectionRead();
        _windowOwner = null;
        _readWindow = null;
        _readSelection = null;
        _readById = null;
        _selectedColumn = _firstColumn = null;
        _visibleColumnId = null;
        _proofLoading = false;
        Window.Clear();
        _ownsRequest = null;
        Pages.Clear();
        Names.Clear();
        SelectedName = null;
        _confirmedSelection = null;
        _defaultCategory = null;
        _selectionVersion = null;
        _requestedSelectionName = null;
        _selectionError = string.Empty;
        _selectionDenied = false;
        OnPropertyChanged(nameof(Error));
        NotifyWindowState();
    }

    private void CancelSelectionRead()
    {
        _selectionRequest?.Cancel();
        _selectionRequest?.Dispose();
        _selectionRequest = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Clear();
        _disposed = true;
        Window.Dispose();
        NotifyWindowState();
    }
}

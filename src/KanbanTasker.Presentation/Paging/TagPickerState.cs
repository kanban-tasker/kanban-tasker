using System.Collections.ObjectModel;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Base;
using KanbanTasker.Shared.Dto;
using System.Net;

namespace KanbanTasker.Presentation.Paging;

public sealed record TagPickerSelection(IReadOnlyList<string> Names, IReadOnlyList<TaskTagDto> Tags);

/// <summary>Discovery is a window; selected names and exact colors are independently complete.</summary>
public sealed partial class TagPickerState : Observable, IDisposable
{
    private readonly HashSet<string> selectedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TaskTagDto> selectedTags = new(StringComparer.OrdinalIgnoreCase);
    private IClientTagCatalogSession? session;
    private CancellationTokenSource? request;
    private long generation;
    private string? selectionVersion;
    private string selectionError = string.Empty;
    private bool selectionDenied;
    private bool isLoading;

    public TagPickerState()
    {
        Pages.PropertyChanged += (_, _) => NotifyState();
        Pages.WindowChanged += (_, _) => publication++;
    }

    public ReversibleTaskWindowCollection<TaskTagDto> Pages { get; } = new(tag => tag.Id);
    public ObservableCollection<TaskTagDto> SelectedTags { get; } = [];
    public IReadOnlyList<string> SelectedNames => selectedNames.ToArray();
    public bool IsLoading => isLoading || Pages.IsLoading;
    public bool IsAccessDenied => selectionDenied || Pages.IsAccessDenied;
    public string Error => string.IsNullOrEmpty(selectionError) ? Pages.Error : selectionError;
    public bool IsReady => !disposed && session?.IsCurrent == true && selectionVersion is not null && !IsLoading && string.IsNullOrEmpty(Error);
    public bool CanLoadMore => IsReady && Pages.CanLoadMore;
    public bool CanLoadPrevious => IsReady && Pages.CanLoadPrevious;
    public string CountText => Pages.TotalCount is long total ? $"{Pages.Items.Count:N0} of {total:N0} matching tags" : string.Empty;

    public TagPickerSelection CaptureConfirmedSelection() => IsReady
        ? new(SelectedNames.ToArray(), SelectedTags.ToArray())
        : throw new InvalidOperationException("The tag selection is not ready.");

    public void SetSelection(IEnumerable<string> names)
    {
        var valid = names.Select(value => value.Trim()).Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        ValidateNames(valid);
        selectionIntent++;
        selectedNames.Clear();
        foreach (var name in valid)
            selectedNames.Add(name);
        foreach (var removed in selectedTags.Keys.Where(name => !selectedNames.Contains(name)).ToArray())
            selectedTags.Remove(removed);
        PublishSelection();
    }

    public void Select(TaskTagDto tag, bool selected)
    {
        if (!EnsureOwnedSelection() || !Pages.Items.Any(item => item.Id == tag.Id && ReferenceEquals(item, tag))) return;
        if (selected) { ValidateNames(selectedNames.Append(tag.Name)); selectedNames.Add(tag.Name); selectedTags[tag.Name] = tag; }
        else { selectedNames.Remove(tag.Name); selectedTags.Remove(tag.Name); }
        selectionIntent++;
        PublishSelection();
    }

    public void SetDraftSelection(string name, bool selected)
    {
        if (!EnsureOwnedSelection()) return;
        name = name.Trim();
        if (selected && !selectedNames.Contains(name) && (name.Length is < 1 or > 120 || name.Contains(',')))
            throw new ArgumentException("Tag names must contain 1 to 120 characters and cannot contain commas.");
        if (selected) { ValidateNames(selectedNames.Append(name).Distinct(StringComparer.OrdinalIgnoreCase)); selectedNames.Add(name); }
        else { selectedNames.Remove(name); selectedTags.Remove(name); }
        selectionIntent++;
        PublishSelection();
    }

    public async Task<bool> ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!EnsureOwnedSelection() || session is not { } owner || cancellationToken.IsCancellationRequested) return false;
        var version = generation;
        var intent = selectionIntent;
        bool OwnsAuthority() => !disposed && version == generation && owner.IsCurrent;
        bool Current() => OwnsAuthority() && intent == selectionIntent && !cancellationToken.IsCancellationRequested;
        isLoading = true;
        NotifyState();
        try
        {
            // Resolve the complete selection again before creating anything. An uncertain
            // earlier creation is recovered by name, never by blindly repeating a write.
            var exact = await owner.ReadSelectionAsync(string.Join(',', selectedNames), cancellationToken);
            if (!Current()) return false;
            ValidateSelection(exact, owner.WorkspaceId);
            foreach (var item in exact.Items)
            {
                var tag = item.Selected;
                if (tag is null)
                {
                    tag = await owner.SaveAsync(new() { WorkspaceId = owner.WorkspaceId,
                        Name = item.Name, ColorHex = "#4F8EF7" }, cancellationToken);
                    if (!Current()) return false;
                    if (tag.Id <= 0 || tag.WorkspaceId != owner.WorkspaceId
                        || !tag.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The tag creation acknowledgment was invalid.");
                }
                selectedTags[item.Name] = tag;
            }
            PublishSelection();
            return Current();
        }
        catch (OperationCanceledException) when (!Current()) { return false; }
        catch (Exception exception)
        {
            if (OwnsAuthority() && exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized
                or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden or HttpStatusCode.NotFound })
            {
                // Authority belongs to the read owner, not the latest selection intent.
                // A newer draft must not mask a denial of this same cloud catalog.
                RetireProtectedRows();
            }
            else if (Current())
            {
                selectionError = "The selection could not be confirmed. Refresh before trying again; your names are preserved.";
            }
            return false;
        }
        finally
        {
            if (version == generation)
            {
                if (!owner.IsCurrent) RetireProtectedRows();
                isLoading = false;
                NotifyState();
            }
        }
    }

    private bool EnsureOwnedSelection()
    {
        if (!disposed && session is { IsCurrent: false })
        {
            RetireProtectedRows();
            NotifyState();
        }
        return IsReady;
    }

    private void ValidateSelection(TagSelectionDto exact, int workspaceId)
    {
        if (string.IsNullOrEmpty(exact.CollectionVersion) || exact.Items is null
            || exact.Items.Count != selectedNames.Count
            || exact.Items.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != selectedNames.Count
            || exact.Items.Any(item => !selectedNames.Contains(item.Name)
                || item.Selected is { } tag && (tag.Id <= 0 || tag.WorkspaceId != workspaceId
                    || !tag.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Selected tag lookup was incomplete or outside this workspace.");
    }

    private static void ValidateNames(IEnumerable<string> names)
    {
        if (string.Join(',', names).Length > 2000)
            throw new ArgumentException("Selected tags exceed the supported field length.");
    }
    private void ClearResolvedSelection()
    {
        selectedTags.Clear();
        SelectedTags.Clear();
    }

    private void PublishSelection()
    {
        SelectedTags.Clear();
        foreach (var name in selectedNames)
            SelectedTags.Add(selectedTags.TryGetValue(name, out var tag) ? tag : new() { Name = name, ColorHex = "#4F8EF7" });
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(IsReady));
        OnPropertyChanged(nameof(IsAccessDenied));
        OnPropertyChanged(nameof(Error));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(CanLoadPrevious));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(SelectedNames));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        generation++;
        pendingRefresh = false;
        request?.Cancel();
        request?.Dispose();
        request = null;
        selectionVersion = null;
        isLoading = false;
        Pages.Dispose();
        ClearResolvedSelection();
        NotifyState();
    }
}

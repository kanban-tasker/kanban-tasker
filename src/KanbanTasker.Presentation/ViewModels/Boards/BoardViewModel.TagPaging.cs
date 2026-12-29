using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using System.Net;

namespace KanbanTasker.Presentation.ViewModels;

public partial class BoardViewModel
{
    private long _tagSelectionGeneration;
    private string? _tagSelectionKey;
    private Action<Action>? _tagSelectionOwner;

    private void ReconcileEditorTagDisplay()
    {
        if (!IsPaneOpen || CurrentTask.ID <= 0) return;
        var refreshed = BoardTaskPages.Columns
            .Where(column => !column.Tasks.IsLoading && !column.Tasks.HasError && !column.Tasks.RequiresRefresh
                && column.Tasks.CollectionVersion == BoardTaskPages.Catalog.CollectionVersion)
            .SelectMany(column => column.Tasks.Items)
            .SelectMany(task => task.TagDisplay ?? [])
            .Where(entry => entry.WorkspaceId == _pageWorkspaceId)
            .DistinctBy(entry => entry.RawName, StringComparer.Ordinal)
            .ToDictionary(entry => entry.RawName, StringComparer.Ordinal);
        if (refreshed.Count == 0) return;

        var display = new List<TagDisplayDto>();
        foreach (var name in CurrentTask.Tags)
        {
            var entry = refreshed.GetValueOrDefault(name)
                ?? CurrentTask.TagDisplay?.FirstOrDefault(item => item.RawName == name);
            if (entry is not null) display.Add(entry);
        }

        if (CurrentTask.TagDisplay?.SequenceEqual(display) == true) return;
        CurrentTask.TagDisplay = display;
        OnPropertyChanged(nameof(CurrentTaskTagChips));
    }

    private async Task RefreshPagedTagColorsAsync(bool force = false)
    {
        if (!UsesTaskPages || BoardTaskPages.IsAccessDenied || _cloudPageReader is not IClientTaskTagSelectionReader reader || _pageAccount is null) return;
        var commit = _commitPageOwner;
        var owner = _isPageOwnerCurrent;
        var account = _pageAccount;
        var workspaceId = _pageWorkspaceId;
        var names = Board.Tasks.Where(task => task.TagDisplay is null).SelectMany(task => task.Tags)
            .Concat(IsPaneOpen ? CurrentTask.Tags.Where(name => CurrentTask.TagDisplay?.Any(entry => entry.RawName == name) != true) : [])
            .Select(name => name.Trim()).Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var key = System.Text.Json.JsonSerializer.Serialize(new { WorkspaceId = workspaceId, Account = account,
            Names = names.Select(name => name.ToUpperInvariant()).OrderBy(name => name, StringComparer.Ordinal).ToArray() });
        if (!force && ReferenceEquals(commit, _tagSelectionOwner) && key == _tagSelectionKey) return;
        _tagSelectionOwner = commit;
        _tagSelectionKey = key;
        var generation = ++_tagSelectionGeneration;
        bool Current() => generation == _tagSelectionGeneration && UsesTaskPages
            && ReferenceEquals(commit, _commitPageOwner) && workspaceId == _pageWorkspaceId
            && account == _pageAccount && owner?.Invoke() == true;
        try
        {
            if (!Current()) return;
            var tags = names.Length == 0 ? [] : await BoardTaskPages.ReadSelectedTagsAsync(reader, names, CancellationToken.None);
            if (!Current()) return;
            commit!(() =>
            {
                if (!Current()) throw new OperationCanceledException();
                ApplyTagCatalog(tags);
                foreach (var card in _pagedCards.Values)
                {
                    card.Card.TagChips = card.Task.Tags.Select(name => ToTagChip(name, card.Task.TagDisplay)).ToArray();
                }
                if (LoadErrorMessage == "Tag colors could not be refreshed. Refresh this board to try again.") LoadErrorMessage = string.Empty;
            });
        }
        catch (OperationCanceledException)
        {
            if (Current()) _tagSelectionKey = null;
        }
        catch (Exception exception)
        {
            if (!Current()) return;
            // A publication is not retry authority. Keep this failed key until names/owner
            // change or an explicit refresh, rather than retrying on every page notification.
            commit!(() =>
            {
                if (!Current()) throw new OperationCanceledException();
                if (exception is KanbanApiException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    or HttpStatusCode.NotFound or HttpStatusCode.PaymentRequired })
                {
                    ApplyTagCatalog([]);
                    foreach (var card in _pagedCards.Values) card.Card.TagChips = [];
                    _tagSelectionKey = null;
                    BoardTaskPages.InvalidateProtectedResults();
                }
                SetBoardLoadFailure("Tag colors could not be refreshed. Refresh this board to try again.", exception);
            });
        }
    }
}

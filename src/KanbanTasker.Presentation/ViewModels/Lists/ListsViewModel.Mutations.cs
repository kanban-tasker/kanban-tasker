using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using KanbanTasker.Presentation.Models;
using System.Net;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class ListsViewModel
{
    private bool _hasUncertainMutation;
    private long _editorGeneration;
    private (int? Workspace, int? Account, long Generation, bool Cloud)? _editorOwnership;
    public bool HasUncertainMutation => _hasUncertainMutation;

    private (int? Workspace, int? Account, long Generation, bool Cloud) CurrentEditorOwnership() =>
        (CurrentWorkspaceId, _pageSession?.GetRememberedUser()?.Id, _pageSession?.AuthenticationGeneration ?? 0, UsesItemPaging);

    private bool IsEditorOwnershipCurrent() => _editorOwnership == CurrentEditorOwnership();

    private Task<ListMutationOutcome> SaveOwnedItemAsync(TaskListItemDto draft, Action<TaskListItemDto?> applied)
    {
        TaskListItemDto? saved = null;
        return MutateOwnedItemAsync(async (writer, owner) =>
        {
            saved = await writer.SaveItemAsync(owner.WorkspaceId, owner.ListId, draft, owner.Account, _catalogLifetime.Token);
            return new() { Success = true };
        }, local =>
        {
            var result = local.SaveItem(draft);
            saved = result.Entity;
            return result;
        }, () => applied(saved), "Unable to save item.", acknowledgeLocalSave: true);
    }

    private async Task<bool> CopyOwnedItemToTaskAsync(TaskListItemDto item)
    {
        var owner = CaptureItemQuery();
        var selection = _listSelectionGeneration;
        if (owner is null || _itemPageReader is not IClientListItemMutationService writer) return false;
        bool Current() => CaptureItemQuery() == owner && selection == _listSelectionGeneration;
        var applied = false;
        await RunBusyAsync(async () =>
        {
            ListTaskDestination? destination;
            try
            {
                destination = await writer.ReadFirstTaskDestinationAsync(owner.WorkspaceId, owner.Account, _catalogLifetime.Token);
            }
            catch (Exception)
            {
                if (Current()) StatusText = "Could not load a board destination. No item has been copied.";
                return;
            }
            if (!Current()) return;
            if (destination is null)
            {
                StatusText = "Create a board before copying a list item to a task.";
                return;
            }
            var outcome = await MutateOwnedItemAsync(async (service, captured) =>
            {
                await service.CopyItemToTaskAsync(captured.WorkspaceId, captured.ListId, item.Id, destination,
                    captured.Account, _catalogLifetime.Token);
                return new() { Success = true };
            }, _ => throw new InvalidOperationException("A cloud copy cannot change data mode."),
                () => StatusText = "Item copied to board task.", "Unable to copy item to a board task.");
            applied = outcome == ListMutationOutcome.Applied;
        });
        return applied;
    }

    private IListServices CaptureLocalListServices() => _listServices is IClientLocalListScopeFactory factory
        ? factory.CaptureLocalWorkspace(CurrentWorkspaceId ?? throw new OperationCanceledException("Select a workspace."))
        : _listServices;

    private void SetMutationUncertain(bool uncertain)
    {
        _hasUncertainMutation = uncertain;
        OnPropertyChanged(nameof(HasUncertainMutation));
        NotifyCommandStates();
    }

    private async Task<ListMutationOutcome> MutateOwnedItemAsync(
        Func<IClientListItemMutationService, ListItemQueryOwner, Task<RowOpResult>> remote,
        Func<IListServices, RowOpResult> local, Action applied, string failure, bool acknowledgeLocalSave = false)
    {
        if (HasUncertainMutation) return ListMutationOutcome.Unknown;
        var owner = CaptureItemQuery();
        var generation = _listSelectionGeneration;
        var editorGeneration = _editorGeneration;
        var listId = CurrentList?.Id;
        var localOwner = owner is null ? CurrentEditorOwnership() : default;
        // A committed Local save may retire its original draft while another list is visible.
        // All other outcomes and operations still require the initiating list.
        bool Current(bool success = false) => !_catalogDisposed && editorGeneration == _editorGeneration
            && (CurrentList?.Id == listId || (owner is null && acknowledgeLocalSave && success))
            && (owner is null
                ? !UsesItemPaging && localOwner == CurrentEditorOwnership()
                : generation == _listSelectionGeneration && IsListReadOwnerCurrent(owner.Account, owner.WorkspaceId));
        RowOpResult result;
        try
        {
            if (UsesItemPaging)
            {
                if (owner is null || _itemPageReader is not IClientListItemMutationService writer)
                    return ListMutationOutcome.Rejected;
                result = await remote(writer, owner);
            }
            else
            {
                var localScope = CaptureLocalListServices();
                result = await Task.Run(() => local(localScope));
            }
        }
        catch (KanbanApiException ex) when (ex.StatusCode is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout)
        {
            result = new() { Success = false, ErrorCode = ex.Feature ?? ex.Code, ErrorMessage = ex.Message };
        }
        catch (Exception exception)
        {
            if (!Current()) return ListMutationOutcome.OwnershipChanged;
            TryApplyExpectedCloudLoadError(exception);
            SetMutationUncertain(true);
            StatusText = "The change may have completed. Refresh and inspect the list before making another change. Your draft has been kept.";
            return ListMutationOutcome.Unknown;
        }
        if (!Current(result.Success)) return ListMutationOutcome.OwnershipChanged;
        void Publish()
        {
            if (!Current(result.Success)) throw new OperationCanceledException();
            if (result.Success) applied();
            else ApplyMutationFailure(result, failure);
        }
        try
        {
            if (owner is null) Publish();
            else _pageSession!.CommitAccountState(owner.Account.AccountId!.Value, owner.Account.AuthenticationGeneration, Publish);
        }
        catch (OperationCanceledException) { return ListMutationOutcome.OwnershipChanged; }
        return result.Success ? ListMutationOutcome.Applied : ListMutationOutcome.Rejected;
    }

    private async Task<bool> SaveOwnedListAsync(TaskListDto draft, Action<RowOpResult<TaskListDto>, bool> publish)
    {
        if (HasUncertainMutation) return false;
        var editorGeneration = _editorGeneration;
        if (!UsesItemPaging)
        {
            var scope = CaptureLocalListServices();
            var origin = CurrentEditorOwnership();
            var selection = _listSelectionGeneration;
            bool CurrentLocal() => !_catalogDisposed && origin == CurrentEditorOwnership()
                && editorGeneration == _editorGeneration;
            RowOpResult<TaskListDto> local;
            try
            {
                local = await Task.Run(() => scope.SaveList(draft));
                if (local.Success && local.Entity is null)
                    throw new InvalidOperationException("The local list save acknowledgment is incomplete.");
            }
            catch (Exception)
            {
                if (!CurrentLocal()) return false;
                SetMutationUncertain(true);
                StatusText = "The list change may have completed. Refresh and inspect the lists before making another change. Your draft has been kept.";
                return false;
            }
            if (!CurrentLocal()) return false;
            // Reconcile a committed list without moving focus away from a newer selection.
            publish(local, _listSelectionGeneration == selection || CurrentList?.Id == local.Entity?.Id);
            return local.Success;
        }
        var owner = CaptureCatalogOwner();
        var generation = _listSelectionGeneration;
        if (owner is null) return false;
        bool Current() => generation == _listSelectionGeneration && editorGeneration == _editorGeneration
            && IsListReadOwnerCurrent(owner.Account, owner.WorkspaceId);
        RowOpResult<TaskListDto> result;
        try
        {
            if (_itemPageReader is not IClientListMutationService writer)
                throw new InvalidOperationException("The cloud list writer is unavailable.");
            var saved = await writer.SaveListAsync(owner.WorkspaceId, draft, owner.Account, _catalogLifetime.Token);
            result = new(saved) { Success = true };
        }
        catch (KanbanApiException ex) when (ex.StatusCode is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout)
        {
            result = new(default!) { Success = false, ErrorCode = ex.Feature ?? ex.Code, ErrorMessage = ex.Message };
        }
        catch (Exception)
        {
            if (!Current()) return false;
            SetMutationUncertain(true);
            StatusText = "The list change may have completed. Refresh and inspect the lists before making another change. Your draft has been kept.";
            return false;
        }
        if (!Current()) return false;
        try
        {
            _pageSession!.CommitAccountState(owner.Account.AccountId!.Value, owner.Account.AuthenticationGeneration, () =>
            {
                if (!Current()) throw new OperationCanceledException();
                publish(result, true);
            });
            return result.Success;
        }
        catch (OperationCanceledException) { return false; }
    }
}

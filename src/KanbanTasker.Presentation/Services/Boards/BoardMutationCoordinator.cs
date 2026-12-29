using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.Presentation.Services;

/// <summary>Prevents overlapping or blindly repeated writes after an uncertain acknowledgement.</summary>
public sealed class BoardMutationCoordinator
{
    private readonly HashSet<(int Workspace, ClientBillingAccountContext? Account, bool Cloud)> _uncertain = [];
    private bool _busy;

    public Task<RowOpResult<BoardDto>> SaveAsync(OwnedBoardMutation owner, BoardDto board) =>
        RunAsync(owner, () => owner.SaveAsync(board), message => new(board) { ErrorMessage = message });

    public Task<RowOpResult> DeleteAsync(OwnedBoardMutation owner, int boardId) =>
        RunAsync(owner, () => owner.DeleteAsync(boardId), message => new() { ErrorMessage = message });

    private async Task<T> RunAsync<T>(OwnedBoardMutation owner, Func<Task<T>> operation, Func<string, T> rejected) where T : RowOpResult
    {
        var key = (owner.WorkspaceId, owner.Account, owner.Cloud is not null);
        if (_uncertain.Contains(key) || _uncertain.Count >= 128)
            return rejected("A previous board change may have completed. Check your boards before reopening this view to make another change.");
        if (_busy) return rejected("Another board change is still in progress.");
        _busy = true;
        try { return await operation(); }
        catch (KanbanApiException exception) when (exception.StatusCode is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout)
        {
            var result = rejected(exception.Message);
            result.ErrorCode = exception.Feature ?? exception.Code;
            return result;
        }
        catch (Exception)
        {
            _uncertain.Add(key);
            return rejected("The board change may have completed. Refresh and inspect your boards before reopening this view to try again.");
        }
        finally { _busy = false; }
    }
}

using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardsDiscoveryPagingTests
{
    [Fact]
    public async Task DetailEditorHydratesSummaryWithoutLosingItsMutationOwner()
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var board = Assert.Single(model.BoardList);
        source.Mutation = (method, args) =>
        {
            var draft = Assert.IsType<BoardDto>(args![1]);
            Assert.Equal("Changed", draft.Name);
            Assert.Equal("Draft notes", draft.Notes);
            return Task.FromResult(draft);
        };
        Assert.True(await board.SaveBoardDetailsAsync("Changed", "Draft notes"));
        Assert.Equal("Changed", board.Board.Name);
        Assert.True(board.Board.HasCompleteDetails);
    }

    [Fact]
    public async Task DeleteRetainsBoardUntilAcknowledgementAndNeverRemovesItOnFailure()
    {
        using var model = Create(out var source, out _);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var board = Assert.Single(model.BoardList);
        var pending = new TaskCompletionSource();
        source.Mutation = (method, args) =>
        {
            Assert.Equal("DeleteOwnedBoardAsync", method.Name);
            Assert.Equal(new ClientBillingAccountContext(7, 1), args![2]);
            return pending.Task;
        };
        var operation = model.DeleteBoardAsync(board);
        Assert.Contains(board, model.BoardList);
        pending.SetException(new HttpRequestException("Lost acknowledgement"));
        await operation;
        Assert.Contains(board, model.BoardList);
        Assert.Contains("may have completed", model.StatusText);
    }

    [Fact]
    public async Task UnknownCreateCannotBeBlindlyRepeatedAndReplacementOwnerNeverReceivesOldBoard()
    {
        using var model = Create(out var source, out var session);
        var pending = new TaskCompletionSource<BoardDto>();
        var calls = 0;
        source.Mutation = (method, args) => { calls++; return pending.Task; };
        var create = model.CreateBoardAsync("First", "Draft");
        session.Generation++;
        pending.SetException(new HttpRequestException("Lost acknowledgement"));
        Assert.Null(await create);
        Assert.Empty(model.BoardList);
        session.Generation--;
        Assert.Null(await model.CreateBoardAsync("First", "Draft"));
        Assert.Equal(1, calls);
        Assert.Contains("previous board change", model.StatusText);
    }

    [Fact]
    public async Task SameIdReplacementCannotReceiveLateBoardEdit()
    {
        using var model = Create(out var source, out var session);
        await ((IAsyncRelayCommand)model.LoadedCommand).ExecuteAsync(null);
        var board = Assert.Single(model.BoardList);
        var pending = new TaskCompletionSource<BoardDto>();
        source.Mutation = (method, args) => pending.Task;
        var update = model.UpdateBoardDetailsAsync(board, "Edited", "Notes");
        session.Generation++;
        pending.SetResult(new() { Id = board.Board.ID, WorkspaceId = 11, Name = "Edited", Notes = "Notes" });
        Assert.False(await update);
        Assert.NotEqual("Edited", board.Board.Name);
    }
}

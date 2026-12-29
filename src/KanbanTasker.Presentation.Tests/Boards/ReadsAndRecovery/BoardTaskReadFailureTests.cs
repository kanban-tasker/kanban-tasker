using System.Net;
using System.Text.Json;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardTaskReadFailureTests
{
    private const string Sensitive = "private-account-token https://private.example/?cursor=secret";

    [Theory]
    [InlineData("transport", BoardTaskReadFailureCategory.Transport, null)]
    [InlineData("sdkTransport", BoardTaskReadFailureCategory.Transport, null)]
    [InlineData("timeout", BoardTaskReadFailureCategory.Transport, null)]
    [InlineData("validation", BoardTaskReadFailureCategory.Validation, null)]
    [InlineData("unexpected", BoardTaskReadFailureCategory.Unexpected, null)]
    [InlineData("revision", BoardTaskReadFailureCategory.RevisionChanged, 409)]
    [InlineData("api401", BoardTaskReadFailureCategory.Api, 401)]
    [InlineData("api403", BoardTaskReadFailureCategory.Api, 403)]
    [InlineData("api429", BoardTaskReadFailureCategory.Api, 429)]
    [InlineData("api503", BoardTaskReadFailureCategory.Api, 503)]
    [InlineData("apiUnknown", BoardTaskReadFailureCategory.Api, null)]
    public async Task FailureReportsOnlyAllowlistedMetadata(string error, BoardTaskReadFailureCategory category, int? status)
    {
        Exception exception = error switch
        {
            "transport" => new HttpRequestException(Sensitive),
            "sdkTransport" => new KanbanApiUnavailableException(Sensitive, new HttpRequestException(Sensitive)),
            "timeout" => new TimeoutException(Sensitive),
            "validation" => new InvalidOperationException(Sensitive),
            "unexpected" => new Exception(Sensitive),
            "revision" => new KanbanApiException(HttpStatusCode.Conflict, Sensitive, "paging_collection_changed"),
            "api401" => new KanbanApiException(HttpStatusCode.Unauthorized, Sensitive, Sensitive),
            "api403" => new KanbanApiException(HttpStatusCode.Forbidden, Sensitive, Sensitive),
            "api429" => new KanbanApiException(HttpStatusCode.TooManyRequests, Sensitive, Sensitive),
            "api503" => new KanbanApiException(HttpStatusCode.ServiceUnavailable, Sensitive, Sensitive),
            _ => new KanbanApiException((HttpStatusCode)599, Sensitive, Sensitive)
        };
        var failures = new List<BoardTaskReadFailure>();
        using var window = new BoardTaskWindowCollection();
        window.ReadFailed += (_, failure) => failures.Add(failure);
        window.Reset((_, _) => Task.FromException<PageDto<TaskSummaryDto>>(exception), () => true, () => null);
        await window.LoadMoreAsync();
        var failure = Assert.Single(failures);
        Assert.Equal(BoardTaskReadOperation.Initial, failure.Operation);
        Assert.Equal(category, failure.Category);
        Assert.Equal(status, failure.StatusCode is { } value ? (int)value : (int?)null);
        Assert.Equal(["Category", "Operation", "StatusCode"], typeof(BoardTaskReadFailure).GetProperties().Select(property => property.Name).Order());
        Assert.DoesNotContain(Sensitive, JsonSerializer.Serialize(failure));
        Assert.DoesNotContain(Sensitive, failure.ToString());
        Assert.True(window.HasError);
    }

    [Theory]
    [InlineData(BoardTaskReadOperation.Refresh)]
    [InlineData(BoardTaskReadOperation.Forward)]
    [InlineData(BoardTaskReadOperation.Backward)]
    public async Task SubsequentReadsReportOperationWithoutCursorOrRows(BoardTaskReadOperation operation)
    {
        var fail = false;
        using var window = new BoardTaskWindowCollection();
        var failures = new List<BoardTaskReadFailure>();
        window.ReadFailed += (_, failure) => failures.Add(failure);
        window.Reset((_, _) => fail
            ? Task.FromException<PageDto<TaskSummaryDto>>(new HttpRequestException(Sensitive))
            : Task.FromResult(new PageDto<TaskSummaryDto>([Row(987)], Sensitive, "v1", 1000, IsAnchoredWindow: true)),
            () => true, () => null, origin: 987);
        await window.LoadMoreAsync();
        fail = true;
        if (operation == BoardTaskReadOperation.Refresh) await window.RefreshAsync();
        else if (operation == BoardTaskReadOperation.Backward) await window.LoadPreviousAsync();
        else await window.LoadMoreAsync();
        var failure = Assert.Single(failures);
        Assert.Equal(operation, failure.Operation);
        Assert.DoesNotContain(Sensitive, JsonSerializer.Serialize(failure));
        Assert.DoesNotContain("987", JsonSerializer.Serialize(failure));
        Assert.Single(window.Items);
        Assert.Equal("Kanban Tasker could not reach the cloud service. Check your connection and try again.", window.Error);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("owner")]
    [InlineData("reset")]
    [InlineData("dispose")]
    public async Task CancelledOrStaleFailuresNeverEmit(string transition)
    {
        var held = new TaskCompletionSource<PageDto<TaskSummaryDto>>();
        var owner = true;
        using var window = new BoardTaskWindowCollection();
        var failures = new List<BoardTaskReadFailure>();
        window.ReadFailed += (_, failure) => failures.Add(failure);
        window.Reset((_, _) => held.Task, () => owner, () => null);
        var read = window.LoadMoreAsync();
        if (transition == "owner") owner = false;
        else if (transition == "reset") window.Reset((_, _) => held.Task, () => true, () => null);
        else if (transition == "dispose") window.Dispose();
        else window.CancelPendingRead();
        held.SetException(new HttpRequestException(Sensitive));
        await read;
        Assert.Empty(failures);
        Assert.Empty(window.Items);
    }

    [Fact]
    public async Task UnrequestedCancellationDoesNotEmitDiagnosticOrChangeExistingFeedback()
    {
        using var window = new BoardTaskWindowCollection();
        var failures = new List<BoardTaskReadFailure>();
        window.ReadFailed += (_, failure) => failures.Add(failure);
        window.Reset((_, _) => Task.FromException<PageDto<TaskSummaryDto>>(new OperationCanceledException(Sensitive)),
            () => true, () => null);
        await window.LoadMoreAsync();
        Assert.Empty(failures);
        Assert.True(window.HasError);
    }

    [Fact]
    public async Task DuplicateServerRowsAreDiagnosedWithoutPublishingInvalidRows()
    {
        using var window = new BoardTaskWindowCollection();
        BoardTaskReadFailure? failure = null;
        window.ReadFailed += (_, value) => failure = value;
        window.Reset((_, _) => Task.FromResult(new PageDto<TaskSummaryDto>([Row(987), Row(987)], null, "v1", 2)),
            () => true, () => null);
        await window.LoadMoreAsync();
        Assert.NotNull(failure);
        Assert.Equal(BoardTaskReadFailureCategory.Validation, failure.Category);
        Assert.Empty(window.Items);
    }

    [Fact]
    public async Task DiagnosticSubscriberCannotChangeTheExistingReadOutcome()
    {
        using var window = new BoardTaskWindowCollection();
        window.ReadFailed += (_, _) => throw new InvalidOperationException("diagnostic sink unavailable");
        window.Reset((_, _) => Task.FromException<PageDto<TaskSummaryDto>>(new HttpRequestException(Sensitive)),
            () => true, () => null);
        await window.LoadMoreAsync();
        Assert.Equal("Kanban Tasker could not reach the cloud service. Check your connection and try again.", window.Error);
        Assert.False(window.IsLoading);
        Assert.False(window.RequiresRefresh);
        Assert.True(window.CanLoadMore);
    }

    [Fact]
    public async Task CrossPageDuplicateReportsValidationAndKeepsOwnedRows()
    {
        using var window = new BoardTaskWindowCollection();
        var failures = new List<BoardTaskReadFailure>();
        window.ReadFailed += (_, failure) => failures.Add(failure);
        window.Reset((_, _) => Task.FromResult(new PageDto<TaskSummaryDto>([Row(987)], "next", "v1", 1000)),
            () => true, () => null);
        await window.LoadMoreAsync();
        await window.LoadMoreAsync();
        var failure = Assert.Single(failures);
        Assert.Equal(BoardTaskReadFailureCategory.Validation, failure.Category);
        Assert.Equal(BoardTaskReadOperation.Forward, failure.Operation);
        Assert.Single(window.Items);
        Assert.False(window.RequiresRefresh);
    }

    private static TaskSummaryDto Row(int id) => new(id, 7, Sensitive, Sensitive, Sensitive, id, "None", "", false, false,
        null, null, null, null, null, null, null, 0, 0, 0, 0, "None", "", 1, "", null, []);
}

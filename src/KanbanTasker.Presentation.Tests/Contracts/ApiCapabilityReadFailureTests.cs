using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ApiCapabilityReadFailureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CapabilityOutageBecomesRecoverablePageErrorAndRetryFetchesAgain(bool timeout)
    {
        var unavailable = true;
        var calls = 0;
        var logger = new RecordingLogger();
        using var http = CreateHttpClient(async (_, cancellation) =>
        {
            calls++;
            if (unavailable)
            {
                if (timeout)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
                }

                throw new HttpRequestException("Synthetic connection failure containing sensitive details.");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new PagingCapabilitiesDto(1, 50, 100, ["boards"]))
            };
        }, logger);
        var client = new KanbanApiClient(http);
        using var pages = new ReversibleTaskWindowCollection<BoardSummaryDto>(row => row.Id);
        pages.Reset(async (_, cancellation) =>
        {
            var capabilities = await client.GetPagingCapabilitiesAsync(cancellation, "synthetic-owner");
            Assert.NotNull(capabilities);
            return new PageDto<BoardSummaryDto>(
                [new(1, 1, "Retained board", string.Empty, DateTimeOffset.UnixEpoch, null, 0)], null, "revision", 1);
        }, () => true, () => null);

        await WaitForPageLoadAsync(pages);

        Assert.True(pages.HasError);
        Assert.False(pages.IsAccessDenied);
        Assert.False(pages.IsLoading);
        Assert.Empty(pages.Items);
        Assert.Contains("could not reach the cloud service", pages.Error);
        var warning = Assert.Single(logger.Warnings);
        Assert.Contains(timeout ? "Timeout" : "Connection", warning);
        Assert.DoesNotContain("synthetic-owner", warning);
        Assert.DoesNotContain("sensitive", warning);

        unavailable = false;
        await WaitForPageLoadAsync(pages);

        Assert.False(pages.HasError);
        Assert.True(pages.IsComplete);
        Assert.Equal(1, Assert.Single(pages.Items).Id);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task SupersededCapabilityReadRemainsCanceledWithoutOutageWarningOrStalePageError()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger();
        using var http = CreateHttpClient(async (_, cancellation) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }, logger);
        var client = new KanbanApiClient(http);
        using var pages = new ReversibleTaskWindowCollection<BoardSummaryDto>(row => row.Id);
        pages.Reset(async (_, cancellation) =>
        {
            await client.GetPagingCapabilitiesAsync(cancellation, "synthetic-owner");
            throw new InvalidOperationException("A canceled read must never publish.");
        }, () => true, () => null);

        var read = pages.LoadMoreAsync();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        pages.Clear();
        await read.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(pages.HasError);
        Assert.False(pages.IsLoading);
        Assert.Empty(pages.Items);
        Assert.Empty(logger.Warnings);
    }

    [Fact]
    public async Task UnexpectedTransportFailureStillPropagatesUnchanged()
    {
        var failure = new InvalidOperationException("Synthetic programming error.");
        using var http = CreateHttpClient((_, _) => Task.FromException<HttpResponseMessage>(failure), new());

        var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => http.GetAsync("api/v1/paging/capabilities"));

        Assert.Same(failure, actual);
        var send = typeof(ApiTimeoutHandler).GetMethod("SendAndCompleteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.NotNull(send.GetCustomAttribute<DebuggerDisableUserUnhandledExceptionsAttribute>());
        var authSend = typeof(AuthHeaderHandler).GetMethod("SendAndCompleteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.NotNull(authSend.GetCustomAttribute<DebuggerDisableUserUnhandledExceptionsAttribute>());
    }

    [Fact]
    public async Task PipelineCallerCancellationKeepsCanceledTaskAndOriginalToken()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        using var http = CreateHttpClient(async (_, token) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new(HttpStatusCode.OK);
        }, new());

        var read = http.GetAsync("api/v1/paging/capabilities", cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        cancellation.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(2)));

        Assert.True(read.IsCanceled);
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public async Task DiagnosticSinkFailureCannotReplaceTheUnavailableOutcome()
    {
        using var http = CreateHttpClient((_, _) => Task.FromException<HttpResponseMessage>(
            new HttpRequestException("Synthetic connection failure.")), new() { FailWrites = true });

        await Assert.ThrowsAsync<KanbanApiUnavailableException>(() => http.GetAsync("api/v1/paging/capabilities"));
    }

    private static async Task WaitForPageLoadAsync(ReversibleTaskWindowCollection<BoardSummaryDto> pages)
    {
        var load = pages.LoadMoreAsync();
        try
        {
            // This is a hang watchdog, not a latency assertion. The client timeout remains one second.
            await load.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (TimeoutException)
        {
            pages.Clear();
            await load.WaitAsync(TimeSpan.FromSeconds(30));
            throw;
        }
    }

    private static HttpClient CreateHttpClient(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> read,
        RecordingLogger logger) => new(new AuthHeaderHandler(new FixedTokenProvider())
        {
            InnerHandler = new ApiTimeoutHandler(Options.Create(new ApiClientOptions { TimeoutSeconds = 1 }), logger)
            {
                InnerHandler = new ReadHandler(read)
            }
        })
        {
            BaseAddress = new("https://kanban.test/")
        };

    private sealed class FixedTokenProvider : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>("synthetic-owner");
    }

    private sealed class ReadHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> read)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            read(request, cancellationToken);
    }

    private sealed class RecordingLogger : ILogger<ApiTimeoutHandler>
    {
        public List<string> Warnings { get; } = [];
        public bool FailWrites { get; init; }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (FailWrites)
            {
                throw new InvalidOperationException("Synthetic diagnostic sink failure.");
            }

            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}

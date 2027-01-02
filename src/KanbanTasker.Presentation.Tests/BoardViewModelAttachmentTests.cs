using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardViewModelAttachmentTests
{
    [Fact]
    public async Task FailedReadDrainsTheActiveBlockEvenWhenACancellationCallbackThrows()
    {
        var drain = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new UploadHandler(drain.Task, blocks: true);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://kanban.test/") };
        using var blob = new HttpClient(handler, disposeHandler: false);
        using var stream = new BrokenSource();
        var client = new KanbanApiClient(http, blob);
        var upload = client.UploadAttachmentAsync(17, 23, stream, "fixture.txt", "text/plain");
        try
        {
            await handler.Stopping.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(upload.IsCompleted);
            Assert.Equal(0, handler.CancelCount);
        }
        finally
        {
            drain.SetResult();
        }

        var failure = await Assert.ThrowsAsync<IOException>(() => upload.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Same(stream.Failure, failure);
        Assert.Equal(1, handler.CancelCount);
        Assert.Equal(0, handler.CompleteCount);
    }

    private sealed class BrokenSource() : MemoryStream(new byte[2])
    {
        public IOException Failure { get; } = new("Read failed");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == 0) return base.ReadAsync(buffer, cancellationToken);
            cancellationToken.Register(() => throw new InvalidOperationException("Cancellation callback failed"));
            throw Failure;
        }
    }

    [Fact]
    public async Task CompletedUploadRemainsSuccessfulAfterHttpContentDisposesSourceStream()
    {
        var sourcePath = Path.Combine(Path.GetTempPath(), $"kanban-upload-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(sourcePath, "synthetic attachment");
        var allowTransfer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var handler = new UploadHandler(allowTransfer.Task);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://kanban.test/") };
        using var blobHttp = new HttpClient(handler, disposeHandler: false);
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            WorkspaceId = 17,
            Tasks = [new TaskDto { Id = 23, BoardId = 7, Title = "Disposable task" }]
        });
        var client = new KanbanApiClient(http, blobHttp);
        var reader = OwnedBoardHttpFixture.Reader(client);
        var subject = new BoardViewModel(
            board, Stub<IBoardServices>(), Stub<IBoardReadService>(),
            Stub<ITaskServices>(), Stub<ITagServices>(),
            dataModeService: Stub<IWorkspaceDataModeService>(),
            apiClient: client);
        subject.CurrentTask = Assert.Single(board.Tasks);
        subject.ConfigureCloudPaging(reader, 17, new(7, 1), () => true, action => action());
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            subject.AddAttachmentFromFile(sourcePath);
            var upload = Assert.Single(subject.AttachmentUploadQueue);
            subject.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(subject.AttachmentStatus)
                    && !subject.AttachmentStatus.StartsWith("Queued ", StringComparison.Ordinal))
                {
                    finished.TrySetResult();
                }
            };
            allowTransfer.SetResult();
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.Equal("complete", upload.Status);
            Assert.Empty(upload.ErrorMessage);
            Assert.Equal("Attached fixture.txt.", subject.AttachmentStatus);
            Assert.Equal(42, Assert.Single(subject.CurrentTaskAttachments).Id);
            Assert.Empty(subject.AttachmentUploadQueue);
            Assert.Equal(1, handler.StartCount);
            Assert.Equal(1, handler.TransferCount);
            Assert.Equal(1, handler.CompleteCount);
            Assert.Equal(0, handler.CancelCount);
        }
        finally
        {
            allowTransfer.TrySetResult();
            File.Delete(sourcePath);
        }
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, Defaults>();

    private class Defaults : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_IsCloudMode") return true;
            var type = method?.ReturnType;
            return type is not null && type != typeof(void) && type.IsValueType
                ? Activator.CreateInstance(type)
                : null;
        }
    }

    private sealed class UploadHandler(Task allowTransfer, bool blocks = false) : HttpMessageHandler
    {
        public TaskCompletionSource Stopping { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int StartCount { get; private set; }
        public int TransferCount { get; private set; }
        public int CompleteCount { get; private set; }
        public int CancelCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var attachment = new TaskAttachmentDto
            {
                Id = 42, WorkspaceId = 17, TaskId = 23,
                FileName = "fixture.txt", SizeBytes = 20, IsCloudAttachment = true
            };
            if (path.EndsWith("/attachments/uploads", StringComparison.Ordinal))
            {
                StartCount++;
                return new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = JsonContent.Create(new AttachmentUploadSessionDto
                    {
                        Attachment = attachment,
                        UploadUrl = "https://blob.test/upload",
                        TransferMode = blocks ? "block" : "single",
                        BlockSizeBytes = 1,
                        BlockUploadConcurrency = 2
                    })
                };
            }
            if (request.RequestUri.Host == "blob.test")
            {
                try
                {
                    await allowTransfer.WaitAsync(cancellationToken);
                }
                catch (OperationCanceledException) when (blocks)
                {
                    Stopping.SetResult();
                    await allowTransfer;
                    throw;
                }
                Assert.Equal("synthetic attachment", await request.Content!.ReadAsStringAsync(cancellationToken));
                TransferCount++;
                return new HttpResponseMessage(HttpStatusCode.Created);
            }
            if (path.EndsWith("/complete", StringComparison.Ordinal))
            {
                CompleteCount++;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(attachment) };
            }
            if (path.EndsWith("/cancel", StringComparison.Ordinal))
            {
                CancelCount++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            throw new InvalidOperationException($"Unexpected synthetic upload request: {request.Method} {path}");
        }
    }
}

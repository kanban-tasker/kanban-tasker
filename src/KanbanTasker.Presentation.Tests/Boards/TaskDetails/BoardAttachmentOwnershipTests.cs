using System.Reflection;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    public interface IAttachmentMutationReader : IClientBoardPageReader, IClientBoardTaskSession { }
    public interface IAttachmentLocalServices : ITaskServices, IClientLocalTaskScopeFactory { }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedAttachmentCannotDispatchAfterLocalModeOrCloudOwnerChanges(bool cloud)
    {
        using var files = new AttachmentTestFiles();
        var current = true;
        var modeCloud = cloud;
        var dispatches = 0;
        var local = CreateProxy<ITaskServices>(_ => { dispatches++; throw new InvalidOperationException(); });
        var tasks = CreateProxy<IAttachmentLocalServices>(method => method.Name == nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace)
            ? local : throw new InvalidOperationException("Ambient task service must not dispatch."));
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? modeCloud : DefaultValue(method.ReturnType));
        var model = AttachmentModel(tasks, mode, files.Root);
        if (cloud)
        {
            var reader = CreateProxy<IAttachmentMutationReader>(_ => { dispatches++; throw new InvalidOperationException(); });
            model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
            // Explicit older-backend capability fallback still requires the owned cloud session.
            typeof(BoardViewModel).GetField("_usesTaskPages", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(model, false);
        }
        var upload = NewAttachmentUpload(files.Source);
        InvokeAttachment(model, "AddUploadDisplayItem", upload);
        current = false;
        modeCloud = !cloud;
        await (Task)InvokeAttachment(model, "UploadAttachmentFromFileAsync", upload)!;
        Assert.Equal(0, dispatches);
        Assert.Equal("canceled", upload.Status);
        Assert.Empty(model.CurrentTaskAttachments);
        Assert.True(File.Exists(files.Source));
        Assert.Empty(Directory.GetDirectories(files.Root));
    }

    [Fact]
    public async Task LocalAttachmentUsesCapturedServiceAndTargetWhenOwnerChangesDuringDispatch()
    {
        using var files = new AttachmentTestFiles();
        BoardViewModel model = null!;
        TaskAttachmentDto? sent = null;
        var cloud = false;
        var local = CreateProxy<ITaskServices>(method =>
        {
            Assert.Equal(nameof(ITaskServices.AddAttachment), method.Name);
            sent = Assert.IsType<TaskAttachmentDto>(TestProxy.CurrentArguments![0]);
            cloud = true;
            model.CurrentTask = new(new TaskDto { Id = 88, Title = "Replacement" });
            sent.Id = 4;
            return new RowOpResult<TaskAttachmentDto>(sent) { Success = true };
        });
        var captures = 0;
        var tasks = CreateProxy<IAttachmentLocalServices>(method =>
        {
            Assert.Equal(nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace), method.Name);
            Assert.Equal(11, TestProxy.CurrentArguments![0]);
            captures++;
            return local;
        });
        var mode = CreateProxy<IWorkspaceDataModeService>(method => method.Name == "get_IsCloudMode" ? cloud : DefaultValue(method.ReturnType));
        model = AttachmentModel(tasks, mode, files.Root);
        var upload = NewAttachmentUpload(files.Source);
        InvokeAttachment(model, "AddUploadDisplayItem", upload);
        await (Task)InvokeAttachment(model, "UploadAttachmentFromFileAsync", upload)!;
        Assert.Equal(1, captures);
        Assert.NotNull(sent);
        Assert.Equal(77, sent.TaskId);
        Assert.Equal(11, sent.WorkspaceId);
        Assert.Equal(upload.ClientUploadId, sent.ClientUploadId);
        Assert.Contains("77_Original", sent.StoragePath);
        Assert.True(File.Exists(sent.StoragePath));
        Assert.True(File.Exists(files.Source));
        Assert.Empty(model.CurrentTaskAttachments);
        Assert.DoesNotContain("Attached", model.AttachmentStatus);
    }

    [Fact]
    public async Task LegacyCloudAttachmentRetainsCapturedAccountAndRejectsLatePublication()
    {
        using var files = new AttachmentTestFiles();
        var model = AttachmentModel(CreateProxy<ITaskServices>(), null, files.Root);
        var current = true;
        var reply = new TaskCompletionSource<TaskAttachmentDto>();
        var reader = CreateProxy<IAttachmentMutationReader>(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.UploadOwnedAttachmentAsync), method.Name);
            Assert.Equal(11, TestProxy.CurrentArguments![0]);
            Assert.Equal(new ClientBillingAccountContext(7, 1), TestProxy.CurrentArguments![4]);
            Assert.Equal(77, Assert.IsType<BoardTaskAttachmentUpload>(TestProxy.CurrentArguments![1]).TaskId);
            return reply.Task;
        });
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
        typeof(BoardViewModel).GetField("_usesTaskPages", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(model, false);
        var upload = NewAttachmentUpload(files.Source);
        InvokeAttachment(model, "AddUploadDisplayItem", upload);
        var run = (Task)InvokeAttachment(model, "UploadAttachmentFromFileAsync", upload)!;
        current = false;
        model.CurrentTask = new(new TaskDto { Id = 77, Title = "Same ID, replacement owner" });
        reply.SetResult(new() { Id = 4, TaskId = 77, FileName = "fixture.txt" });
        await run;
        Assert.Empty(model.CurrentTaskAttachments);
        Assert.DoesNotContain("Attached", model.AttachmentStatus);
        Assert.True(File.Exists(files.Source));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AttachmentRemovalRequiresMetadataSuccessAndAnAppOwnedCopy(bool success, bool ownedCopy)
    {
        using var files = new AttachmentTestFiles();
        var path = files.Source;
        if (ownedCopy)
        {
            var folder = Path.Combine(files.Root, "77_Original", "Attachments");
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, Guid.NewGuid().ToString("N") + "_fixture.txt");
            File.Copy(files.Source, path);
        }
        var tasks = CreateProxy<ITaskServices>(method =>
        {
            Assert.Equal(nameof(ITaskServices.DeleteAttachment), method.Name);
            return new RowOpResult { Success = success, ErrorMessage = success ? null : "Rejected" };
        });
        var model = AttachmentModel(tasks, null, files.Root);
        var attachment = new TaskAttachmentDto { Id = 4, TaskId = 77, WorkspaceId = 11, FileName = "fixture.txt", StoragePath = path };
        InvokeAttachment(model, "AddAttachmentDisplayItem", attachment, false);
        await model.RemoveAttachmentAsync(attachment);
        Assert.Equal(!(success && ownedCopy), File.Exists(path));
        Assert.True(File.Exists(files.Source));
        Assert.Equal(success ? 0 : 1, model.CurrentTaskAttachments.Count);
        if (!success) Assert.Contains("Rejected", model.AttachmentStatus);
    }

    [Fact]
    public async Task CloudDownloadRejectsLateOwnerAndRemovesOnlyItsUniqueTemporaryCopy()
    {
        using var files = new AttachmentTestFiles();
        var model = AttachmentModel(CreateProxy<ITaskServices>(), null, files.Root);
        var current = true;
        string? writtenPath = null;
        var reader = CreateProxy<IAttachmentMutationReader>(method =>
        {
            Assert.Equal(nameof(IClientBoardTaskSession.DownloadOwnedAttachmentAsync), method.Name);
            Assert.Equal(new ClientBillingAccountContext(7, 1), TestProxy.CurrentArguments![5]);
            var target = Assert.IsType<FileStream>(TestProxy.CurrentArguments![3]);
            writtenPath = target.Name;
            target.WriteByte(42);
            current = false;
            return Task.CompletedTask;
        });
        model.ConfigureCloudPaging(reader, 11, new(7, 1), () => current, action => action());
        var opened = false;
        await (Task)InvokeAttachment(model, "DownloadOwnedAttachmentAsync",
            new TaskAttachmentDto { Id = 4, TaskId = 77, WorkspaceId = 11, FileName = "fixture.txt" },
            (Action<string>)(_ => opened = true))!;
        Assert.False(opened);
        Assert.NotNull(writtenPath);
        Assert.False(File.Exists(writtenPath));
        Assert.True(File.Exists(files.Source));
        Assert.DoesNotContain("Downloaded", model.AttachmentStatus);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task UncertainLocalAttachmentAcknowledgmentCannotBeBlindlySubmittedTwice(bool pendingDraft, bool missingSavedEntity)
    {
        using var files = new AttachmentTestFiles();
        var calls = 0;
        var tasks = CreateProxy<ITaskServices>(method =>
        {
            Assert.Equal(nameof(ITaskServices.AddAttachment), method.Name);
            calls++;
            if (missingSavedEntity) return new RowOpResult<TaskAttachmentDto>(null!) { Success = true };
            throw new IOException("Synthetic acknowledgment lost after persistence.");
        });
        var model = AttachmentModel(tasks, null, files.Root);
        if (pendingDraft)
        {
            model.CurrentTaskAttachments.Add(new() { StoragePath = files.Source });
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    (Task)InvokeAttachment(model, "SavePendingTaskDetailsAsync", [null!])!);
            }
            Assert.Single(model.CurrentTaskAttachments);
            Assert.Equal(0, model.CurrentTaskAttachments[0].Id);
        }
        else
        {
            var upload = NewAttachmentUpload(files.Source);
            InvokeAttachment(model, "AddUploadDisplayItem", upload);
            await (Task)InvokeAttachment(model, "UploadAttachmentFromFileAsync", upload)!;
            Assert.Equal("unknown", upload.Status);
            Assert.False(upload.CanRetry);
            Assert.True(upload.HasFailureText);
            model.RetryAttachmentUpload(upload);
            Assert.Equal("unknown", upload.Status);
            Assert.False(upload.IsBusy);
        }
        Assert.Equal(1, calls);
        Assert.True(File.Exists(files.Source));
        Assert.Single(Directory.GetFiles(files.Root, "*", SearchOption.AllDirectories), path => path != files.Source);
    }

    [Theory]
    [InlineData(false, 150, true)]
    [InlineData(false, 151, false)]
    [InlineData(true, 151, true)]
    public void AttachmentSelectionUsesTheServerPolicyForIndependentInstallations(bool independent, int mebibytes, bool allowed)
    {
        using var files = new AttachmentTestFiles();
        // Set the logical length only. Selecting a draft attachment must not read it into memory.
        using (var stream = File.OpenWrite(files.Source)) stream.SetLength(mebibytes * 1024L * 1024);
        var mode = CreateProxy<IWorkspaceDataModeService>(m => m.Name == "get_IsIndependentInstallation" && independent);
        var model = AttachmentModel(CreateProxy<ITaskServices>(), mode, files.Root);
        model.CurrentTask = new(new TaskDto { Id = 0, Title = "Draft" });
        model.AddAttachmentFromFile(files.Source);
        if (allowed)
            Assert.Equal(mebibytes * 1024L * 1024, Assert.Single(model.CurrentTaskAttachments).SizeBytes);
        else
            Assert.Contains("150 MB", model.AttachmentStatus);
    }

    private static BoardViewModel AttachmentModel(ITaskServices tasks, IWorkspaceDataModeService? mode, string root)
    {
        var paths = CreateProxy<ILocalDataPathService>(_ => root);
        var model = new BoardViewModel(SummaryBoard(), CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(),
            tasks, CreateProxy<ITagServices>(), dataModeService: mode, localDataPathService: paths);
        model.CurrentTask = new(new TaskDto { Id = 77, Title = "Original" });
        return model;
    }

    private static AttachmentUploadItemViewModel NewAttachmentUpload(string source) =>
        new(77, 11, "stable-upload", "fixture.txt", source, new FileInfo(source).Length, "text/plain");

    private static object? InvokeAttachment(BoardViewModel model, string method, params object[] arguments) =>
        typeof(BoardViewModel).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(model, arguments);

    private sealed class AttachmentTestFiles : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "kanban-attachment-owner-" + Guid.NewGuid().ToString("N"));
        public string Source => Path.Combine(Root, "fixture.txt");
        public AttachmentTestFiles() { Directory.CreateDirectory(Root); File.WriteAllText(Source, "Synthetic attachment fixture"); }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}

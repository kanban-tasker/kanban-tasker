using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspaceTagsLocalScopeTests
{
    [Theory]
    [InlineData("load", false)]
    [InlineData("load", true)]
    [InlineData("save", false)]
    [InlineData("save", true)]
    [InlineData("delete", false)]
    [InlineData("delete", true)]
    public async Task OldLocalCompletionCannotPublishIntoReplacementWorkspace(string operation, bool fails)
    {
        var service = new HeldCatalogService();
        var notifier = new RecordingNotifier();
        using var subject = new WorkspaceTagsViewModel(service, notifier);
        await subject.InitializeAsync(1, "First");
        subject.Select(subject.VisibleTags[0]);
        subject.DraftName = "Old write";
        service.HoldOperation = operation;
        service.Fails = fails;
        var held = Start(subject, operation);
        Assert.True(service.Started.Task.IsCompleted);

        await subject.InitializeAsync(2, "Second");
        subject.StartNew();
        subject.DraftName = "Keep new draft";
        service.Release.SetResult();
        await held;

        Assert.Equal(2, subject.WorkspaceId);
        Assert.Equal(2, Assert.Single(subject.VisibleTags).WorkspaceId);
        Assert.Equal("Keep new draft", subject.DraftName);
        Assert.Null(subject.SelectedTag);
        Assert.True(subject.IsDirty);
        Assert.False(subject.IsBusy);
        Assert.False(subject.HasError);
        Assert.False(subject.CanRetryLoad);
        Assert.Equal(!fails && operation != "load" ? new[] { 1 } : [], notifier.WorkspaceIds);
    }

    [Fact]
    public async Task HeldLocalRefreshDoesNotDiscardEditsMadeAfterReadStarted()
    {
        var service = new HeldCatalogService();
        using var subject = new WorkspaceTagsViewModel(service, new RecordingNotifier());
        await subject.InitializeAsync(1, "First");
        subject.Select(subject.VisibleTags[0]);
        service.HoldOperation = "load";
        var held = subject.LoadAsync();
        subject.DraftName = "Unsent rename";
        subject.DraftColorHex = "#123456";
        service.Release.SetResult();
        await held;

        Assert.Equal("Unsent rename", subject.DraftName);
        Assert.Equal("#123456", subject.DraftColorHex);
        Assert.True(subject.IsDirty);
        Assert.Equal(1, subject.SelectedTag?.Id);
    }

    private static async Task Start(WorkspaceTagsViewModel subject, string operation)
    {
        switch (operation)
        {
            case "load": await subject.LoadAsync(); break;
            case "save": await subject.SaveAsync(); break;
            case "delete": await subject.DeleteAsync(); break;
            default: throw new ArgumentOutOfRangeException(nameof(operation));
        }
    }

    private sealed class HeldCatalogService : IWorkspaceTagCatalogService
    {
        public string? HoldOperation { get; set; }
        public bool Fails { get; set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default)
        {
            await Hold("load", workspaceId);
            return [Tag(workspaceId)];
        }

        public async Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default)
        {
            await Hold("save", workspaceId);
            tag.Id = workspaceId;
            return tag;
        }

        public async Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default) =>
            await Hold("delete", workspaceId);

        private async Task Hold(string operation, int workspaceId)
        {
            if (workspaceId != 1 || HoldOperation != operation) return;
            Started.SetResult();
            await Release.Task;
            if (Fails) throw new IOException("Old operation failed.");
        }

        private static TaskTagDto Tag(int workspaceId) => new()
        {
            Id = workspaceId, WorkspaceId = workspaceId, Name = $"Workspace {workspaceId}", ColorHex = "#123456"
        };
    }

    private sealed class RecordingNotifier : IWorkspaceTagCatalogChangedNotifier
    {
        public event EventHandler<int>? CatalogChanged;
        public List<int> WorkspaceIds { get; } = [];
        public void NotifyChanged(int workspaceId)
        {
            WorkspaceIds.Add(workspaceId);
            CatalogChanged?.Invoke(this, workspaceId);
        }
    }
}

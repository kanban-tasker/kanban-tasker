using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class WorkspaceTagsViewModelTests
{
    [Fact]
    public async Task InitializeAndSearch_UsesWorkspaceScopedCatalog()
    {
        var service = new FakeCatalogService(
            new TaskTagDto { Id = 1, Name = "Backend", ColorHex = "#4F8EF7" },
            new TaskTagDto { Id = 2, Name = "Design", ColorHex = "#22C55E" });
        var subject = new WorkspaceTagsViewModel(service, new RecordingNotifier());

        await subject.InitializeAsync(42, "Product");
        subject.SearchText = "des";

        Assert.Equal(42, service.LastWorkspaceId);
        Assert.Single(subject.VisibleTags);
        Assert.Equal("Design", subject.VisibleTags[0].Name);
    }

    [Fact]
    public async Task NewTag_ValidatesDuplicateWithoutDiscardingDraft()
    {
        var service = new FakeCatalogService(
            new TaskTagDto { Id = 1, Name = "Backend", ColorHex = "#4F8EF7" });
        var subject = new WorkspaceTagsViewModel(service, new RecordingNotifier());
        await subject.InitializeAsync(7, "Workspace");
        subject.StartNew();
        subject.DraftName = " backend ";

        var saved = await subject.SaveAsync();

        Assert.Equal(WorkspaceTagSaveOutcome.Failed, saved);
        Assert.Equal(" backend ", subject.DraftName);
        Assert.Equal("A tag with this name already exists.", subject.ErrorMessage);
        Assert.Equal(0, service.SaveCalls);
    }

    [Fact]
    public async Task SaveAndDelete_NotifyOnlyOwningWorkspace()
    {
        var service = new FakeCatalogService();
        var notifier = new RecordingNotifier();
        var subject = new WorkspaceTagsViewModel(service, notifier);
        await subject.InitializeAsync(9, "Workspace");
        subject.StartNew();
        subject.DraftName = "Release";
        subject.DraftColorHex = "#EF4444";

        Assert.Equal(WorkspaceTagSaveOutcome.Created, await subject.SaveAsync());
        Assert.False(subject.IsDirty);
        Assert.Equal(new[] { 9 }, notifier.WorkspaceIds);

        subject.DraftName = "Release renamed";
        Assert.Equal(WorkspaceTagSaveOutcome.Updated, await subject.SaveAsync());
        Assert.Equal(new[] { 9, 9 }, notifier.WorkspaceIds);

        Assert.True(await subject.DeleteAsync());
        Assert.Equal(new[] { 9, 9, 9 }, notifier.WorkspaceIds);
        Assert.Empty(subject.VisibleTags);
    }

    [Fact]
    public async Task FailedSave_KeepsDraftAndSelection()
    {
        var service = new FakeCatalogService { SaveException = new InvalidOperationException("Cloud unavailable.") };
        var subject = new WorkspaceTagsViewModel(service, new RecordingNotifier());
        await subject.InitializeAsync(3, "Workspace");
        subject.StartNew();
        subject.DraftName = "Blocked";

        Assert.Equal(WorkspaceTagSaveOutcome.Failed, await subject.SaveAsync());
        Assert.Equal("Blocked", subject.DraftName);
        Assert.True(subject.HasSelection);
        Assert.True(subject.IsDirty);
        Assert.Equal("Cloud unavailable.", subject.ErrorMessage);
    }

    [Fact]
    public async Task EditorCopy_TracksCreateEditAndEmptyStates()
    {
        var existing = new TaskTagDto { Id = 1, Name = "Backend", ColorHex = "#4F8EF7" };
        var subject = new WorkspaceTagsViewModel(
            new FakeCatalogService(existing),
            new RecordingNotifier());
        await subject.InitializeAsync(3, "Workspace");

        subject.StartNew();
        Assert.True(subject.HasSelection);
        Assert.Equal("New tag", subject.EditorTitle);
        Assert.Contains("Create", subject.EditorDescription);

        subject.Select(existing);
        Assert.Equal("Edit tag", subject.EditorTitle);
        Assert.Contains("Rename", subject.EditorDescription);

        subject.ClearSelection();
        Assert.False(subject.HasSelection);
    }

    private sealed class FakeCatalogService(params TaskTagDto[] initial) : IWorkspaceTagCatalogService
    {
        private readonly List<TaskTagDto> _tags = [.. initial];
        private int _nextId = initial.Select(tag => tag.Id).DefaultIfEmpty().Max() + 1;

        public int LastWorkspaceId { get; private set; }
        public int SaveCalls { get; private set; }
        public Exception? SaveException { get; init; }

        public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default)
        {
            LastWorkspaceId = workspaceId;
            return Task.FromResult<IReadOnlyList<TaskTagDto>>([.. _tags]);
        }

        public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default)
        {
            LastWorkspaceId = workspaceId;
            SaveCalls++;
            if (SaveException != null)
            {
                throw SaveException;
            }

            tag.Id = tag.Id == 0 ? _nextId++ : tag.Id;
            tag.WorkspaceId = workspaceId;
            var index = _tags.FindIndex(existing => existing.Id == tag.Id);
            if (index >= 0)
            {
                _tags[index] = tag;
            }
            else
            {
                _tags.Add(tag);
            }

            return Task.FromResult(tag);
        }

        public Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default)
        {
            LastWorkspaceId = workspaceId;
            _tags.RemoveAll(tag => tag.Id == tagId);
            return Task.CompletedTask;
        }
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

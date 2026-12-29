using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class WorkspaceTagsPagingTests
{
    [Fact]
    public async Task SearchAndContinuationRemainServerOrderedAndPreserveEditorDraft()
    {
        var session = new Session
        {
            Read = (query, page) => Task.FromResult(new PageDto<TaskTagDto>(
                [Tag(page.Cursor is null ? 50 : 51, query.Length == 0 ? "Initial" : query)],
                page.Cursor is null ? "next" : null, "1", page.Cursor is null ? 101 : null))
        };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Unsent edit";
        model.SearchText = "beyond first page";
        Assert.Equal("beyond first page", Assert.Single(model.VisibleTags).Name);
        await model.LoadMoreAsync();
        Assert.Equal(2, model.VisibleTags.Count);
        Assert.Equal("2 of 101 matching tags", model.PageCountText);
        Assert.Equal("Unsent edit", model.DraftName);
        Assert.Equal(50, model.SelectedTag!.Id);
    }

    [Fact]
    public async Task DeniedContinuationClearsCatalogButPreservesDisabledDraft()
    {
        var session = new Session
        {
            Read = (_, page) => page.Cursor is null
                ? Task.FromResult(new PageDto<TaskTagDto>([Tag(1, "Tag")], "next", "1", 100))
                : Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"))
        };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Keep this";
        await model.LoadMoreAsync();
        Assert.Empty(model.VisibleTags);
        Assert.Equal("Keep this", model.DraftName);
        Assert.False(model.CanSave);
        Assert.False(model.CanDelete);
    }

    [Fact]
    public async Task ConfirmedSaveDoesNotBecomeFailedWhenCatalogRefreshFails()
    {
        var reads = 0;
        var session = new Session
        {
            Read = (_, _) => ++reads == 1 ? Task.FromResult(new PageDto<TaskTagDto>([], null, "1", 0))
                : Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Preparing"))
        };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.StartNew();
        model.DraftName = "Saved";
        Assert.Equal(WorkspaceTagSaveOutcome.Created, await model.SaveAsync());
        Assert.Equal(300, model.SelectedTag!.Id);
        Assert.False(model.IsDirty);
        Assert.True(model.HasError);
    }

    [Fact]
    public async Task LateMutationCannotSelectTagInReplacementScope()
    {
        var pending = new TaskCompletionSource<TaskTagDto>();
        var session = new Session { Save = _ => pending.Task };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.StartNew();
        model.DraftName = "Old";
        var saving = model.SaveAsync();
        model.Suspend();
        pending.SetResult(Tag(300, "Old"));
        Assert.Equal(WorkspaceTagSaveOutcome.Failed, await saving);
        Assert.Null(model.SelectedTag);
        Assert.Empty(model.VisibleTags);
        Assert.False(model.IsSaving);
    }

    [Fact]
    public async Task DeniedMutationClearsCachedCatalogAndDisablesPreservedDraft()
    {
        var session = new Session
        {
            Read = (_, _) => Task.FromResult(new PageDto<TaskTagDto>([Tag(1, "Visible")], null, "1", 1)),
            Save = _ => Task.FromException<TaskTagDto>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"))
        };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Unsent";
        Assert.Equal(WorkspaceTagSaveOutcome.Failed, await model.SaveAsync());
        Assert.Empty(model.VisibleTags);
        Assert.Equal("Unsent", model.DraftName);
        Assert.False(model.CanSave);
    }

    private static TaskTagDto Tag(int id, string name) => new() { Id = id, WorkspaceId = 7, Name = name, ColorHex = "#123456" };

    private sealed class Catalog(Session session) : IWorkspaceTagCatalogService, IClientTagCatalogSessionFactory
    {
        public Task<IClientTagCatalogSession?> OpenTagSessionAsync(int workspaceId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IClientTagCatalogSession?>(session);
        public Task<IReadOnlyList<TaskTagDto>> GetTagsAsync(int workspaceId, CancellationToken cancellationToken = default) => throw new InvalidOperationException("No legacy fallback");
        public Task<TaskTagDto> SaveTagAsync(int workspaceId, TaskTagDto tag, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteTagAsync(int workspaceId, int tagId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Session : IClientTagCatalogSession
    {
        public int WorkspaceId => 7;
        public bool IsCurrent { get; private set; } = true;
        public Func<string, PageRequest, Task<PageDto<TaskTagDto>>> Read { get; init; } =
            (_, _) => Task.FromResult(new PageDto<TaskTagDto>([], null, "1", 0));
        public Func<TaskTagDto, Task<TaskTagDto>> Save { get; init; } = tag => Task.FromResult(Tag(300, tag.Name));
        public Func<int, Task> Delete { get; init; } = _ => Task.CompletedTask;
        public Func<string, PageRequest, int?, int?, Task<PageDto<TaskTagDto>>>? WindowRead { get; init; }
        public Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken cancellationToken,
            int? anchorTagId = null, int? beforeTagId = null) => WindowRead?.Invoke(query, page, anchorTagId, beforeTagId) ?? Read(query, page);
        public Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken cancellationToken) => Save(tag);
        public Task DeleteAsync(int tagId, CancellationToken cancellationToken) => Delete(tagId);
        public void Dispose() => IsCurrent = false;
    }

    private sealed class Notifier : IWorkspaceTagCatalogChangedNotifier
    {
        public event EventHandler<int>? CatalogChanged;
        public void NotifyChanged(int workspaceId) => CatalogChanged?.Invoke(this, workspaceId);
    }
}

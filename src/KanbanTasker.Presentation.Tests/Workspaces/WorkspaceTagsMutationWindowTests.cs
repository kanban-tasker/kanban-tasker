using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class WorkspaceTagsPagingTests
{
    [Fact]
    public async Task AcknowledgedSaveAdvancesBaselineWithoutReplacingNewerNameAndColor()
    {
        var held = new TaskCompletionSource<TaskTagDto>();
        var writes = 0;
        var session = new Session { Save = _ => { writes++; return held.Task; } };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.StartNew();
        model.DraftName = "Submitted";
        var saving = model.SaveAsync();
        model.DraftName = "Newer name";
        model.DraftColorHex = "#ABCDEF";
        var intent = model.EditorGeneration;
        held.SetResult(Tag(300, "Submitted"));
        Assert.Equal(WorkspaceTagSaveOutcome.Created, await saving);
        Assert.Equal(1, writes);
        Assert.Equal(300, model.SelectedTag!.Id);
        Assert.Equal("Newer name", model.DraftName);
        Assert.Equal("#ABCDEF", model.DraftColorHex);
        Assert.Equal(intent, model.EditorGeneration);
        Assert.True(model.IsDirty);
        Assert.True(model.CanSave);
        model.DiscardChanges();
        Assert.Equal("Submitted", model.DraftName);
        Assert.Equal("#123456", model.DraftColorHex);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgedSaveCannotReplaceAnotherEditor(bool startNew)
    {
        var held = new TaskCompletionSource<TaskTagDto>();
        var session = new Session { Save = _ => held.Task };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(Tag(1, "Submitted"));
        var saving = model.SaveAsync();
        if (startNew) model.StartNew(); else model.Select(Tag(2, "Other"));
        model.DraftName = "Other draft";
        held.SetResult(Tag(1, "Submitted"));
        Assert.Equal(WorkspaceTagSaveOutcome.Updated, await saving);
        Assert.Equal(startNew ? null : (int?)2, model.SelectedTag?.Id);
        Assert.Equal("Other draft", model.DraftName);
        Assert.True(model.IsDirty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgedDeleteCannotDiscardAnotherEditor(bool startNew)
    {
        var held = new TaskCompletionSource();
        var deleted = 0;
        var session = new Session { Delete = id => { deleted = id; return held.Task; } };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(Tag(1, "Deleted"));
        var deleting = model.DeleteAsync();
        if (startNew) model.StartNew(); else model.Select(Tag(2, "Other"));
        model.DraftName = "Other draft";
        held.SetResult();
        Assert.True(await deleting);
        Assert.Equal(1, deleted);
        Assert.Equal(startNew ? null : (int?)2, model.SelectedTag?.Id);
        Assert.Equal("Other draft", model.DraftName);
        Assert.True(model.CanSave);
    }

    [Fact]
    public async Task NewerDraftOnDeletedTagBecomesNewRatherThanUpdatingDeletedIdentity()
    {
        var held = new TaskCompletionSource();
        var session = new Session { Delete = _ => held.Task };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(Tag(1, "Deleted"));
        var deleting = model.DeleteAsync();
        model.DraftName = "Keep this newer draft";
        model.DraftColorHex = "#ABCDEF";
        held.SetResult();
        Assert.True(await deleting);
        Assert.Null(model.SelectedTag);
        Assert.Equal("New tag", model.EditorTitle);
        Assert.Equal("Keep this newer draft", model.DraftName);
        Assert.Equal("#ABCDEF", model.DraftColorHex);
        Assert.True(model.CanSave);
        Assert.False(model.CanDelete);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcknowledgedMutationRetiresVisibleAnchorBeforeCatalogRefresh(bool delete)
    {
        var mutated = false;
        var missingReads = 0;
        var session = new Session
        {
            WindowRead = (_, page, anchor, before) =>
            {
                if (mutated && (anchor == 1 || before == 1))
                {
                    missingReads++;
                    return Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.NotFound, "Missing"));
                }
                return Task.FromResult(new PageDto<TaskTagDto>(mutated ? [Tag(2, "Second")] : [Tag(1, "First"), Tag(2, "Second")],
                    null, mutated ? "v2" : "v1", mutated ? 1 : 2, IsAnchoredWindow: anchor.HasValue || before.HasValue));
            },
            Save = tag => { mutated = true; return Task.FromResult(Tag(tag.Id, tag.Name)); },
            Delete = _ => { mutated = true; return Task.CompletedTask; }
        };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.CaptureTagAnchor(1);
        if (delete) Assert.True(await model.DeleteAsync());
        else { model.DraftName = "Renamed outside query"; Assert.Equal(WorkspaceTagSaveOutcome.Updated, await model.SaveAsync()); }
        Assert.Equal(0, missingReads);
        Assert.Equal(2, model.VisibleTagId);
        Assert.Equal(2, Assert.Single(model.VisibleTags).Id);
        Assert.False(model.HasError);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(503)]
    public async Task MissingAnchorRebasesOnlyAfterSameQueryAuthorityIsConfirmed(int proofStatus)
    {
        var changed = false;
        var reads = 0;
        var status = proofStatus;
        var session = new Session { WindowRead = (_, page, anchor, before) =>
        {
            reads++;
            if (changed && (anchor == 1 || before == 1))
                return Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.NotFound, "Missing"));
            if (changed && status != 200)
                return Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException((HttpStatusCode)status, "Proof failed"));
            return Task.FromResult(new PageDto<TaskTagDto>([Tag(changed ? 2 : 1, "Owned")], null, changed ? "v2" : "v1", 1));
        } };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Keep draft";
        model.CaptureTagAnchor(1);
        changed = true;
        await model.LoadAsync();
        Assert.Equal(proofStatus == 200 ? 4 : 3, reads);
        Assert.Equal("Keep draft", model.DraftName);
        if (proofStatus != 200)
        {
            Assert.Empty(model.VisibleTags);
            Assert.False(model.CanSave);
            Assert.False(model.CanDelete);
            Assert.False(model.CanLoadMore);
            Assert.True(model.HasError);
            status = 200;
            await model.LoadAsync();
            Assert.Equal(2, Assert.Single(model.VisibleTags).Id);
            Assert.True(model.CanSave);
            Assert.False(model.HasError);
        }
        else
        {
            Assert.Equal(2, Assert.Single(model.VisibleTags).Id);
            Assert.True(model.CanSave);
            Assert.False(model.HasError);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task MalformedSuccessfulAnchorProofCannotReenableTheEditor(int invalid)
    {
        var changed = false;
        var valid = new PageDto<TaskTagDto>([Tag(2, "Owned")], null, "v2", 1);
        var malformed = invalid switch
        {
            0 => valid with { CollectionVersion = "" },
            1 => valid with { TotalCount = null },
            2 => valid with { Items = [Tag(2, "Owned"), Tag(2, "Duplicate")], TotalCount = 2 },
            3 => valid with { Items = [Tag(0, "Invalid")] },
            4 => valid with { Items = Enumerable.Range(1, 51).Select(id => Tag(id, "Owned")).ToArray(), TotalCount = 51 },
            _ => valid with { Items = [], NextCursor = "invalid" }
        };
        var session = new Session { WindowRead = (_, _, anchor, _) => !changed
            ? Task.FromResult(new PageDto<TaskTagDto>([Tag(1, "Original")], null, "v1", 1))
            : anchor.HasValue ? Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.NotFound, "Missing"))
            : Task.FromResult(malformed) };
        using var model = new WorkspaceTagsViewModel(new Catalog(session), new Notifier());
        await model.InitializeAsync(7, "Workspace");
        model.Select(model.VisibleTags[0]);
        model.DraftName = "Keep draft";
        model.CaptureTagAnchor(1);
        changed = true;
        await model.LoadAsync();
        Assert.Empty(model.VisibleTags);
        Assert.Equal("Keep draft", model.DraftName);
        Assert.False(model.CanSave);
        Assert.True(model.CanRetryLoad);
    }
}

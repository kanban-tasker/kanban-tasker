using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class TagPickerStateTests
{
    [Fact]
    public async Task OffPageSelectedColorsAreCompleteWithoutEnumeratingDiscovery()
    {
        using var state = new TagPickerState();
        var owner = new Session
        {
            Selection = (_, _) => Task.FromResult(new TagSelectionDto("v1", [new("Far", Tag(300, "Far", "#112233")), new("Unknown", null)])),
            Page = (_, page, _) => Task.FromResult(new PageDto<TaskTagDto>([Tag(page.Cursor is null ? 1 : 2)], page.Cursor is null ? "next" : null, "v1", page.Cursor is null ? 500 : null))
        };
        state.SetSelection(["Far", "Unknown"]);
        await state.RefreshAsync(owner, "");
        Assert.True(state.IsReady);
        Assert.Equal(1, owner.PageReads);
        Assert.Equal("#112233", state.SelectedTags.Single(tag => tag.Name == "Far").ColorHex);
        Assert.Equal(0, state.SelectedTags.Single(tag => tag.Name == "Unknown").Id);
        await state.LoadMoreAsync();
        Assert.Equal(2, owner.PageReads);
        Assert.Equal(2, state.SelectedTags.Count);
        Assert.Equal("2 of 500 matching tags", state.CountText);
    }

    [Fact]
    public async Task SearchUsesServerWindowAndPreservesOffPageSelection()
    {
        using var state = new TagPickerState();
        var owner = new Session
        {
            Selection = (_, _) => Task.FromResult(new TagSelectionDto("v1", [new("Far", Tag(300, "Far"))])),
            Page = (query, _, _) => Task.FromResult(new PageDto<TaskTagDto>([Tag(700, query)], null, "v1", 1))
        };
        state.SetSelection(["Far"]);
        await state.RefreshAsync(owner, "needle beyond page one");
        Assert.Equal("needle beyond page one", Assert.Single(state.Pages.Items).Name);
        Assert.Equal("Far", Assert.Single(state.SelectedTags).Name);
        state.Select(state.Pages.Items[0], true);
        Assert.Equal(2, state.SelectedNames.Count);
    }

    [Fact]
    public async Task RevisionMismatchRequiresExplicitRefreshWithoutPublishingDiscovery()
    {
        using var state = new TagPickerState();
        await state.RefreshAsync(new Session
        {
            Page = (_, _, _) => Task.FromResult(new PageDto<TaskTagDto>([Tag(1)], null, "v2", 1))
        }, "");
        Assert.False(state.IsReady);
        Assert.False(state.CanLoadMore);
        Assert.Empty(state.Pages.Items);
        Assert.Contains("changed", state.Error);
    }

    [Fact]
    public async Task DeniedContinuationClearsResolvedColorsButPreservesUnsentNames()
    {
        using var state = new TagPickerState();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(new Session
        {
            Selection = (_, _) => Task.FromResult(new TagSelectionDto("v1", [new("Far", Tag(300, "Far"))])),
            Page = (_, page, _) => page.Cursor is null
                ? Task.FromResult(new PageDto<TaskTagDto>([Tag(1)], "next", "v1", 100))
                : Task.FromException<PageDto<TaskTagDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied"))
        }, "");
        await state.LoadMoreAsync();
        Assert.True(state.IsAccessDenied);
        Assert.False(state.IsReady);
        Assert.Empty(state.Pages.Items);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("Far", Assert.Single(state.SelectedNames));
    }

    [Fact]
    public async Task LateSelectionCannotReplaceNewQueryOrReadItsFirstPage()
    {
        using var state = new TagPickerState();
        var delayed = new TaskCompletionSource<TagSelectionDto>();
        var old = new Session { Selection = (_, _) => delayed.Task };
        var pending = state.RefreshAsync(old, "old");
        await state.RefreshAsync(new Session(), "new");
        delayed.SetResult(new("v1", []));
        await pending;
        Assert.Equal(0, old.PageReads);
        Assert.True(state.IsReady);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteOrForeignSelectionNeverEnablesApply(bool foreign)
    {
        using var state = new TagPickerState();
        state.SetSelection(["Far"]);
        var owner = new Session
        {
            Selection = (_, _) => Task.FromResult(new TagSelectionDto("v1", foreign
                ? [new("Far", new() { Id = 10, WorkspaceId = 999, Name = "Far" })] : []))
        };
        await state.RefreshAsync(owner, "");
        Assert.False(state.IsReady);
        Assert.Equal(0, owner.PageReads);
    }

    [Fact]
    public async Task PreparingFailureDoesNotReadOrClaimPartialCatalog()
    {
        using var state = new TagPickerState();
        var owner = new Session
        {
            Selection = (_, _) => Task.FromException<TagSelectionDto>(new KanbanApiException(HttpStatusCode.ServiceUnavailable, "Preparing"))
        };
        await state.RefreshAsync(owner, "");
        Assert.False(state.IsReady);
        Assert.Equal(0, owner.PageReads);
        Assert.Empty(state.Pages.Items);
    }

    [Fact]
    public async Task ApplyResolvesOffPageDraftBeforeCreatingAndRetainsReturnedColor()
    {
        using var state = new TagPickerState();
        var reads = 0;
        var saves = 0;
        await state.RefreshAsync(new Session
        {
            Selection = (_, _) => Task.FromResult(++reads == 1 ? new TagSelectionDto("v1", [])
                : new TagSelectionDto("v2", [new("Far", Tag(500, "Far", "#ABCDEF")), new("New", null)])),
            Save = (tag, _) => { saves++; return Task.FromResult(Tag(501, tag.Name)); }
        }, "");
        state.SetDraftSelection("Far", true);
        state.SetDraftSelection("New", true);
        Assert.True(await state.ApplyAsync());
        Assert.Equal(1, saves);
        Assert.Equal("#ABCDEF", state.SelectedTags.Single(tag => tag.Name == "Far").ColorHex);
    }

    [Fact]
    public async Task UncertainCreateRequiresReadOnlyRefreshBeforeAnotherApply()
    {
        using var state = new TagPickerState();
        var saves = 0;
        var owner = new Session
        {
            Selection = (names, _) => Task.FromResult(new TagSelectionDto("v1", names.Length == 0 ? [] : [new("New", null)])),
            Save = (_, _) => { saves++; return Task.FromException<TaskTagDto>(new HttpRequestException()); }
        };
        await state.RefreshAsync(owner, "");
        state.SetDraftSelection("New", true);
        Assert.False(await state.ApplyAsync());
        Assert.False(await state.ApplyAsync());
        Assert.Equal(1, saves);
        Assert.Equal("New", Assert.Single(state.SelectedNames));
    }

    [Fact]
    public async Task LostOwnerDuringApplyDoesNotPublishReturnedTag()
    {
        using var state = new TagPickerState();
        var delayed = new TaskCompletionSource<TaskTagDto>();
        var owner = new Session
        {
            Selection = (names, _) => Task.FromResult(new TagSelectionDto("v1", names.Length == 0 ? [] : [new("New", null)])),
            Save = (_, _) => delayed.Task
        };
        await state.RefreshAsync(owner, "");
        state.SetDraftSelection("New", true);
        var pending = state.ApplyAsync();
        owner.IsCurrent = false;
        delayed.SetResult(Tag(501, "New"));
        Assert.False(await pending);
        Assert.Empty(state.SelectedTags);
        Assert.Equal("New", Assert.Single(state.SelectedNames));
        Assert.Empty(state.Pages.Items);
    }

    [Fact]
    public async Task ConfirmedSelectionSurvivesDialogStateDisposal()
    {
        var state = new TagPickerState();
        state.SetSelection(["Far"]);
        await state.RefreshAsync(new Session
        {
            Selection = (_, _) => Task.FromResult(new TagSelectionDto("v1", [new("Far", Tag(300, "Far", "#112233"))]))
        }, "");
        Assert.True(await state.ApplyAsync());
        var result = state.CaptureConfirmedSelection();
        state.Dispose();
        Assert.Equal("Far", Assert.Single(result.Names));
        Assert.Equal("#112233", Assert.Single(result.Tags).ColorHex);
    }

    private static TaskTagDto Tag(int id, string? name = null, string color = "#123456") =>
        new() { Id = id, WorkspaceId = 1, Name = name ?? $"Tag {id}", ColorHex = color };

    private sealed class Session : IClientTagCatalogSession
    {
        public int WorkspaceId => 1;
        public bool IsCurrent { get; set; } = true;
        public int PageReads { get; private set; }
        public Func<string, CancellationToken, Task<TagSelectionDto>> Selection { get; init; } =
            (_, _) => Task.FromResult(new TagSelectionDto("v1", []));
        public Func<string, PageRequest, CancellationToken, Task<PageDto<TaskTagDto>>> Page { get; init; } =
            (_, _, _) => Task.FromResult(new PageDto<TaskTagDto>([], null, "v1", 0));
        public Func<TaskTagDto, CancellationToken, Task<TaskTagDto>> Save { get; init; } =
            (_, _) => throw new NotSupportedException();
        public Task<PageDto<TaskTagDto>> ReadPageAsync(string query, PageRequest page, CancellationToken cancellationToken,
            int? anchorTagId = null, int? beforeTagId = null)
        { PageReads++; return Page(query, page, cancellationToken); }
        public Task<TagSelectionDto> ReadSelectionAsync(string names, CancellationToken cancellationToken) => Selection(names, cancellationToken);
        public Task<TaskTagDto> SaveAsync(TaskTagDto tag, CancellationToken cancellationToken) => Save(tag, cancellationToken);
        public Task DeleteAsync(int tagId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void Dispose() => IsCurrent = false;
    }
}

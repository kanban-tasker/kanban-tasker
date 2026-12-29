using System.Net;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Paging;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class ConfiguredColumnPickerTests
{
    [Fact]
    public async Task MissingPreferredSelectionUsesAuthoritativeDefaultNotFirstFilteredRow()
    {
        var picker = new ConfiguredColumnPicker();
        await picker.ResetAsync("alpha", "removed",
            (_, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>([new(2, 1, "Alpha", 1)], null, "v1", 1)),
            (_, _) => Task.FromResult(new ConfiguredColumnSelectionDto(null, "Zeta", "v1")), () => true);
        Assert.Equal("Zeta", picker.SelectedName);
        Assert.Equal(["Zeta", "Alpha"], picker.Names);
        Assert.Equal(1, picker.Pages.TotalCount);
    }

    [Fact]
    public async Task ExactOffPageSelectionSurvivesBoundedDiscoveryAndLoadMore()
    {
        var picker = new ConfiguredColumnPicker();
        var reads = new List<PageRequest>();
        await picker.ResetAsync("", "Far", (_, page, _) =>
        {
            reads.Add(page);
            return Task.FromResult(page.Cursor is null
                ? new PageDto<ConfiguredColumnDto>([Row(1, "First")], "next", "v1", 200)
                : new PageDto<ConfiguredColumnDto>([Row(2, "Second")], null, "v1"));
        }, (_, _) => Task.FromResult(new ConfiguredColumnSelectionDto(Row(200, "Far"), "First", "v1")), () => true);
        Assert.Equal("Far", picker.SelectedName);
        Assert.Equal(["Far", "First"], picker.Names);
        Assert.Single(reads);
        await picker.LoadMoreAsync();
        Assert.Equal(["Far", "First", "Second"], picker.Names);
        Assert.Equal("2 of 200 matching columns", picker.CountText);
    }

    [Fact]
    public async Task SelectionAndPageRevisionMismatchCannotPublishOrEnableDestination()
    {
        var picker = new ConfiguredColumnPicker();
        await picker.ResetAsync("", null, (_, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>([Row(1, "Changed")], null, "v2", 1)),
            (_, _) => Task.FromResult(new ConfiguredColumnSelectionDto(Row(2, "Old"), "Old", "v1")), () => true);
        Assert.Empty(picker.Names);
        Assert.Null(picker.SelectedName);
        Assert.False(picker.CanLoadMore);
        Assert.Contains("changed", picker.Error);
    }

    [Fact]
    public async Task AccessDeniedContinuationClearsPinnedSelectionAsWellAsRows()
    {
        var picker = new ConfiguredColumnPicker();
        await picker.ResetAsync("", null, (_, page, _) => page.Cursor is null
                ? Task.FromResult(new PageDto<ConfiguredColumnDto>([Row(1, "Open")], "next", "v1", 200))
                : Task.FromException<PageDto<ConfiguredColumnDto>>(new KanbanApiException(HttpStatusCode.Forbidden, "Denied")),
            (_, _) => Task.FromResult(new ConfiguredColumnSelectionDto(Row(1, "Open"), "Open", "v1")), () => true);
        await picker.LoadMoreAsync();
        Assert.Empty(picker.Names);
        Assert.Null(picker.SelectedName);
        Assert.False(picker.CanLoadMore);
    }

    [Fact]
    public async Task ResetDuringExactSelectionReadRejectsLateOldOwner()
    {
        var picker = new ConfiguredColumnPicker();
        var delayed = new TaskCompletionSource<ConfiguredColumnSelectionDto>();
        var reads = 0;
        var pending = picker.ResetAsync("", null, (_, _, _) =>
        {
            reads++;
            return Task.FromResult(new PageDto<ConfiguredColumnDto>([], null, "v1", 0));
        }, (_, _) => delayed.Task, () => true);
        picker.Clear();
        delayed.SetResult(new(Row(1, "Private"), "Private", "v1"));
        await pending;
        Assert.Empty(picker.Names);
        Assert.Null(picker.SelectedName);
        Assert.Equal(0, reads);
    }

    [Fact]
    public async Task EmptyConfiguredBoardUsesAuthorizedDefaultWithoutInventingStoredColumn()
    {
        var picker = new ConfiguredColumnPicker();
        await picker.ResetAsync("", null, (_, _, _) => Task.FromResult(new PageDto<ConfiguredColumnDto>([], null, "v1", 0)),
            (_, _) => Task.FromResult(new ConfiguredColumnSelectionDto(null, "Open", "v1")), () => true);
        Assert.Equal("Open", Assert.Single(picker.Names));
        Assert.Equal("Open", picker.SelectedName);
        Assert.Empty(picker.Pages.Items);
        Assert.Equal(0, picker.Pages.TotalCount);
    }

    private static ConfiguredColumnDto Row(int id, string name) => new(id, 9, name, id);
}

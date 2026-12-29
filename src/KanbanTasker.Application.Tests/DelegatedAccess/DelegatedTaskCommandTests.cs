using KanbanTasker.Application.DelegatedAccess;
using Xunit;

namespace KanbanTasker.Application.Tests.DelegatedAccess;

public sealed class DelegatedTaskCommandTests
{
    [Fact]
    public void EquivalentCreateInputsNormalizeToTheSameCommand()
    {
        var utc = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        var first = new CreateDelegatedTask("same-key", 3, " Open ", " Task ", DueAt: utc);
        var second = new CreateDelegatedTask("same-key", 3, " Open ", "Task", DueAt: utc.ToOffset(TimeSpan.FromHours(-4)));

        Assert.Equal(DelegatedTaskCommandValidation.Normalize(first), DelegatedTaskCommandValidation.Normalize(second));
    }

    [Theory]
    [InlineData("Open")]
    [InlineData("Open ")]
    [InlineData(" Open")]
    [InlineData(" Open ")]
    public void CreateAndMoveRetainTheExactConfiguredColumnName(string column)
    {
        var create = Assert.IsType<CreateDelegatedTask>(DelegatedTaskCommandValidation.Normalize(
            new CreateDelegatedTask("create", 3, column, " Task ")));
        var move = Assert.IsType<MoveDelegatedTask>(DelegatedTaskCommandValidation.Normalize(
            new MoveDelegatedTask("move", 5, "000123", 3, column)));

        Assert.Equal(column, create.Column);
        Assert.Equal(column, move.Column);
        Assert.Equal("Task", create.Title);
        Assert.Equal("123", move.ExpectedVersion);
    }

    [Fact]
    public void DistinctConfiguredNamesDoNotBecomeTheSameOperationPayload()
    {
        var create = new CreateDelegatedTask("create", 3, "Open", "Task");
        var move = new MoveDelegatedTask("move", 5, "123", 3, "Open");

        Assert.NotEqual(DelegatedTaskCommandValidation.Normalize(create),
            DelegatedTaskCommandValidation.Normalize(create with { Column = "Open " }));
        Assert.NotEqual(DelegatedTaskCommandValidation.Normalize(move),
            DelegatedTaskCommandValidation.Normalize(move with { Column = "Open " }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("slash/key")]
    [InlineData("nonascii-é")]
    public void InvalidOperationKeysAreRejected(string key)
    {
        Assert.Throws<DelegatedRequestException>(() =>
            DelegatedTaskCommandValidation.Normalize(new CreateDelegatedTask(key, 3, "Open", "Task")));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.0")]
    [InlineData(" 1")]
    [InlineData("9223372036854775808")]
    public void VersionsRequireAPositiveExactInteger(string version)
    {
        Assert.Throws<DelegatedRequestException>(() =>
            DelegatedTaskCommandValidation.Normalize(new CompleteDelegatedTask("complete", 3, version)));
    }

    [Fact]
    public void ClearAndOmittedFieldsStayDistinctAfterNormalization()
    {
        var command = new UpdateDelegatedTask("edit", 3, "000123",
            new DelegatedTaskChanges(Description: new(true, null), DueAt: new(true, null)));
        var normalized = Assert.IsType<UpdateDelegatedTask>(DelegatedTaskCommandValidation.Normalize(command));

        Assert.Equal("123", normalized.ExpectedVersion);
        Assert.Equal(new TaskFieldChange<string?>(true, ""), normalized.Changes.Description);
        Assert.True(normalized.Changes.DueAt.IsSpecified);
        Assert.Null(normalized.Changes.DueAt.Value);
        Assert.False(normalized.Changes.Title.IsSpecified);
        Assert.False(normalized.Changes.ReminderOffsetMinutes.IsSpecified);
    }

    [Fact]
    public void NullTitleAndEmptyEditAreRejected()
    {
        Assert.Throws<DelegatedRequestException>(() => DelegatedTaskCommandValidation.Normalize(
            new UpdateDelegatedTask("edit", 3, "123", new DelegatedTaskChanges())));
        Assert.Throws<DelegatedRequestException>(() => DelegatedTaskCommandValidation.Normalize(
            new UpdateDelegatedTask("edit", 3, "123", new DelegatedTaskChanges(Title: new(true, null)))));
    }
}

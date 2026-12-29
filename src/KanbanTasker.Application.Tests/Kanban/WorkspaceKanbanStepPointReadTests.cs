using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Application.Ai;
using KanbanTasker.Application.Workspaces;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace KanbanTasker.Application.Tests.Kanban;

public sealed partial class WorkspaceKanbanServiceMoveTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompleteStep_LargeChecklistUsesPointReadAndPreservesOtherEntries(bool scoped)
    {
        var commands = new StepReadCommandRecorder();
        await using var fixture = await KanbanMoveFixture.CreateAsync(commandInterceptor: commands);
        var task = await fixture.GetTaskByTitleAsync("A1");
        var stepId = await fixture.SeedStepsAsync(task.Id, 1000);
        var subject = fixture.CreateSubject();
        var executor = fixture.CreateAiExecutor(subject);

        foreach (var isComplete in new[] { true, false })
        {
            commands.Reads.Clear();
            var arguments = JsonSerializer.SerializeToElement(new
            {
                workspaceId = scoped ? (int?)fixture.WorkspaceId : null,
                taskId = task.Id, stepId, isComplete
            }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
            var result = await executor.ExecuteAsync(new AiToolCall("complete_step", arguments));

            Assert.True(result.Success, result.Content);
            var updated = Assert.IsType<TaskStepDto>(result.Data);
            Assert.Equal(stepId, updated.Id);
            Assert.Equal(isComplete, updated.IsComplete);
            Assert.Equal("Checklist entry 500", updated.Title);
            Assert.NotEmpty(commands.Reads);
            Assert.All(commands.Reads, query =>
            {
                Assert.Contains("LIMIT 2", query, StringComparison.Ordinal);
                Assert.Contains("\"Id\" =", query, StringComparison.Ordinal);
                Assert.Contains("\"TaskId\" =", query, StringComparison.Ordinal);
            });
        }

        var steps = await subject.GetStepsAsync(fixture.WorkspaceId, task.Id);
        Assert.Equal(1000, steps.Count);
        Assert.All(steps, step => Assert.False(step.IsComplete));
        Assert.Equal(Enumerable.Range(0, 1000).Select(position => $"Checklist entry {position}"),
            steps.Select(step => step.Title));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StepPointRead_RejectsAnotherTaskAndMissingStep(bool scoped)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var task = await fixture.GetTaskByTitleAsync("A1");
        var otherTask = await fixture.GetTaskByTitleAsync("B1");
        var stepId = await fixture.SeedStepsAsync(task.Id, 3);
        var subject = fixture.CreateSubject();

        foreach (var (requestedTaskId, requestedStepId) in new[]
        {
            (otherTask.Id, stepId), (task.Id, int.MaxValue)
        })
        {
            var error = await Assert.ThrowsAsync<WorkspaceException>(() => scoped
                ? subject.GetStepAsync(fixture.WorkspaceId, requestedTaskId, requestedStepId)
                : subject.GetStepAsync(requestedTaskId, requestedStepId));
            Assert.Equal(WorkspaceException.NotFound, error.Code);
            var arguments = JsonSerializer.SerializeToElement(new
            {
                workspaceId = scoped ? (int?)fixture.WorkspaceId : null,
                taskId = requestedTaskId, stepId = requestedStepId, isComplete = true
            }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
            var result = await fixture.CreateAiExecutor(subject)
                .ExecuteAsync(new AiToolCall("complete_step", arguments));
            Assert.False(result.Success);
        }

        Assert.All(await subject.GetStepsAsync(fixture.WorkspaceId, task.Id), step => Assert.False(step.IsComplete));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StepPointRead_DeniesExistingIdentityOutsideAuthorizedWorkspace(bool scoped)
    {
        await using var fixture = await KanbanMoveFixture.CreateAsync();
        var foreign = await fixture.SeedStepInAnotherWorkspaceAsync();
        var subject = fixture.CreateSubject();

        var error = await Assert.ThrowsAsync<WorkspaceException>(() => scoped
            ? subject.GetStepAsync(fixture.WorkspaceId, foreign.TaskId, foreign.StepId)
            : subject.GetStepAsync(foreign.TaskId, foreign.StepId));
        Assert.Equal(WorkspaceException.NotFound, error.Code);
        var arguments = JsonSerializer.SerializeToElement(new
        {
            workspaceId = scoped ? (int?)fixture.WorkspaceId : null,
            taskId = foreign.TaskId, stepId = foreign.StepId, isComplete = true
        }, new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull });
        var result = await fixture.CreateAiExecutor(subject)
            .ExecuteAsync(new AiToolCall("complete_step", arguments));
        Assert.False(result.Success);
        Assert.Null(result.Data);
    }

    private sealed class StepReadCommandRecorder : DbCommandInterceptor
    {
        public List<string> Reads { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal)
                && command.CommandText.Contains("FROM \"TaskSteps\"", StringComparison.Ordinal))
                Reads.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }
}

using System.Reflection;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models.Common;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class BoardViewModelStepTests
{
    [Fact]
    public async Task SaveTaskAsync_FirstSaveSynchronizesAllPendingStepsToCard()
    {
        var nextStepId = 100;
        var taskServices = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name == nameof(ITaskServices.SaveTask))
            {
                var task = Assert.IsType<TaskDto>(TestProxy.CurrentArguments![0]);
                task.Id = 42;
                return new RowOpResult<TaskDto>(task) { Success = true };
            }

            if (method.Name == nameof(ITaskServices.SaveStep))
            {
                var step = Assert.IsType<TaskStepDto>(TestProxy.CurrentArguments![0]);
                step.Id = nextStepId++;
                return new RowOpResult<TaskStepDto>(step) { Success = true };
            }

            return method.Name == nameof(ITaskServices.GetTags)
                ? new List<string>()
                : DefaultValue(method.ReturnType);
        });
        var board = new PresentationBoard(new BoardDto { Id = 7 });
        var subject = new BoardViewModel(
            board,
            CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(),
            taskServices,
            CreateProxy<ITagServices>());
        subject.NewTask();
        subject.CurrentTask.Title = "Task with steps";
        subject.CurrentTaskSteps.Add(new TaskStepDto { Title = "First", Position = 0 });
        subject.CurrentTaskSteps.Add(new TaskStepDto { Title = "Second", Position = 1 });
        subject.CurrentTaskSteps.Add(new TaskStepDto { Title = "Third", Position = 2 });

        await subject.SaveTaskAsync();

        var savedTask = Assert.Single(subject.Board.Tasks);
        Assert.Equal(42, savedTask.ID);
        Assert.Equal(3, savedTask.Steps.Count);
        Assert.All(savedTask.Steps, step => Assert.True(step.Id > 0));
        Assert.Equal(["First", "Second", "Third"], savedTask.Steps.Select(step => step.Title));
    }

    [Fact]
    public async Task AddStepAsync_DoesNotBlockCallerWhilePersistenceIsPending()
    {
        using var persistenceStarted = new ManualResetEventSlim();
        using var allowPersistence = new ManualResetEventSlim();
        var taskServices = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name != nameof(ITaskServices.SaveStep))
            {
                return DefaultValue(method.ReturnType);
            }

            persistenceStarted.Set();
            Assert.True(allowPersistence.Wait(TimeSpan.FromSeconds(5)));
            var step = Assert.IsType<TaskStepDto>(TestProxy.CurrentArguments![0]);
            step.Id = 91;
            return new RowOpResult<TaskStepDto>(step) { Success = true };
        });
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks = [new TaskDto { Id = 42, BoardId = 7, Title = "Task" }]
        });
        var subject = new BoardViewModel(
            board,
            CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(),
            taskServices,
            CreateProxy<ITagServices>());
        subject.NewStepTitle = "Ship the fix";

        var operation = subject.AddStepAsync();

        Assert.True(persistenceStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(operation.IsCompleted);
        Assert.True(subject.IsStepBusy);
        Assert.False(subject.CanAddStep);
        Assert.Empty(subject.StepStatus);

        allowPersistence.Set();
        await operation;

        var saved = Assert.Single(subject.CurrentTaskSteps);
        Assert.Equal(91, saved.Id);
        Assert.Equal("Ship the fix", saved.Title);
        Assert.False(subject.IsStepBusy);
        Assert.Equal(string.Empty, subject.NewStepTitle);
        Assert.Equal(string.Empty, subject.StepStatus);
    }

    [Fact]
    public async Task AddStepAsync_PreservesDraftAndShowsSafeFailure()
    {
        var taskServices = CreateProxy<ITaskServices>(method =>
            method.Name == nameof(ITaskServices.SaveStep)
                ? throw new InvalidOperationException("internal transport details")
                : DefaultValue(method.ReturnType));
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks = [new TaskDto { Id = 42, BoardId = 7, Title = "Task" }]
        });
        var subject = new BoardViewModel(
            board,
            CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(),
            taskServices,
            CreateProxy<ITagServices>())
        {
            NewStepTitle = "Keep this draft"
        };

        await subject.AddStepAsync();

        Assert.Empty(subject.CurrentTaskSteps);
        Assert.Equal("Keep this draft", subject.NewStepTitle);
        Assert.Equal("Could not add the step. Try again.", subject.StepStatus);
        Assert.True(subject.CanAddStep);
    }

    [Fact]
    public async Task ToggleStepAsync_DoesNotBlockAndSynchronizesCardSteps()
    {
        using var persistenceStarted = new ManualResetEventSlim();
        using var allowPersistence = new ManualResetEventSlim();
        var taskServices = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name != nameof(ITaskServices.SetStepCompletion))
            {
                return DefaultValue(method.ReturnType);
            }

            persistenceStarted.Set();
            Assert.True(allowPersistence.Wait(TimeSpan.FromSeconds(5)));
            var step = new TaskStepDto { TaskId = (int)TestProxy.CurrentArguments![0]!, Id = (int)TestProxy.CurrentArguments[1]!, IsComplete = (bool)TestProxy.CurrentArguments[2]!, Title = "Server renamed" };
            return new RowOpResult<TaskStepDto>(step) { Success = true };
        });
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks = [new TaskDto { Id = 42, BoardId = 7, Title = "Task" }]
        });
        var subject = new BoardViewModel(
            board,
            CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(),
            taskServices,
            CreateProxy<ITagServices>());
        var step = new TaskStepDto { Id = 12, TaskId = 42, Title = "Verify", Position = 0 };
        subject.CurrentTaskSteps.Add(step);

        var operation = subject.ToggleStepAsync(step);

        Assert.True(persistenceStarted.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(operation.IsCompleted);
        Assert.True(subject.IsStepBusy);
        Assert.True(step.IsComplete);

        allowPersistence.Set();
        await operation;

        Assert.False(subject.IsStepBusy);
        Assert.True(Assert.Single(subject.CurrentTask.Steps).IsComplete);
        Assert.Equal(string.Empty, subject.StepStatus);
    }

    [Fact]
    public async Task ToggleStepAsync_RollsBackOptimisticStateOnFailure()
    {
        var taskServices = CreateProxy<ITaskServices>(method =>
            method.Name == nameof(ITaskServices.SetStepCompletion)
                ? throw new InvalidOperationException("internal transport details")
                : DefaultValue(method.ReturnType));
        var board = new PresentationBoard(new BoardDto
        {
            Id = 7,
            Tasks = [new TaskDto { Id = 42, BoardId = 7, Title = "Task" }]
        });
        var subject = new BoardViewModel(
            board,
            CreateProxy<IBoardServices>(),
            CreateProxy<IBoardReadService>(),
            taskServices,
            CreateProxy<ITagServices>());
        var step = new TaskStepDto { Id = 12, TaskId = 42, Title = "Verify", Position = 0 };
        subject.CurrentTaskSteps.Add(step);

        await subject.ToggleStepAsync(step);

        Assert.False(step.IsComplete);
        Assert.False(subject.IsStepBusy);
        Assert.Equal("Could not update the step. Try again.", subject.StepStatus);
    }

    [Fact]
    public async Task DeleteDraftStepKeepsSiblingWithTheSameTitleAndOnlyRemovesTheChosenTag()
    {
        var subject = new BoardViewModel(new PresentationBoard(new BoardDto { Id = 7 }),
            CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), CreateProxy<ITaskServices>(), CreateProxy<ITagServices>());
        subject.NewTask();
        subject.NewStepTitle = "Review";
        await subject.AddStepAsync();
        subject.NewStepTitle = "Review";
        await subject.AddStepAsync();
        var sibling = subject.CurrentTaskSteps[1];
        await subject.DeleteStepAsync(subject.CurrentTaskSteps[0]);
        Assert.Same(sibling, Assert.Single(subject.CurrentTaskSteps));
        Assert.Equal(0, sibling.Position);

        subject.ApplyTags(["Keep", "Remove"]);
        subject.RemoveTaskTag("remove");
        Assert.Equal("Keep", Assert.Single(subject.CurrentTask.Tags));
    }

    [Fact]
    public async Task FailedStepSaveLeavesThePersistedTaskOpenWithItsDraftRemovable()
    {
        var service = CreateProxy<ITaskServices>(method => method.Name switch
        {
            nameof(ITaskServices.SaveTask) => new RowOpResult<TaskDto>(new TaskDto { Id = 42 }) { Success = true },
            nameof(ITaskServices.SaveStep) => new RowOpResult<TaskStepDto>(new()) { Success = false },
            _ => DefaultValue(method.ReturnType)
        });
        var subject = new BoardViewModel(new PresentationBoard(new BoardDto { Id = 7 }),
            CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), service, CreateProxy<ITagServices>());
        subject.NewTask();
        subject.CurrentTask.Title = "Task with a draft step";
        subject.NewStepTitle = "Review";
        await subject.AddStepAsync();
        await subject.SaveTaskAsync();

        Assert.Equal(42, subject.CurrentTask.ID);
        Assert.True(subject.IsPaneOpen);
        Assert.Contains("checklist step", subject.TaskSaveErrorMessage);
        var draft = Assert.Single(subject.CurrentTaskSteps);
        Assert.Equal(0, draft.Id);
        await subject.DeleteStepAsync(draft);
        Assert.Empty(subject.CurrentTaskSteps);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    public async Task RemovingAPendingStepAfterTaskCreationKeepsSavedSiblings(int draftTaskId)
    {
        var deleted = new List<int>();
        var service = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name == nameof(ITaskServices.DeleteStep))
                deleted.Add((int)TestProxy.CurrentArguments![0]!);
            return DefaultValue(method.ReturnType);
        });
        var subject = new BoardViewModel(
            new PresentationBoard(new BoardDto { Id = 7, Tasks = [new TaskDto { Id = 42, BoardId = 7 }] }),
            CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), service, CreateProxy<ITagServices>());
        subject.IsPaneOpen = true;
        var saved = new TaskStepDto { Id = 12, TaskId = 42, Title = "Review", Position = 8 };
        var draft = new TaskStepDto { TaskId = draftTaskId, Title = "Review" };
        subject.CurrentTaskSteps.Add(saved);
        subject.CurrentTaskSteps.Add(draft);

        await subject.DeleteStepAsync(draft);

        Assert.Empty(deleted);
        Assert.Same(saved, Assert.Single(subject.CurrentTaskSteps));
        Assert.Same(saved, Assert.Single(subject.CurrentTask.Steps));
        Assert.Equal(8, saved.Position);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteSavedStepPublishesOnlyAfterPersistenceSucceeds(bool success)
    {
        var other = new TaskStepDto { Id = 11, TaskId = 42, Title = "Keep" };
        var target = new TaskStepDto { Id = 12, TaskId = 42, Title = "Remove" };
        var deleted = new List<int>();
        var service = CreateProxy<ITaskServices>(method =>
        {
            if (method.Name == nameof(ITaskServices.DeleteStep))
            {
                deleted.Add((int)TestProxy.CurrentArguments![0]!);
                return new RowOpResult { Success = success };
            }
            return DefaultValue(method.ReturnType);
        });
        var subject = new BoardViewModel(
            new PresentationBoard(new BoardDto { Id = 7, Tasks = [new TaskDto { Id = 42, BoardId = 7 }] }),
            CreateProxy<IBoardServices>(), CreateProxy<IBoardReadService>(), service, CreateProxy<ITagServices>());
        subject.IsPaneOpen = true;
        subject.CurrentTaskSteps.Add(other);
        subject.CurrentTaskSteps.Add(target);
        await subject.DeleteStepAsync(target);
        Assert.Equal([12], deleted);
        Assert.Contains(other, subject.CurrentTaskSteps);
        Assert.Equal(!success, subject.CurrentTaskSteps.Contains(target));
        Assert.Equal(!success, subject.HasStepStatus);
        Assert.False(subject.IsStepBusy);
    }

    private static T CreateProxy<T>(Func<MethodInfo, object?>? handler = null) where T : class
    {
        var proxy = DispatchProxy.Create<T, TestProxy>();
        ((TestProxy)(object)proxy).Handler = handler;
        return proxy;
    }

    private static object? DefaultValue(Type type) =>
        type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);

    private class TestProxy : DispatchProxy
    {
        [ThreadStatic]
        public static object?[]? CurrentArguments;

        public Func<MethodInfo, object?>? Handler { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null)
            {
                return null;
            }

            CurrentArguments = args;
            try
            {
                return Handler?.Invoke(targetMethod) ?? DefaultValue(targetMethod.ReturnType);
            }
            finally
            {
                CurrentArguments = null;
            }
        }
    }
}

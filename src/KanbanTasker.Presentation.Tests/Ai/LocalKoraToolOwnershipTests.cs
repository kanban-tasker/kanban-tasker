using System.Reflection;
using System.Text.Json;
using KanbanTasker.AI.Abstractions;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Ai;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class LocalKoraToolOwnershipTests
{
    [Fact]
    public async Task ProviderCallbackKeepsCapturedLocalWorkspaceAfterModeAndSelectionChange()
    {
        var captures = new List<int>();
        var cloud = false;
        var localBoards = Proxy<IBoardServices>(_ => new List<BoardDto> { new() { Id = 7, WorkspaceId = 11, Name = "Original local board" } });
        var localTasks = Proxy<ITaskServices>(_ => throw new InvalidOperationException("No task write was requested."));
        var boards = Proxy<ILocalBoards>((method, args) =>
        {
            Assert.False(cloud);
            Assert.Equal(nameof(IClientLocalBoardScopeFactory.CaptureLocalWorkspace), method.Name);
            captures.Add((int)args![0]!);
            return localBoards;
        });
        var tasks = Proxy<ILocalTasks>((method, args) =>
        {
            Assert.False(cloud);
            Assert.Equal(nameof(IClientLocalTaskScopeFactory.CaptureLocalWorkspace), method.Name);
            captures.Add((int)args![0]!);
            return localTasks;
        });
        var provider = new DelayedProvider(() => cloud = true);
        var assistant = new LocalAiAssistantService(provider, new EmptyCatalog(), new(boards, tasks));
        var result = await assistant.ChatAsync(new([], "11", null));
        Assert.Equal([11, 11], captures);
        Assert.Contains("Original local board", result.AssistantMessage);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"workspaceId\":0}")]
    [InlineData("{\"workspaceId\":\"other\"}")]
    public async Task UnscopedSavedActionCannotInvokeAmbientServices(string json)
    {
        var executor = new LocalKanbanAiToolExecutor(
            Proxy<IBoardServices>(_ => throw new InvalidOperationException("Ambient board dispatch.")),
            Proxy<ITaskServices>(_ => throw new InvalidOperationException("Ambient task dispatch.")));
        using var document = JsonDocument.Parse(json);
        var result = await executor.ExecuteAsync(new("archive_task", document.RootElement));
        Assert.False(result.Success);
        Assert.Contains("workspace", result.Content);
    }

    [Fact]
    public async Task SavedActionUsesExplicitWorkspaceAndNeverAmbientTaskAdapter()
    {
        var calls = 0;
        var localTasks = Proxy<ITaskServices>((method, args) =>
        {
            Assert.Equal(nameof(ITaskServices.ArchiveTask), method.Name);
            Assert.Equal(8, args![0]);
            calls++;
            return new KanbanTasker.Shared.Models.Common.RowOpResult { Success = true };
        });
        var executor = new LocalKanbanAiToolExecutor(
            Proxy<ILocalBoards>((method, args) => { Assert.Equal(11, args![0]); return Proxy<IBoardServices>(_ => throw new InvalidOperationException()); }),
            Proxy<ILocalTasks>((method, args) => { Assert.Equal(11, args![0]); return localTasks; }));
        using var document = JsonDocument.Parse("{\"workspaceId\":11,\"taskId\":8}");
        Assert.True((await executor.ExecuteAsync(new("archive_task", document.RootElement))).Success);
        Assert.Equal(1, calls);
    }

    public interface ILocalBoards : IBoardServices, IClientLocalBoardScopeFactory { }
    public interface ILocalTasks : ITaskServices, IClientLocalTaskScopeFactory { }
    private static T Proxy<T>(Func<MethodInfo, object?> callback) where T : class => Proxy<T>((method, _) => callback(method));
    private static T Proxy<T>(Func<MethodInfo, object?[]?, object?> callback) where T : class
    {
        var result = DispatchProxy.Create<T, Stub>();
        ((Stub)(object)result).Callback = callback;
        return result;
    }
    public class Stub : DispatchProxy
    {
        public Func<MethodInfo, object?[]?, object?> Callback = null!;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => Callback(targetMethod!, args);
    }
    private sealed class EmptyCatalog : IAiToolCatalog
    {
        public IReadOnlyList<AiToolDefinition> GetTools() => [];
    }
    private sealed class DelayedProvider(Action switchOwner) : IAiProvider
    {
        public async Task<AiChatResponse> CompleteAsync(AiChatRequest request, IReadOnlyList<AiToolDefinition> tools,
            Func<AiToolCall, CancellationToken, Task<AiToolResult>> executeToolAsync, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            switchOwner();
            using var args = JsonDocument.Parse("{\"workspaceId\":999}");
            var result = await executeToolAsync(new("list_boards", args.RootElement), cancellationToken);
            return new(result.Content, [], []);
        }
    }
}

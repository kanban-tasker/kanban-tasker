using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Models;
using KanbanTasker.Presentation.ViewModels;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class BoardViewModelBillingTests
{
    [Theory]
    [InlineData("max_tasks", "Your current plan allows up to 75 tasks.")]
    [InlineData("workspace_access", "Cloud access has ended.")]
    public async Task SaveTaskAsync_PreservesDraftAndDistinguishesQuotaFromLostAccess(
        string feature, string expectedMessage)
    {
        using var handler = new DeniedSaveHandler(feature);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://kanban.test/") };
        var board = new PresentationBoard(new BoardDto { Id = 7, WorkspaceId = 17 });
        var client = new KanbanApiClient(http);
        var reader = OwnedBoardHttpFixture.Reader(client);
        var subject = new BoardViewModel(
            board, Stub<IBoardServices>(), Stub<IBoardReadService>(),
            Stub<ITaskServices>(), Stub<ITagServices>(),
            dataModeService: Stub<IWorkspaceDataModeService>(),
            apiClient: client);
        subject.ConfigureCloudPaging(reader, 17, new(7, 1), () => true, action => action());
        subject.NewTask();
        subject.CurrentTask.Title = "Keep this unsaved task";

        await subject.SaveTaskAsync();

        Assert.Contains(expectedMessage, subject.TaskSaveErrorMessage);
        if (feature == "max_tasks")
            Assert.DoesNotContain("Cloud access has ended", subject.TaskSaveErrorMessage);
        Assert.True(subject.IsPaneOpen);
        Assert.Equal("Keep this unsaved task", subject.CurrentTask.Title);
        Assert.Empty(subject.Board.Tasks);
        Assert.Equal(1, handler.RequestCount);
    }

    private static T Stub<T>() where T : class => DispatchProxy.Create<T, Defaults>();

    private class Defaults : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name == "get_IsCloudMode") return true;
            var type = method?.ReturnType;
            return type is not null && type != typeof(void) && type.IsValueType
                ? Activator.CreateInstance(type)
                : null;
        }
    }

    private sealed class DeniedSaveHandler(string feature) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/api/v1/workspaces/17/tasks", request.RequestUri?.AbsolutePath);
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PaymentRequired)
            {
                Content = JsonContent.Create(new
                {
                    error = feature == "max_tasks"
                        ? "Your current plan allows up to 75 tasks."
                        : "Cloud access has ended.",
                    feature,
                    billingState = feature == "max_tasks" ? "limited" : "access_ended"
                })
            });
        }
    }
}

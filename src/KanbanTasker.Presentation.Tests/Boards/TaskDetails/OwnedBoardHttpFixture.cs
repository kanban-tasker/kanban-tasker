using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.DataMode;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

internal static class OwnedBoardHttpFixture
{
    public static RemoteBoardReadService Reader(KanbanApiClient client)
    {
        return new(client, new Workspace(),
            DispatchProxy.Create<IBackendSessionService, Session>(),
            DispatchProxy.Create<IApiAccessTokenProvider, Tokens>());
    }

    private sealed class Workspace : IWorkspaceContext
    {
        public int? CurrentWorkspaceId => 17;
    }

    public class Session : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IBackendSessionService.CommitAccountState), method!.Name);
            Assert.Equal(7, args![0]);
            Assert.Equal(1L, args[1]);
            Assert.IsType<Action>(args[2])();
            return null;
        }
    }

    public class Tokens : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal(nameof(IApiAccessTokenProvider.GetAccessTokenAsync), method!.Name);
            return Task.FromResult<string?>("synthetic-owned-account-token");
        }
    }
}

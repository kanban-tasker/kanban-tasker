using System.Security.Claims;
using KanbanTasker.Services.MicrosoftTodo;

namespace KanbanTasker.Api.MicrosoftTodo;

public sealed class ConnectedMicrosoftTodoGraphTokenProvider(
    IHttpContextAccessor httpContextAccessor,
    MicrosoftTodoConnectionService connectionService) : IMicrosoftTodoGraphTokenProvider
{
    public Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default) =>
        connectionService.GetAccessTokenAsync(ReadUserId(), cancellationToken);

    public async Task<string?> GetSignedInAccountAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default)
    {
        var status = await connectionService.GetStatusAsync(ReadUserId(), cancellationToken);
        if (!status.IsConnected)
        {
            throw new MicrosoftTodoConnectionRequiredException(status.Message);
        }

        return status.AccountName;
    }

    private int ReadUserId()
    {
        var user = httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true)
        {
            throw new MicrosoftTodoConnectionRequiredException();
        }

        var value = user.FindFirstValue("kt_uid") ??
                    user.FindFirstValue(ClaimTypes.NameIdentifier) ??
                    user.FindFirstValue("sub");
        return int.TryParse(value, out var userId)
            ? userId
            : throw new MicrosoftTodoConnectionRequiredException();
    }
}

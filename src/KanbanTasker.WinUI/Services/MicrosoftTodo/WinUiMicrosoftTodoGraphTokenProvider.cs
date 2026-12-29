using KanbanTasker.Services.MicrosoftTodo;
using KanbanTasker.Shared.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.MicrosoftTodo;

public sealed class WinUiMicrosoftTodoGraphTokenProvider(IGraphAuthService authService) : IMicrosoftTodoGraphTokenProvider
{
    public Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default) =>
        authService.GetAccessTokenAsync(scopes.ToArray());

    public Task<string?> GetSignedInAccountAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default) =>
        authService.GetSignedInAccountAsync(scopes.ToArray());
}

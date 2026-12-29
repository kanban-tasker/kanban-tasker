using KanbanTasker.Services.MicrosoftTodo;

namespace KanbanTasker.Api.MicrosoftTodo;

public sealed class UnavailableMicrosoftTodoGraphTokenProvider : IMicrosoftTodoGraphTokenProvider
{
    public Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default) =>
        throw new MicrosoftTodoConnectionRequiredException("Connect Microsoft To Do to import tasks.");

    public Task<string?> GetSignedInAccountAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}

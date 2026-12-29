namespace KanbanTasker.Services.MicrosoftTodo;

public interface IMicrosoftTodoGraphTokenProvider
{
    Task<string> GetAccessTokenAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default);

    Task<string?> GetSignedInAccountAsync(IReadOnlyList<string> scopes, CancellationToken cancellationToken = default);
}

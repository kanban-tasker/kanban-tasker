namespace KanbanTasker.Api.Client;

public sealed class NoOpApiAccessTokenProvider : IApiAccessTokenProvider
{
    public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
}

using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Mcp.Authorization;

public sealed class McpWriteAdmission(IOptionsMonitor<McpOptions> options, DelegatedAuthorizationService authorization,
    Admission.McpMutationBudget budget)
    : IDelegatedWriteAdmission
{
    public Task<IAsyncDisposable> EnterTransactionAsync(CancellationToken token) => budget.EnterAsync(token);

    public async Task AuthorizeAsync(DelegatedExecutionContext context, string scope, int workspaceId,
        CancellationToken cancellationToken)
    {
        var current = options.CurrentValue;
        if (!current.Enabled || !current.OAuthEnabled || !current.EnabledWriteScopes.Contains(scope, StringComparer.Ordinal))
        {
            throw new DelegatedAccessDeniedException();
        }

        // Keep the existing two-second runtime-control bound. Each invocation
        // obtains a fresh grant and write switch from the same database snapshot.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(2));
        var grant = await authorization.AuthorizeAsync(context, scope, workspaceId, deadline.Token);
        if (!grant.WritesEnabled)
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}

using KanbanTasker.Application.Workspaces;

namespace KanbanTasker.Application.DelegatedAccess;

public sealed record DelegatedTask(int Id, int BoardId, string Title, string Description, string Column,
    DateTimeOffset? StartAt, DateTimeOffset? DueAt, DateTimeOffset? EndAt, DateTimeOffset? FinishedAt,
    int ReminderOffsetMinutes, bool IsRecurring, string Version);

public sealed record DelegatedTaskPage(IReadOnlyList<DelegatedTask> Items, string? NextCursor);

public interface IDelegatedTaskReader
{
    Task<IReadOnlyList<DelegatedTask>> ReadAsync(int profileId, int workspaceId, int? taskId,
        string query, int afterId, int limit, CancellationToken cancellationToken);
}

public interface IDelegatedTaskQueries
{
    Task<DelegatedTask> GetAsync(DelegatedExecutionContext context, int workspaceId, int taskId,
        CancellationToken cancellationToken);

    Task<DelegatedTaskPage> SearchAsync(DelegatedExecutionContext context, int workspaceId, string query,
        int pageSize, string? cursor, CancellationToken cancellationToken);
}

public sealed class DelegatedTaskQueries(
    DelegatedAuthorizationService authorization,
    IWorkspaceAccessService workspaceAccess,
    IDelegatedTaskReader reader,
    DelegatedReadPaging paging) : IDelegatedTaskQueries
{
    public async Task<DelegatedTask> GetAsync(DelegatedExecutionContext context, int workspaceId, int taskId,
        CancellationToken cancellationToken)
    {
        await AuthorizeAsync(context, workspaceId, cancellationToken);

        if (taskId <= 0)
        {
            throw new DelegatedRequestException();
        }

        var tasks = await reader.ReadAsync(context.UserProfileId, workspaceId, taskId,
            string.Empty, 0, 1, cancellationToken);

        // Missing and inaccessible objects deliberately have the same public outcome.
        return tasks.SingleOrDefault() ?? throw new DelegatedAccessDeniedException();
    }

    public async Task<DelegatedTaskPage> SearchAsync(DelegatedExecutionContext context, int workspaceId, string query,
        int pageSize, string? cursor, CancellationToken cancellationToken)
    {
        await AuthorizeAsync(context, workspaceId, cancellationToken);
        var page = paging.Read(context, "tasks", workspaceId, query, pageSize, cursor);
        var tasks = await reader.ReadAsync(context.UserProfileId, workspaceId, null, query,
            page.AfterId, pageSize + 1, cancellationToken);
        var items = tasks.Take(pageSize).ToArray();

        return new DelegatedTaskPage(items,
            tasks.Count > items.Length ? paging.Next(page, items[^1].Id) : null);
    }

    private async Task AuthorizeAsync(DelegatedExecutionContext context, int workspaceId,
        CancellationToken cancellationToken)
    {
        await authorization.AuthorizeAsync(context, DelegatedScopes.Read, workspaceId, cancellationToken);
        var session = await workspaceAccess.GetWorkspaceAsync(workspaceId, cancellationToken);

        if (session.UserProfileId != context.UserProfileId || session.WorkspaceId != workspaceId)
        {
            throw new DelegatedAccessDeniedException();
        }
    }
}

using KanbanTasker.Application.DelegatedAccess;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace KanbanTasker.Mcp.Authorization;

internal static class McpCatalogAdmission
{
    public static async ValueTask<ListToolsResult> ExecuteAsync(IServiceProvider? services,
        Func<CancellationToken, ValueTask<ListToolsResult>> execute, CancellationToken cancellationToken)
    {
        try
        {
            var provider = services ?? throw new DelegatedAccessDeniedException();
            var context = provider.GetRequiredService<IDelegatedExecutionContextAccessor>().GetRequiredContext();
            var admission = provider.GetRequiredService<IDelegatedToolAdmission>();
            await using var lease = await admission.AcquireAsync(context, "tools/list", cancellationToken);

            var result = await execute(lease.CancellationToken);
            result.CacheScope = CacheScope.Private;
            result.TimeToLive = TimeSpan.Zero;

            return result;
        }
        catch (DelegatedCapacityException exception)
        {
            // ListToolsResult has no tool-error envelope. Use a safe protocol error;
            // never return a misleading empty catalog after failed admission.
            throw new McpProtocolException(exception.Unavailable
                ? "admission_unavailable: Tool discovery is temporarily unavailable. Retry later."
                : "throttled: Tool discovery shares the read allowance. Retry later.", McpErrorCode.InternalError);
        }
        catch (UnauthorizedAccessException)
        {
            throw new McpProtocolException("access_denied: This connection cannot discover tools.", McpErrorCode.InvalidRequest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (McpProtocolException)
        {
            throw;
        }
        catch (Exception)
        {
            throw new McpProtocolException("operation_unavailable: Tool discovery is temporarily unavailable.", McpErrorCode.InternalError);
        }
    }
}

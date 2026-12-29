using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Models.Common;
using System.Net;

namespace KanbanTasker.Api.Client;

internal static class RemoteCloudExceptionMapper
{
    private const string SignInRequiredMessage = "Sign in to use your cloud workspace.";
    private const string CloudUnavailableMessage = "Kanban Tasker could not reach the cloud service. Check your connection and try again.";
    private const string CloudTimeoutMessage = "Kanban Tasker cloud did not respond in time. Check your connection and try again.";
    private const string CloudRateLimitedMessage = "Too many requests. Please wait a moment, then refresh and try again.";

    public static T Execute<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudWorkspaceSignInRequiredException(SignInRequiredMessage, ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new CloudSessionRefreshUnavailableException(CloudRateLimitedMessage, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
    }

    public static void Execute(Action action)
    {
        try
        {
            action();
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudWorkspaceSignInRequiredException(SignInRequiredMessage, ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new CloudSessionRefreshUnavailableException(CloudRateLimitedMessage, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
    }

    public static RowOpResult<T> ExecuteMutation<T>(Func<T> action)
    {
        try
        {
            return new RowOpResult<T>(action()) { Success = true };
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new CloudSessionRefreshUnavailableException(CloudRateLimitedMessage, ex);
        }
        catch (KanbanApiException ex) when (
            ex.StatusCode == HttpStatusCode.PaymentRequired &&
            IsQuotaFeature(ex.Feature))
        {
            return new RowOpResult<T>(default!)
            {
                Success = false,
                ErrorCode = ex.Feature,
                ErrorMessage = ex.Message
            };
        }
        catch (KanbanApiException ex) when (
            ex.StatusCode == HttpStatusCode.BadRequest &&
            ex.Code is "board_name_required" or "board_name_too_long" or "board_description_too_long")
        {
            return new RowOpResult<T>(default!)
            {
                Success = false,
                ErrorCode = ex.Code,
                ErrorMessage = ex.Message
            };
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.PaymentRequired)
        {
            throw new CloudWorkspaceAccessRequiredException(ex.Message, ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new CloudWorkspaceSignInRequiredException(SignInRequiredMessage, ex);
        }
        catch (KanbanApiException ex) when (CloudEnvironmentAccessDeniedException.Matches(ex))
        {
            throw new CloudEnvironmentAccessDeniedException(ex);
        }
        catch (KanbanApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (KanbanApiUnavailableException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudUnavailableMessage, ex);
        }
        catch (TimeoutException ex)
        {
            throw new CloudSessionRefreshUnavailableException(CloudTimeoutMessage, ex);
        }
    }

    public static T GetCloudResult<T>(this Task<T> task) =>
        Execute(() => task.GetAwaiter().GetResult());

    public static void WaitCloud(this Task task) =>
        Execute(() => task.GetAwaiter().GetResult());

    private static bool IsQuotaFeature(string? feature) =>
        feature?.StartsWith("max_", StringComparison.Ordinal) == true;
}

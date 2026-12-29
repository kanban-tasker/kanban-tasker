using System.Net;

namespace KanbanTasker.Api.Client;

public sealed class CloudEnvironmentAccessDeniedException : Exception
{
    public const string ErrorCode = "environment_access_denied";
    public const string SafeMessage = "This environment is restricted to approved testers.";

    public CloudEnvironmentAccessDeniedException(Exception? innerException = null)
        : base(SafeMessage, innerException)
    {
    }

    public static bool Matches(KanbanApiException exception) =>
        exception.StatusCode == HttpStatusCode.Forbidden &&
        string.Equals(exception.Code, ErrorCode, StringComparison.Ordinal);
}

using KanbanTasker.Application.Notifications;

namespace KanbanTasker.Api.Notifications;

internal static class FcmEnvironmentPolicy
{

    public static bool IsAllowed(
        string hostEnvironment,
        FcmOptions fcm,
        FcmAuthenticationOptions authentication, string? project = null, string[]? audiences = null)
    {
        if (!fcm.Enabled && !fcm.ValidateAuthorityOnStartup)
        {
            return true;
        }

        var expectedEnvironment = hostEnvironment.Trim().ToLowerInvariant();
        var configuredEnvironment = fcm.Environment.Trim().ToLowerInvariant();
        if (configuredEnvironment != expectedEnvironment)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(project) || !fcm.ProjectId.Trim().Equals(project, StringComparison.Ordinal))
            return false;
        if (expectedEnvironment == "development")
            return authentication.Mode.Equals(FcmAuthenticationOptions.ApplicationDefaultMode, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(authentication.ExternalAccountConfigJson)
                && string.IsNullOrWhiteSpace(authentication.ExpectedAudience);

        return (expectedEnvironment is "staging" or "production") &&
            authentication.Mode.Equals(FcmAuthenticationOptions.AzureWorkloadIdentityMode, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(authentication.ExternalAccountConfigJson)
            && !string.IsNullOrWhiteSpace(authentication.ExpectedAudience)
            && audiences?.Contains(authentication.ExpectedAudience.Trim(), StringComparer.Ordinal) == true;
    }
}

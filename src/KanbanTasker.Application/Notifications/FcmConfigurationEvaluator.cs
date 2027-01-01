using System.Text.RegularExpressions;

namespace KanbanTasker.Application.Notifications;

public static class FcmConfigurationEvaluator
{
    private static readonly Regex ProjectIdPattern = new(
        "^[a-z][a-z0-9-]{4,28}[a-z0-9]$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public const string DisabledReason = "fcm_disabled";
    public const string MissingProjectReason = "fcm_project_missing";
    public const string InvalidProjectReason = "fcm_project_invalid";
    public const string MissingEnvironmentReason = "fcm_environment_missing";
    public const string InvalidEnvironmentReason = "fcm_environment_invalid";
    public const string PrivateSmokeExpiredReason = "fcm_private_smoke_expired";

    public static FcmConfigurationStatus Evaluate(FcmOptions options, DateTimeOffset? now = null)
    {
        if (!options.Enabled)
        {
            return new FcmConfigurationStatus(false, false, DisabledReason);
        }

        if (string.IsNullOrWhiteSpace(options.ProjectId))
        {
            return new FcmConfigurationStatus(true, false, MissingProjectReason);
        }

        if (string.IsNullOrWhiteSpace(options.Environment))
        {
            return new FcmConfigurationStatus(true, false, MissingEnvironmentReason);
        }

        if (options.Environment.Trim() is not ("development" or "staging" or "production"))
        {
            return new FcmConfigurationStatus(true, false, InvalidEnvironmentReason);
        }

        if (options.PrivateSmokeExpiresAt is { } expiresAt &&
            expiresAt <= (now ?? DateTimeOffset.UtcNow))
        {
            return new FcmConfigurationStatus(true, false, PrivateSmokeExpiredReason);
        }

        return ProjectIdPattern.IsMatch(options.ProjectId.Trim())
            ? new FcmConfigurationStatus(true, true, string.Empty)
            : new FcmConfigurationStatus(true, false, InvalidProjectReason);
    }
}

public sealed record FcmConfigurationStatus(bool IsEnabled, bool IsReady, string ReasonCode);

namespace KanbanTasker.Api.Auth;

/// <summary>Explicit provider configuration unavailability, not a rejected credential.</summary>
public sealed class GoogleSignInUnavailableException() : InvalidOperationException(SafeMessage)
{
    public const string Code = "google_sign_in_unavailable";
    public const string SafeMessage = "Google sign-in is unavailable in this environment. Use another sign-in method.";
}

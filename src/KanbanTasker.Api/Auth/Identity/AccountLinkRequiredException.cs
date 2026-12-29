namespace KanbanTasker.Api.Auth;

public sealed class AccountLinkRequiredException : Exception
{
    public const string Code = "account_link_required";
    public const string SafeMessage = "An account already uses this verified email. Sign in with an existing method, then link Google from Account settings.";

    public AccountLinkRequiredException() : base(SafeMessage)
    {
    }
}

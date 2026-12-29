namespace KanbanTasker.Api.Auth;

public sealed class IdentityLinkConflictException : Exception
{
    public const string Code = "identity_link_conflict";
    public const string SafeMessage =
        "That sign-in method is already linked to another Kanban account. Sign in with that account, or unlink it there before linking it here.";

    public IdentityLinkConflictException() : base(SafeMessage)
    {
    }
}

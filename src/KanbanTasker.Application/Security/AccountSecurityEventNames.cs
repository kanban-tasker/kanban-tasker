namespace KanbanTasker.Application.Security;

public static class AccountSecurityEventNames
{
    public const string ResultSuccess = "success";
    public const string ResultBlocked = "blocked";
    public const string ResultConflict = "conflict";
    public const string ResultFailed = "failed";

    public const string SignInMethodLinked = "sign_in_method_linked";
    public const string SignInMethodUnlinked = "sign_in_method_unlinked";
    public const string SignInMethodLinkConflict = "sign_in_method_link_conflict";
    public const string SignInMethodUnlinkLastBlocked = "sign_in_method_unlink_last_blocked";

    public const string AccountDeletionRequested = "account_deletion_requested";
    public const string AccountDeletionCompleted = "account_deletion_completed";
    public const string AccountDeletionFailed = "account_deletion_failed";
    public const string AccountDeletionAlreadyDeleted = "account_deletion_already_deleted";
    public const string WorkspaceDeleted = "workspace_deleted";
}

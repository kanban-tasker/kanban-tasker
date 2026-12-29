namespace KanbanTasker.Application.Workspaces;

public sealed class WorkspaceException(string code, string message) : Exception(message)
{
    public const string NotFound = "workspace_not_found";
    public const string UserProfileNotFound = "user_profile_not_found";
    public const string NameRequired = "workspace_name_required";
    public const string LastWorkspace = "last_workspace_required";
    public const string MustBeArchived = "workspace_must_be_archived";
    public const string DeletionInProgress = "workspace_deletion_in_progress";
    public const string ExportInProgress = "workspace_export_in_progress";
    public const string ExportNotReady = "workspace_export_not_ready";
    public const string ExportUnavailable = "workspace_export_unavailable";
    public const string RestoreStateChanged = "workspace_restore_state_changed";
    public const string ImportInvalid = "workspace_import_invalid";
    public const string ImportPayloadConflict = "workspace_import_payload_conflict";
    public const string ImportTargetUnavailable = "workspace_import_target_unavailable";
    public const string ImportReceiptInvalid = "workspace_import_receipt_invalid";

    public string Code { get; } = code;
}

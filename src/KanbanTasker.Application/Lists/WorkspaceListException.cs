namespace KanbanTasker.Application.Lists;

public sealed class WorkspaceListException(string code, string message) : Exception(message)
{
    public const string ListNameRequired = "list_name_required";
    public const string ListNameConflict = "list_name_conflict";
    public const string ConversionDestinationNotFound = "list_conversion_destination_not_found";
    public const string ConversionSourceNotFound = "list_conversion_source_not_found";
    public const string ConversionRequestInvalid = "list_conversion_request_invalid";
    public const string ConversionRequestConflict = "list_conversion_request_conflict";
    public const string ConversionReceiptExpired = "list_conversion_receipt_expired";
    public const string ConversionResultUnavailable = "list_conversion_result_unavailable";

    public string Code { get; } = code;
}

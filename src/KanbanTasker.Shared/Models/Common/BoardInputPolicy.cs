namespace KanbanTasker.Shared.Models.Common;

public static class BoardInputPolicy
{
    public const int MaximumNameLength = 160;
    public const int MaximumDescriptionLength = 2048;
    public const string UntitledBoardName = "Untitled board";
    public const string NameRequiredCode = "board_name_required";
    public const string NameTooLongCode = "board_name_too_long";
    public const string DescriptionTooLongCode = "board_description_too_long";

    public static BoardInputValidationResult Validate(string? name, string? description)
    {
        var normalizedName = name?.Trim() ?? string.Empty;
        var normalizedDescription = description?.Trim() ?? string.Empty;

        if (normalizedName.Length == 0)
        {
            return Invalid(NameRequiredCode, "Board name is required.", normalizedName, normalizedDescription);
        }

        if (normalizedName.Length > MaximumNameLength)
        {
            return Invalid(NameTooLongCode, $"Board name cannot exceed {MaximumNameLength} characters.", normalizedName, normalizedDescription);
        }

        if (normalizedDescription.Length > MaximumDescriptionLength)
        {
            return Invalid(DescriptionTooLongCode, $"Board description cannot exceed {MaximumDescriptionLength} characters.", normalizedName, normalizedDescription);
        }

        return new BoardInputValidationResult(true, normalizedName, normalizedDescription, null, null);
    }

    public static BoardInputValidationResult ValidateImport(string? name, string? description) =>
        Validate(string.IsNullOrWhiteSpace(name) ? UntitledBoardName : name, description);

    public static string GetDisplayName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? UntitledBoardName : name.Trim();

    private static BoardInputValidationResult Invalid(
        string code,
        string message,
        string normalizedName,
        string normalizedDescription) =>
        new(false, normalizedName, normalizedDescription, code, message);
}

public sealed record BoardInputValidationResult(
    bool IsValid,
    string Name,
    string Description,
    string? ErrorCode,
    string? ErrorMessage);

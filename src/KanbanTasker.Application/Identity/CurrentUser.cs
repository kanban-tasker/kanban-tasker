namespace KanbanTasker.Application.Identity;

public sealed record CurrentUser(
    string Provider,
    string SubjectId,
    string DisplayName,
    string Email,
    int? UserProfileId = null,
    string? SessionKey = null)
{
    public static CurrentUser LocalDevelopment { get; } =
        new("LocalDevelopment", "local-dev-user", "Local Developer", "local-dev@example.invalid");
}

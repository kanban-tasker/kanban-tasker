namespace KanbanTasker.Application.Email;

public sealed record TransactionalEmailRequest(
    TransactionalEmailTemplate Template,
    string RecipientEmail,
    string? RecipientDisplayName,
    int? UserProfileId = null,
    string? CorrelationId = null,
    IReadOnlyDictionary<string, string?>? TemplateData = null)
{
    // Set by the producer from server policy, never from a plan code or event payload.
    public bool UsesManagedCatalog { get; init; }
}

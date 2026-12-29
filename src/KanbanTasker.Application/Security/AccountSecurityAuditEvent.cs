namespace KanbanTasker.Application.Security;

public sealed record AccountSecurityAuditEvent(
    int UserProfileId,
    string EventType,
    string Result,
    string Provider,
    string ProviderEmail,
    bool ProviderEmailVerified,
    int? UserIdentityId,
    DateTimeOffset OccurredAt,
    AccountSecurityRequestContext RequestContext,
    string CorrelationId,
    IReadOnlyDictionary<string, string?> Metadata);

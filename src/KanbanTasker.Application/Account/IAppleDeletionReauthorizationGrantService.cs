namespace KanbanTasker.Application.Account;

public interface IAppleDeletionReauthorizationGrantService
{
    Task<string> CreateAsync(
        int userProfileId,
        int userSessionId,
        string appleIssuer,
        string appleSubject,
        string authorizationCode,
        CancellationToken cancellationToken = default);

    Task<AppleDeletionAuthorization> ConsumeAsync(
        int userProfileId,
        string sessionKey,
        string handle,
        CancellationToken cancellationToken = default);
}

public sealed record AppleDeletionAuthorization(
    string AuthorizationCode,
    string AuthorizationCodeClient,
    AppleTokenRevocationIdentity ExpectedIdentity);

public sealed class AppleDeletionReauthorizationException(string message) : UnauthorizedAccessException(message)
{
    public const string Code = "apple_deletion_reauthorization_invalid";
}

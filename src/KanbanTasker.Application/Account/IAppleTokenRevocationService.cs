namespace KanbanTasker.Application.Account;

public interface IAppleTokenRevocationService
{
    Task<bool> RevokeAuthorizationCodeAsync(
        AppleTokenRevocationRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record AppleTokenRevocationRequest(
    string AuthorizationCode,
    string? AuthorizationCodeClient,
    IReadOnlyList<AppleTokenRevocationIdentity> ExpectedIdentities);

public sealed record AppleTokenRevocationIdentity(string Issuer, string Subject);

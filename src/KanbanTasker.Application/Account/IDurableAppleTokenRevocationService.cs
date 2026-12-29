namespace KanbanTasker.Application.Account;

/// <summary>Separates one-use authorization-code exchange from retry-safe token revocation.</summary>
public interface IDurableAppleTokenRevocationService : IAppleTokenRevocationService
{
    Task<AppleRevocationToken?> PrepareRevocationAsync(
        AppleTokenRevocationRequest request, CancellationToken cancellationToken = default);

    Task<bool> RevokePreparedTokenAsync(
        AppleRevocationToken token, CancellationToken cancellationToken = default);
}

/// <summary>Sensitive recovery material: encrypt at rest and erase when revocation finishes.</summary>
public sealed record AppleRevocationToken(string Token, string TokenTypeHint, string ClientId);

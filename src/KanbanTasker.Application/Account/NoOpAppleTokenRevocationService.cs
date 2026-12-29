using Microsoft.Extensions.Logging;

namespace KanbanTasker.Application.Account;

public sealed class NoOpAppleTokenRevocationService(ILogger<NoOpAppleTokenRevocationService> logger) : IAppleTokenRevocationService
{
    public Task<bool> RevokeAuthorizationCodeAsync(
        AppleTokenRevocationRequest request,
        CancellationToken cancellationToken = default)
    {
        logger.LogWarning("Apple token revocation was requested but no Apple revocation adapter is configured.");
        return Task.FromResult(false);
    }
}

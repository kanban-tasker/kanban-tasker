using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Shared.Services;

public interface IBackendSessionService
{
    event EventHandler<BackendSessionChangedEventArgs>? SessionChanged;

    // In-process authentication ownership; ordinary token refresh does not change it.
    long AuthenticationGeneration => 0;

    bool UsesServerSignIn => false;

    Task<AuthSessionDto> SignInWithServerAsync(CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    AuthUserDto? GetRememberedUser();

    // Short synchronous local-state commits only; implementations serialize with
    // session replacement. Never perform network work or await inside the action.
    void CommitAccountState(int accountId, long authenticationGeneration, Action commit) =>
        throw new NotSupportedException("This session service does not support account-owned local commits.");

    Task<AuthSessionDto> SignInWithMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default);

    Task<AuthSessionDto> SignInWithAppleAsync(CancellationToken cancellationToken = default);

    Task<AuthSessionDto> SignInWithGoogleAsync(CancellationToken cancellationToken = default);

    Task<AuthSessionDto> CompleteAppleSignInAsync(string code, CancellationToken cancellationToken = default);

    Task<AuthUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken = default);

    Task<IdentityLinkResponseDto> LinkMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<IdentityLinkResponseDto> LinkAppleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<IdentityLinkResponseDto> LinkGoogleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<IdentityReauthorizationGrantDto> ReauthorizeIdentityUnlinkWithMicrosoftAsync(
        int identityId,
        string microsoftAccessToken,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<string> ReauthorizeIdentityUnlinkWithAppleAsync(
        int identityId,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<string> ReauthorizeIdentityUnlinkWithGoogleAsync(
        int identityId,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<BackendIdentityUnlinkResult> UnlinkIdentityAsync(
        int identityId,
        string reauthorizationGrant,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<AuthUserDto> UpdateBillingContactAsync(string email, CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task<AccountDeletionSummaryDto?> GetAccountDeletionSummaryAsync(CancellationToken cancellationToken = default);

    Task<AccountDeletionResultDto> DeleteAccountAsync(AccountDeletionRequestDto request, CancellationToken cancellationToken = default, long? authenticationGeneration = null);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}

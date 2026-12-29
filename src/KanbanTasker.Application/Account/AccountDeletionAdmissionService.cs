using System.Globalization;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Security;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Account;

/// <summary>Freezes recovery inputs; only repository acceptance consumes authorization or fences the profile.</summary>
public sealed class AccountDeletionAdmissionService(
    IAccountDeletionProfileReader profiles,
    ICurrentUserAccessor currentUser,
    IBillingGateway billing,
    IAccountDeletionOperationRepository operations,
    IAccountDeletionPayloadProtector payloads,
    IPreparedAppleDeletionReauthorizationService appleGrants,
    IAccountSecurityRequestContextAccessor securityContext)
{
    public async Task<AccountDeletionAcceptance> AcceptAsync(AccountDeletionRequestDto request, CancellationToken cancellationToken,
        bool requireReceiptAcknowledgement = false)
    {
        ValidateRequest(request);
        var caller = currentUser.GetCurrentUser();
        var profile = await FindProfileAsync(caller, cancellationToken);
        var existing = await operations.FindForAccountAsync(profile.Id, cancellationToken);
        if (existing is not null) return new(existing, false);

        var apple = await PrepareAppleAsync(profile, caller, request, cancellationToken);
        var billingStatus = billing.IsEnabled
            ? await billing.GetStatusAsync(profile.Id.ToString(CultureInfo.InvariantCulture), cancellationToken)
            : null;
        var payload = new AccountDeletionRecoveryPayload(profile.Email, profile.DisplayName,
            billingStatus, billing.IsEnabled, apple.Authorization);
        // Apple ownership is verified durably before Billing cancellation or token revocation starts.
        var initialStage = apple.Authorization is null
            ? AccountDeletionStage.BillingPending : AccountDeletionStage.AppleExchangePending;
        var context = securityContext.Capture();
        return await operations.AcceptAsync(new(profile.Id, payloads.Protect(profile.Id, payload),
            TimeSpan.FromDays(7), "v1:" + Guid.NewGuid().ToString("N"), apple.Grant, initialStage,
            profile.AppleIdentities, requireReceiptAcknowledgement,
            new(context.ClientKind, context.DeviceName, context.IpAddressHash, context.UserAgentHash)), cancellationToken);
    }

    public Task<AccountDeletionOperationEntity> ResumeAppleAsync(string grantHandle, CancellationToken cancellationToken) =>
        ResumeAppleAsync(new AccountDeletionResumeRequestDto(grantHandle), cancellationToken);

    public async Task<AccountDeletionOperationEntity> ResumeAppleAsync(AccountDeletionResumeRequestDto request, CancellationToken cancellationToken)
    {
        var authorizationRequest = new AccountDeletionRequestDto("DELETE", request.AppleAuthorizationCode,
            AppleAuthorizationCodeClient: request.AppleAuthorizationCodeClient,
            AppleReauthorizationGrant: request.AppleReauthorizationGrant);
        ValidateRequest(authorizationRequest);
        var caller = currentUser.GetCurrentUser();
        var profile = await FindProfileAsync(caller, cancellationToken);
        var operation = await operations.FindForAccountAsync(profile.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Account deletion was not found.");
        if (operation.Status != "attention" || operation.Stage != "apple_exchange_uncertain"
            || operation.FailureCode != "account_deletion_apple_reauthorization_required")
            throw new AccountDeletionPendingException();
        var prepared = await PrepareAppleAsync(profile, caller, authorizationRequest, cancellationToken);
        if (prepared.Authorization is null)
            throw new AppleDeletionReauthorizationException("A linked Apple identity and fresh authorization are required.");
        var payload = payloads.Unprotect(profile.Id, operation.ProtectedPayload) with
        {
            AppleAuthorization = prepared.Authorization,
            AppleToken = null
        };
        if (!await operations.ResumeAppleAsync(operation.Id, profile.Id, prepared.Grant,
                payloads.Protect(profile.Id, payload), cancellationToken, profile.AppleIdentities))
            throw new AppleDeletionReauthorizationException("Deletion could not resume. Its original recovery deadline may have expired.");
        return (await operations.FindForAccountAsync(profile.Id, cancellationToken))!;
    }

    private async Task<AccountDeletionProfileSnapshot> FindProfileAsync(CurrentUser caller, CancellationToken cancellationToken)
    {
        return await profiles.FindAsync(caller.UserProfileId, caller.Provider, caller.SubjectId, cancellationToken)
            ?? throw new KeyNotFoundException("Kanban account was not found.");
    }

    private async Task<PreparedAppleInput> PrepareAppleAsync(AccountDeletionProfileSnapshot profile, CurrentUser caller,
        AccountDeletionRequestDto request, CancellationToken cancellationToken)
    {
        var identities = profile.AppleIdentities.Select(identity => new AppleTokenRevocationIdentity(identity.Issuer, identity.Subject)).ToArray();
        if (identities.Length == 0) return new(null, null);
        if (!string.IsNullOrWhiteSpace(request.AppleReauthorizationGrant))
        {
            var prepared = await appleGrants.PrepareAsync(profile.Id, caller.SessionKey ?? string.Empty,
                request.AppleReauthorizationGrant, cancellationToken);
            return new(ToRequest(prepared.Authorization), new(prepared.GrantId, prepared.UserSessionId, prepared.SessionKey));
        }
        if (string.IsNullOrWhiteSpace(request.AppleAuthorizationCode))
            throw new AppleDeletionReauthorizationException("Sign in with Apple again before requesting account deletion.");
        return new(new(request.AppleAuthorizationCode, request.AppleAuthorizationCodeClient, identities), null);
    }

    private static AppleTokenRevocationRequest ToRequest(AppleDeletionAuthorization authorization) =>
        new(authorization.AuthorizationCode, authorization.AuthorizationCodeClient, [authorization.ExpectedIdentity]);

    private static void ValidateRequest(AccountDeletionRequestDto request)
    {
        if (request.Confirmation != "DELETE") throw new AccountDeletionConfirmationException();
        if (!string.IsNullOrWhiteSpace(request.AppleAuthorizationCode) && !string.IsNullOrWhiteSpace(request.AppleReauthorizationGrant))
            throw new AppleDeletionReauthorizationException("Supply either an Apple reauthorization grant or an authorization code, not both.");
        if (request.AppleAuthorizationCode?.Length > 16_000 || request.AppleReauthorizationGrant?.Length > 512)
            throw new AppleDeletionReauthorizationException("Apple deletion authorization exceeds its permitted size.");
        if (request.AppleAuthorizationCodeClient is not null and not "ios" and not "web")
            throw new AppleDeletionReauthorizationException("Unsupported Apple authorization client.");
    }

    private sealed record PreparedAppleInput(AppleTokenRevocationRequest? Authorization, AccountDeletionGrantClaim? Grant);
}

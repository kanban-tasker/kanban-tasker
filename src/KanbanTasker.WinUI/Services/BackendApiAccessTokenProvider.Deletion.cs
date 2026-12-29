using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using KanbanTasker.Api.Client;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;

namespace KanbanTasker.WinUI.Services;

public sealed partial class BackendApiAccessTokenProvider : IClientAccountDeletionSessionControl, IAccountDeletionConflictObserver
{
    public event Action<ClientAccountDeletionOwner>? AccountDeletionRecoveryRequested;
    private DateTimeOffset _lastDeletionRecoveryNotice;
    private long _deletionRecoveryNoticeGeneration = -1;

    public void HandleAccountDeletionInProgress(string? requestAccessToken, long? authenticationGeneration)
    {
        ClientAccountDeletionOwner owner;
        lock (_sessionStateLock)
        {
            var session = ReadSession();
            if (authenticationGeneration != _authenticationGeneration || string.IsNullOrWhiteSpace(requestAccessToken)
                || session?.AccessToken != requestAccessToken) return;
            if (_deletionRecoveryNoticeGeneration == _authenticationGeneration
                && _lastDeletionRecoveryNotice.AddSeconds(30) > DateTimeOffset.UtcNow) return;
            _lastDeletionRecoveryNotice = DateTimeOffset.UtcNow;
            _deletionRecoveryNoticeGeneration = _authenticationGeneration;
            owner = new(session.User.Id, _authenticationGeneration);
        }
        AccountDeletionRecoveryRequested?.Invoke(owner);
    }

    public async Task<string> ReauthorizeDeletionAsync(ClientAccountDeletionOwner owner, CancellationToken cancellationToken)
    {
        VerifyDeletionOwner(owner);
        using var timeout = CreateIdentityTimeout(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(WinUiAppleReturnUrl,
            ExternalAuthOperation.AccountDeletionReauthorization, timeout.Token);
        var accessToken = await RequireAccessTokenAsync(timeout.Token, owner.AuthenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/apple/deletion-reauthorization")
        {
            Content = JsonContent.Create(new ProviderConnectRequestDto { ReturnUrl = attempt.ReturnUrl, ClientKind = AuthClientKinds.WinUi })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, timeout.Token);
        await EnsureSuccessAsync(response, timeout.Token);
        var authorization = await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(timeout.Token)
            ?? throw new InvalidOperationException("Apple verification did not return a browser destination.");
        if (!await LaunchIdentityBrowserAsync(authorization.AuthorizeUrl, owner.AuthenticationGeneration, timeout.Token))
            throw new InvalidOperationException("Apple verification could not be opened in your browser.");
        var grant = await attempt.Completion;
        VerifyDeletionOwner(owner);
        return grant;
    }

    public void CommitRecoveryState(ClientAccountDeletionOwner owner, Action commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_sessionStateLock)
        {
            VerifyDeletionOwner(owner);
            commit();
            VerifyDeletionOwner(owner);
        }
    }

    public void CompleteDeletedAccount(ClientAccountDeletionOwner owner)
    {
        lock (_sessionStateLock)
        {
            VerifyDeletionOwner(owner);
            ClearSession(BackendSessionChangeReason.AccountDeleted, expectedAuthenticationGeneration: owner.AuthenticationGeneration);
        }
    }

    private void VerifyDeletionOwner(ClientAccountDeletionOwner owner)
    {
        if (_authenticationGeneration != owner.AuthenticationGeneration
            || ReadSession()?.User is { } current && current.Id != owner.AccountId)
            throw new OperationCanceledException("The account changed during deletion recovery.");
    }
}

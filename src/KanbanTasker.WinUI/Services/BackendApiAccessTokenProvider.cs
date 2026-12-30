using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Services.Billing;
using Microsoft.Extensions.Configuration;
using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace KanbanTasker.WinUI.Services;

public sealed partial class BackendApiAccessTokenProvider(
    IConfiguration configuration,
    ISettingsService settings,
    IBillingBrowserLauncher browserLauncher,
    IExternalAuthReturnCoordinator externalAuthReturnCoordinator,
    Configuration.ClientEnvironmentOptions clientEnvironment) : IApiAccessTokenProvider, IBackendSessionService
{
    private readonly bool _localOnly = clientEnvironment.ProtocolScheme == "kanban-community"
        && clientEnvironment.SettingsNamespace == "Community" && !configuration.GetValue("CloudWorkspace:Enabled", true);

    public const string SessionSettingKey = "CloudWorkspace.KanbanSession";
    private const string WindowsPushDeviceIdSetting = "CloudPush.Windows.DeviceId";
    private string WinUiAppleReturnUrl => clientEnvironment.BuildProtocolUrl("auth/apple");
    private string WinUiGoogleReturnUrl => clientEnvironment.BuildProtocolUrl("auth/google");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sessionStateLock = new();
    private long _sessionGeneration;
    private long _authenticationGeneration;
    private CancellationTokenSource _identityLifetime = new();

    public event EventHandler<BackendSessionChangedEventArgs>? SessionChanged;

    public long AuthenticationGeneration { get { lock (_sessionStateLock) return _authenticationGeneration; } }

    public AuthUserDto? GetRememberedUser() => ReadSession()?.User;

    public void CommitAccountState(int accountId, long authenticationGeneration, Action commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_sessionStateLock)
        {
            void Verify()
            {
                if (_authenticationGeneration != authenticationGeneration || ReadSession()?.User.Id != accountId)
                    throw new OperationCanceledException("The cloud account changed before the local state could be committed.");
            }
            Verify();
            commit();
            // Also detect a synchronous settings callback that reentered session invalidation.
            Verify();
        }
    }

    public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
        GetAccessTokenCoreAsync(cancellationToken);

    public void HandleEnvironmentAccessDenied() =>
        ClearSession(BackendSessionChangeReason.EnvironmentAccessDenied);

    public void HandleEnvironmentAccessDenied(string? requestAccessToken)
    {
        if (!string.IsNullOrWhiteSpace(requestAccessToken))
            ClearSession(BackendSessionChangeReason.EnvironmentAccessDenied, requestAccessToken);
    }

    long? IApiAccessTokenProvider.AuthenticationGeneration => AuthenticationGeneration;

    public void HandleEnvironmentAccessDenied(string? requestAccessToken, long? authenticationGeneration)
    {
        if (!string.IsNullOrWhiteSpace(requestAccessToken) && authenticationGeneration is not null)
            ClearSession(BackendSessionChangeReason.EnvironmentAccessDenied, requestAccessToken, authenticationGeneration);
    }

    private async Task<string?> GetAccessTokenCoreAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            return await GetAccessTokenUnderGateAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    // Caller owns _gate for both token refresh and any session-changing request.
    private async Task<string?> GetAccessTokenUnderGateAsync()
    {
        AuthSessionDto? session;
        long authenticationGeneration;
        lock (_sessionStateLock)
        {
            session = ReadSession();
            authenticationGeneration = _authenticationGeneration;
        }
        if (session != null && IsFresh(session.AccessTokenExpiresAt))
        {
            return session.AccessToken;
        }

        if (session != null && IsFresh(session.RefreshTokenExpiresAt))
        {
            var expectedAccessToken = session.AccessToken;
            var expectedRefreshToken = session.RefreshToken;
            try
            {
                session = await RefreshKanbanSessionAsync(session.RefreshToken, CancellationToken.None);
                SaveSession(session, BackendSessionChangeReason.TokenRefreshed, expectedAccessToken,
                    expectedAuthenticationGeneration: authenticationGeneration,
                    expectedRefreshToken: expectedRefreshToken);
                return session.AccessToken;
            }
            catch (UnauthorizedAccessException)
            {
                ClearSession(BackendSessionChangeReason.Invalidated, expectedAccessToken,
                    authenticationGeneration, expectedRefreshToken);
                return null;
            }
            catch (CloudEnvironmentAccessDeniedException)
            {
                ClearSession(BackendSessionChangeReason.EnvironmentAccessDenied, expectedAccessToken,
                    authenticationGeneration, expectedRefreshToken);
                throw;
            }
        }

        ClearSession(BackendSessionChangeReason.Invalidated);
        return null;
    }

    public Task<AuthSessionDto> SignInWithMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default) =>
        CompleteSignInAsync(() => ExchangeMicrosoftTokenAsync(microsoftAccessToken, cancellationToken), cancellationToken);

    private async Task<AuthSessionDto> CompleteSignInAsync(Func<Task<AuthSessionDto>> exchange, CancellationToken cancellationToken,
        long? authenticationGeneration = null)
    {
        if (authenticationGeneration is not null) VerifyAuthenticationOwner(authenticationGeneration.Value);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (authenticationGeneration is not null) VerifyAuthenticationOwner(authenticationGeneration.Value);
            long generation;
            lock (_sessionStateLock) generation = _sessionGeneration;
            using var cancellation = cancellationToken.Register(() =>
            {
                // Cancellation and persistence share one commit boundary. Once a
                // session commits, later cancellation cannot erase that session.
                lock (_sessionStateLock)
                    if (_sessionGeneration == generation) _sessionGeneration++;
            });
            var session = await exchange();
            SaveSession(session, BackendSessionChangeReason.SignedIn,
                expectedGeneration: generation, cancellationToken: cancellationToken,
                expectedAuthenticationGeneration: authenticationGeneration);
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AuthSessionDto> SignInWithAppleAsync(CancellationToken cancellationToken = default)
    {
        var authenticationGeneration = AuthenticationGeneration;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiAppleReturnUrl, ExternalAuthOperation.SignIn, timeout.Token);
        var authorizeUrl = BuildAppleAuthorizeUrl(attempt.ReturnUrl, "winui");
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorizeUrl, authenticationGeneration, timeout.Token))
        {
            throw new InvalidOperationException("Apple sign-in could not be opened in your browser.");
        }

        var code = await attempt.Completion;
        return await CompleteBrowserSignInAsync(code, timeout.Token, authenticationGeneration);
    }

    public bool UsesServerSignIn => clientEnvironment.ProtocolScheme == "kanban-community"
        && clientEnvironment.SettingsNamespace == "Community";

    public async Task<AuthSessionDto> SignInWithServerAsync(CancellationToken cancellationToken = default)
    {
        if (!UsesServerSignIn) throw new InvalidOperationException("Server sign-in is unavailable.");
        var generation = AuthenticationGeneration;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            clientEnvironment.BuildProtocolUrl("auth/callback"), ExternalAuthOperation.SignIn, timeout.Token);
        var verifier = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
        var challenge = System.Buffers.Text.Base64Url.EncodeToString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(verifier)));
        var baseUrl = BackendAddressResolver.Resolve(configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false)).TrimEnd('/');
        var url = $"{baseUrl}/signin/native{new Uri(attempt.ReturnUrl).Query}&platform=winui&challenge={challenge}";
        if (!await LaunchIdentityBrowserAsync(url, generation, timeout.Token))
            throw new InvalidOperationException("Could not open the browser.");
        var ticket = await attempt.Completion;
        return await CompleteBrowserSignInAsync($"native.{ticket}.{verifier}", timeout.Token, generation);
    }

    public async Task<AuthSessionDto> SignInWithGoogleAsync(CancellationToken cancellationToken = default)
    {
        var authenticationGeneration = AuthenticationGeneration;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiGoogleReturnUrl, ExternalAuthOperation.SignIn, timeout.Token);
        var authorizeUrl = BuildGoogleAuthorizeUrl(attempt.ReturnUrl, AuthClientKinds.WinUi);
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorizeUrl, authenticationGeneration, timeout.Token))
        {
            throw new InvalidOperationException("Google sign-in could not be opened in your browser.");
        }

        var code = await attempt.Completion;
        return await CompleteBrowserSignInAsync(code, timeout.Token, authenticationGeneration);
    }

    private async Task<bool> LaunchIdentityBrowserAsync(string url, long generation, CancellationToken cancellationToken)
    {
        if (_localOnly) return false;
        bool IsCurrent() => !cancellationToken.IsCancellationRequested && AuthenticationGeneration == generation;
        cancellationToken.ThrowIfCancellationRequested();
        VerifyAuthenticationOwner(generation);
        var launched = await browserLauncher.LaunchAsync(url, IsCurrent);
        cancellationToken.ThrowIfCancellationRequested();
        VerifyAuthenticationOwner(generation);
        return launched;
    }

    public Task<AuthSessionDto> CompleteAppleSignInAsync(string code, CancellationToken cancellationToken = default) =>
        CompleteBrowserSignInAsync(code, cancellationToken);

    private Task<AuthSessionDto> CompleteBrowserSignInAsync(string code, CancellationToken cancellationToken,
        long? authenticationGeneration = null) =>
        CompleteSignInAsync(() => ExchangeBrowserCodeAsync(code, cancellationToken), cancellationToken, authenticationGeneration);

    public async Task<AuthUserDto?> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var generation = AuthenticationGeneration;
        var accessToken = await GetAccessTokenAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return null;
        }

        if (AuthenticationGeneration != generation)
            throw new OperationCanceledException("The account status request is no longer current.");

        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
        {
            ClearSession(BackendSessionChangeReason.Invalidated, accessToken, generation);
            return ReadUserAfterStaleDenial(generation);
        }

        try
        {
            await EnsureSuccessAsync(response, cancellationToken);
        }
        catch (CloudEnvironmentAccessDeniedException)
        {
            ClearSession(BackendSessionChangeReason.EnvironmentAccessDenied, accessToken, generation);
            var refreshedUser = ReadUserAfterStaleDenial(generation);
            if (refreshedUser is not null) return refreshedUser;
            throw;
        }
        var user = await response.Content.ReadFromJsonAsync<AuthUserDto>(cancellationToken);
        lock (_sessionStateLock)
        {
            if (_authenticationGeneration != generation || user?.Id != ReadSession()?.User.Id)
                throw new OperationCanceledException("The account status request is no longer current.");
            return user;
        }
    }

    private AuthUserDto? ReadUserAfterStaleDenial(long generation)
    {
        lock (_sessionStateLock)
            // Successful invalidation advances the generation. Only a normal
            // same-account token rotation can leave this request's owner intact.
            return _authenticationGeneration == generation ? ReadSession()?.User : null;
    }

    public async Task<IdentityLinkResponseDto> LinkMicrosoftAsync(string microsoftAccessToken, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        var accessToken = await RequireAccessTokenAsync(cancellationToken, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/identities/microsoft/link")
        {
            Content = JsonContent.Create(new MicrosoftIdentityLinkRequestDto { AccessToken = microsoftAccessToken })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<IdentityLinkResponseDto>(cancellationToken))!;
    }

    public async Task<IdentityLinkResponseDto> LinkAppleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        using var timeout = CreateIdentityTimeout(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiAppleReturnUrl, ExternalAuthOperation.Link, timeout.Token);
        var accessToken = await RequireAccessTokenAsync(timeout.Token, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/identities/apple/link")
        {
            Content = JsonContent.Create(new ProviderConnectRequestDto
            {
                ReturnUrl = attempt.ReturnUrl,
                ClientKind = "winui"
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, timeout.Token);
        await EnsureSuccessAsync(response, timeout.Token);
        var authorize = (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(timeout.Token))!;
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorize.AuthorizeUrl, authenticationGeneration.Value, timeout.Token))
        {
            throw new InvalidOperationException("Apple sign-in could not be opened in your browser.");
        }

        var result = await attempt.Completion;
        var user = (await GetCurrentUserAsync(timeout.Token))
            ?? throw new InvalidOperationException("Apple was linked, but the Kanban account could not be refreshed.");
        return new IdentityLinkResponseDto
        {
            User = user,
            Result = result
        };
    }

    public async Task<IdentityReauthorizationGrantDto> ReauthorizeIdentityUnlinkWithMicrosoftAsync(
        int identityId,
        string microsoftAccessToken,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        var accessToken = await RequireAccessTokenAsync(cancellationToken, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"api/v1/auth/identities/{identityId}/unlink/reauthorization/microsoft")
        {
            Content = JsonContent.Create(new IdentityReauthorizationRequestDto
            {
                AccessToken = microsoftAccessToken,
                ClientKind = AuthClientKinds.WinUi,
                DeviceName = Environment.MachineName
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<IdentityReauthorizationGrantDto>(cancellationToken))!;
    }

    public async Task<IdentityLinkResponseDto> LinkGoogleAsync(CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        using var timeout = CreateIdentityTimeout(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiGoogleReturnUrl, ExternalAuthOperation.Link, timeout.Token);
        var authorize = await CreateAuthenticatedProviderAuthorizeAsync(
            "api/v1/auth/identities/google/link/authorize",
            attempt.ReturnUrl,
            timeout.Token, authenticationGeneration);
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorize.AuthorizeUrl, authenticationGeneration.Value, timeout.Token))
        {
            throw new InvalidOperationException("Google sign-in could not be opened in your browser.");
        }

        var result = await attempt.Completion;
        var user = (await GetCurrentUserAsync(timeout.Token))
            ?? throw new InvalidOperationException("Google was linked, but the Kanban account could not be refreshed.");
        return new IdentityLinkResponseDto { User = user, Result = result };
    }

    public async Task<string> ReauthorizeIdentityUnlinkWithAppleAsync(
        int identityId,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        using var timeout = CreateIdentityTimeout(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiAppleReturnUrl, ExternalAuthOperation.IdentityReauthorization, timeout.Token);
        var accessToken = await RequireAccessTokenAsync(timeout.Token, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"api/v1/auth/identities/{identityId}/unlink/reauthorization/apple")
        {
            Content = JsonContent.Create(new ProviderConnectRequestDto
            {
                ReturnUrl = attempt.ReturnUrl,
                ClientKind = AuthClientKinds.WinUi
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, timeout.Token);
        await EnsureSuccessAsync(response, timeout.Token);
        var authorize = (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(timeout.Token))!;
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorize.AuthorizeUrl, authenticationGeneration.Value, timeout.Token))
        {
            throw new InvalidOperationException("Apple verification could not be opened in your browser.");
        }

        return await attempt.Completion;
    }

    public async Task<BackendIdentityUnlinkResult> UnlinkIdentityAsync(
        int identityId,
        string reauthorizationGrant,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        var generation = authenticationGeneration ?? AuthenticationGeneration;
        VerifyAuthenticationOwner(generation);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            VerifyAuthenticationOwner(generation);
            var accessToken = await GetAccessTokenUnderGateAsync();
            if (string.IsNullOrWhiteSpace(accessToken))
                throw new UnauthorizedAccessException("Sign in before managing sign-in methods.");
            VerifyAuthenticationOwner(generation);
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"api/v1/auth/identities/{identityId}/unlink")
            {
                Content = JsonContent.Create(new IdentityUnlinkRequestDto
                {
                    ReauthorizationGrant = reauthorizationGrant,
                    ClientKind = AuthClientKinds.WinUi,
                    DeviceName = Environment.MachineName
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var session = (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
            // The async gate orders replacement sign-ins; the state lock also fences
            // synchronous environment invalidation while the request was in flight.
            var committedGeneration = SaveSession(session, BackendSessionChangeReason.IdentityChanged, accessToken,
                expectedAuthenticationGeneration: generation);
            return new(session.User, committedGeneration);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> ReauthorizeIdentityUnlinkWithGoogleAsync(
        int identityId,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        using var timeout = CreateIdentityTimeout(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var attempt = externalAuthReturnCoordinator.BeginAttempt(
            WinUiGoogleReturnUrl, ExternalAuthOperation.IdentityReauthorization, timeout.Token);
        var authorize = await CreateAuthenticatedProviderAuthorizeAsync(
            $"api/v1/auth/identities/{identityId}/unlink/reauthorization/google/authorize",
            attempt.ReturnUrl,
            timeout.Token, authenticationGeneration);
        timeout.Token.ThrowIfCancellationRequested();
        if (!await LaunchIdentityBrowserAsync(authorize.AuthorizeUrl, authenticationGeneration.Value, timeout.Token))
        {
            throw new InvalidOperationException("Google verification could not be opened in your browser.");
        }

        return await attempt.Completion;
    }

    public async Task<AuthUserDto> UpdateBillingContactAsync(string email, CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        var accessToken = await RequireAccessTokenAsync(cancellationToken, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Patch, "api/v1/auth/billing-contact")
        {
            Content = JsonContent.Create(new BillingContactUpdateRequestDto { Email = email })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthUserDto>(cancellationToken))!;
    }

    public async Task<AccountDeletionSummaryDto?> GetAccountDeletionSummaryAsync(CancellationToken cancellationToken = default)
    {
        var accessToken = await RequireAccessTokenAsync(cancellationToken);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/v1/account/deletion");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<AccountDeletionSummaryDto>(cancellationToken);
    }

    public async Task<AccountDeletionResultDto> DeleteAccountAsync(
        AccountDeletionRequestDto requestDto,
        CancellationToken cancellationToken = default, long? authenticationGeneration = null)
    {
        authenticationGeneration ??= AuthenticationGeneration;
        VerifyAuthenticationOwner(authenticationGeneration.Value);
        var accessToken = await RequireAccessTokenAsync(cancellationToken, authenticationGeneration);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (ReadSession()?.AccessToken != accessToken)
                throw new InvalidOperationException("The cloud session changed. Review account deletion again.");
            VerifyAuthenticationOwner(authenticationGeneration.Value);
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/account/deletion")
            {
                Content = JsonContent.Create(requestDto)
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, cancellationToken);
            await EnsureSuccessAsync(response, cancellationToken);
            var result = (await response.Content.ReadFromJsonAsync<AccountDeletionResultDto>(cancellationToken))!;
            // Serialize with token refresh/sign-in so an old completion cannot restore
            // deleted credentials or erase a later account's session.
            if (result.Deleted) ClearSession(BackendSessionChangeReason.AccountDeleted, accessToken, authenticationGeneration);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = ReadSession();
            if (session == null) return;
            try
            {
                await UnregisterWindowsPushEndpointAsync(session.AccessToken, cancellationToken);
                using var client = CreateClient();
                using var response = await client.PostAsJsonAsync("api/v1/auth/session/logout", new AuthLogoutRequestDto
                {
                    RefreshToken = session.RefreshToken
                }, cancellationToken);
                await EnsureSuccessAsync(response, cancellationToken);
            }
            finally
            {
                // Clear even when offline, but only after remote cleanup has finished:
                // SignedOut cancels UI work, and must not cancel its own logout request.
                // The gate prevents a queued sign-in/refresh from being erased here.
                ClearSession(BackendSessionChangeReason.SignedOut);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task UnregisterWindowsPushEndpointAsync(string accessToken, CancellationToken cancellationToken)
    {
        var deviceId = settings.Get(WindowsPushDeviceIdSetting, string.Empty);
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            return;
        }

        try
        {
            using var client = CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/notifications/push/endpoints/unregister")
            {
                Content = JsonContent.Create(new UnregisterNotificationPushEndpointRequestDto
                {
                    Provider = "wns",
                    DeviceId = deviceId
                })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, cancellationToken);
            if (response.StatusCode != System.Net.HttpStatusCode.Unauthorized)
            {
                await EnsureSuccessAsync(response, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Sign-out must still clear the local session even if endpoint cleanup is unavailable.
        }
    }

    private AuthSessionDto? ReadSession()
    {
        if (_localOnly) return null;
        lock (_sessionStateLock)
            return settings.Get<AuthSessionDto?>(SessionSettingKey, null);
    }

    private CancellationTokenSource CreateIdentityTimeout(CancellationToken cancellationToken)
    {
        lock (_sessionStateLock)
        {
            if (ReadSession() is null) throw new InvalidOperationException("Sign in before managing sign-in methods.");
            return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _identityLifetime.Token);
        }
    }

    private long SaveSession(AuthSessionDto session, BackendSessionChangeReason reason, string? expectedAccessToken = null,
        long? expectedGeneration = null, CancellationToken cancellationToken = default,
        long? expectedAuthenticationGeneration = null, string? expectedRefreshToken = null)
    {
        CancellationTokenSource? previousIdentityLifetime = null;
        long committedAuthenticationGeneration;
        lock (_sessionStateLock)
        {
            var currentSession = ReadSession();
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedGeneration is not null && expectedGeneration != _sessionGeneration)
                throw new OperationCanceledException("The sign-in attempt is no longer current.");
            if (expectedAccessToken is not null &&
                (currentSession?.AccessToken != expectedAccessToken || currentSession?.User.Id != session.User.Id))
                throw new InvalidOperationException("The cloud session changed. Sign in again before continuing.");
            if (expectedAuthenticationGeneration is not null && expectedAuthenticationGeneration != _authenticationGeneration)
                throw new OperationCanceledException("The initiating cloud session is no longer current.");
            if (expectedRefreshToken is not null && currentSession?.RefreshToken != expectedRefreshToken)
                throw new OperationCanceledException("The refresh attempt is no longer current.");
            if (reason != BackendSessionChangeReason.TokenRefreshed)
                settings.Set(Auth.ExternalAuthReturnCoordinator.FeedbackScopeSetting, Guid.NewGuid().ToString("N"));
            settings.Set(SessionSettingKey, session);
            _sessionGeneration++;
            if (reason != BackendSessionChangeReason.TokenRefreshed)
            {
                _authenticationGeneration++;
                previousIdentityLifetime = _identityLifetime;
                _identityLifetime = new();
            }
            committedAuthenticationGeneration = _authenticationGeneration;
        }
        CancelIdentityLifetime(previousIdentityLifetime);
        SessionChanged?.Invoke(this, new BackendSessionChangedEventArgs(reason));
        return committedAuthenticationGeneration;
    }

    private void ClearSession(BackendSessionChangeReason reason, string? expectedAccessToken = null,
        long? expectedAuthenticationGeneration = null, string? expectedRefreshToken = null)
    {
        bool hadSession;
        CancellationTokenSource previousIdentityLifetime;
        lock (_sessionStateLock)
        {
            var session = ReadSession();
            if (expectedAccessToken is not null && session?.AccessToken != expectedAccessToken) return;
            if (expectedAuthenticationGeneration is not null && _authenticationGeneration != expectedAuthenticationGeneration) return;
            if (expectedRefreshToken is not null && session?.RefreshToken != expectedRefreshToken) return;
            hadSession = session is not null;
            settings.Set(Auth.ExternalAuthReturnCoordinator.FeedbackScopeSetting, Guid.NewGuid().ToString("N"));
            settings.Set<string>(SessionSettingKey, string.Empty);
            _sessionGeneration++;
            previousIdentityLifetime = _identityLifetime;
            _identityLifetime = new();
            _authenticationGeneration++;
        }
        CancelIdentityLifetime(previousIdentityLifetime);
        if (hadSession)
        {
            SessionChanged?.Invoke(this, new BackendSessionChangedEventArgs(reason));
        }
    }

    private static void CancelIdentityLifetime(CancellationTokenSource? lifetime)
    {
        if (lifetime is null) return;
        lifetime.Cancel();
        lifetime.Dispose();
    }

    private async Task<AuthSessionDto> ExchangeMicrosoftTokenAsync(string microsoftAccessToken, CancellationToken cancellationToken)
    {
        using var client = CreateSessionClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/auth/microsoft/exchange")
        {
            Content = JsonContent.Create(new AuthSessionRequestDto
            {
                ClientKind = "winui",
                DeviceName = Environment.MachineName
            })
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", microsoftAccessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
    }

    private async Task<AuthSessionDto> RefreshKanbanSessionAsync(
        string refreshToken,
        CancellationToken cancellationToken)
    {
        using var client = CreateSessionClient();
        HttpResponseMessage response;
        try
        {
            response = await client.PostAsJsonAsync("api/v1/auth/session/refresh", new AuthRefreshRequestDto
            {
                RefreshToken = refreshToken,
                ClientKind = "winui",
                DeviceName = Environment.MachineName
            }, cancellationToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CloudSessionRefreshUnavailableException("Kanban Tasker cloud did not respond in time. Check your connection and try again.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new CloudSessionRefreshUnavailableException("Kanban Tasker could not reach the cloud service. Check your connection and try again.", ex);
        }

        using (response)
        {
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
            {
                throw new UnauthorizedAccessException("Cloud session expired.");
            }

            try
            {
                await EnsureSuccessAsync(response, cancellationToken);
                return (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
            }
            catch (KanbanApiException ex)
            {
                throw new CloudSessionRefreshUnavailableException("Kanban Tasker could not refresh your cloud session. Check your connection and try again.", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new CloudSessionRefreshUnavailableException("Kanban Tasker could not reach the cloud service. Check your connection and try again.", ex);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CloudSessionRefreshUnavailableException("Kanban Tasker cloud did not respond in time. Check your connection and try again.", ex);
            }
        }
    }

    private async Task<AuthSessionDto> ExchangeBrowserCodeAsync(string code, CancellationToken cancellationToken)
    {
        using var client = CreateSessionClient();
        using var response = await client.PostAsJsonAsync("api/v1/auth/session/exchange-code", new AuthCodeExchangeRequestDto
        {
            Code = code,
            ClientKind = "winui",
            DeviceName = Environment.MachineName
        }, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<AuthSessionDto>(cancellationToken))!;
    }

    private void VerifyAuthenticationOwner(long generation)
    {
        if (generation != AuthenticationGeneration)
            throw new OperationCanceledException("The initiating cloud session is no longer current.");
    }

    private async Task<string> RequireAccessTokenAsync(CancellationToken cancellationToken, long? authenticationGeneration = null)
    {
        var generation = authenticationGeneration ?? AuthenticationGeneration;
        VerifyAuthenticationOwner(generation);
        var accessToken = await GetAccessTokenCoreAsync(cancellationToken);
        VerifyAuthenticationOwner(generation);
        if (string.IsNullOrWhiteSpace(accessToken))
        {
            throw new UnauthorizedAccessException("Sign in before managing sign-in methods.");
        }

        return accessToken;
    }

    private string BuildAppleAuthorizeUrl(string returnUrl, string clientKind)
    {
        var baseUrl = BackendAddressResolver.Resolve(
            configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false)).TrimEnd('/');
        return $"{baseUrl}/api/v1/auth/apple/authorize?returnUrl={Uri.EscapeDataString(returnUrl)}&clientKind={Uri.EscapeDataString(clientKind)}";
    }

    private string BuildGoogleAuthorizeUrl(string returnUrl, string clientKind)
    {
        var baseUrl = BackendAddressResolver.Resolve(
            configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false)).TrimEnd('/');
        return $"{baseUrl}/api/v1/auth/google/authorize?returnUrl={Uri.EscapeDataString(returnUrl)}&clientKind={Uri.EscapeDataString(clientKind)}";
    }

    private async Task<ProviderAuthorizeUrlDto> CreateAuthenticatedProviderAuthorizeAsync(
        string route,
        string returnUrl,
        CancellationToken cancellationToken, long? authenticationGeneration = null)
    {
        var accessToken = await RequireAccessTokenAsync(cancellationToken, authenticationGeneration);
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = JsonContent.Create(new ProviderConnectRequestDto
            {
                ReturnUrl = returnUrl,
                ClientKind = AuthClientKinds.WinUi
            })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<ProviderAuthorizeUrlDto>(cancellationToken))!;
    }

    // A local choice never requires a token refresh, sign-in prompt, retry or offline queue.
    internal async Task TryReportStayLocalAsync(int userId, long authenticationGeneration)
    {
        try
        {
            string accessToken;
            CancellationToken lifetime;
            lock (_sessionStateLock)
            {
                var session = ReadSession();
                if (_authenticationGeneration != authenticationGeneration || session?.User.Id != userId
                    || string.IsNullOrWhiteSpace(session.AccessToken) || !IsFresh(session.AccessTokenExpiresAt)) return;
                accessToken = session.AccessToken;
                lifetime = _identityLifetime.Token;
            }

            using var client = CreateSessionClient();
            if (!client.BaseAddress!.IsLoopback && NetworkInformation.GetInternetConnectionProfile()?.GetNetworkConnectivityLevel()
                != NetworkConnectivityLevel.InternetAccess) return;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/v1/account/workspace-choice")
            {
                Content = JsonContent.Create(new { choice = "stay-local" })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The local decision has already been applied. Reporting must never change account or migration state.
        }
    }

    private HttpClient CreateSessionClient()
    {
        // These POSTs must reach only the configured API. A 307 or 308 can replay the body.
        var client = CreateClient(allowAutoRedirect: false);
        client.DefaultRequestHeaders.Add("X-Kanban-Platform", "windows");
        return client;
    }

    private HttpClient CreateClient(bool allowAutoRedirect = true)
    {
        if (_localOnly) throw new InvalidOperationException("Server access is disabled for this installation.");
        var baseUrl = BackendAddressResolver.Resolve(
            configuration["Backend:BaseUrl"],
            configuration.GetValue("Backend:UseHttpsForLocalApi", false));
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = allowAutoRedirect })
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(configuration.GetValue("Backend:TimeoutSeconds", 10))
        };
    }

    private static bool IsFresh(DateTimeOffset expiresAt) => expiresAt > DateTimeOffset.UtcNow.AddMinutes(1);

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var exception = await KanbanApiException.FromResponseAsync(response, cancellationToken);
            if (CloudEnvironmentAccessDeniedException.Matches(exception))
            {
                throw new CloudEnvironmentAccessDeniedException(exception);
            }

            throw exception;
        }
    }
}

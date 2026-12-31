using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using KanbanTasker.Api.Auth;
using KanbanTasker.DataAccess;
using KanbanTasker.DataAccess.Entities;
using KanbanTasker.DataAccess.Queries;
using KanbanTasker.Shared.Dto;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace KanbanTasker.Api.MicrosoftTodo;

public sealed partial class MicrosoftTodoConnectionService(
    IDbContextFactory<KanbanDbContext> dbContextFactory,
    IDataProtectionProvider dataProtectionProvider,
    HttpClient httpClient,
    IHttpContextAccessor httpContextAccessor,
    IOptions<MicrosoftTodoOAuthOptions> options,
    ILogger<MicrosoftTodoConnectionService>? logger = null)
{
    private static readonly string[] OAuthScopes = ["openid", "profile", "email", "offline_access", "User.Read", "Tasks.ReadWrite"];
    private readonly IDataProtector _tokenProtector = dataProtectionProvider.CreateProtector("KanbanTasker.MicrosoftTodoConnection.v1");

    public async Task<ProviderAuthorizeUrlDto> CreateConnectUrlAsync(
        int userProfileId,
        string returnUrl,
        string clientKind,
        CancellationToken cancellationToken = default)
    {
        var configured = EnsureConfigured();
        var safeReturnUrl = ValidateReturnUrl(returnUrl, configured);
        var state = CreateRandomToken();
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var generation = Guid.NewGuid();
        var connectionState = await db.MicrosoftTodoConnectionStates.SingleOrDefaultAsync(row => row.UserProfileId == userProfileId, cancellationToken);
        if (connectionState is null)
        {
            connectionState = new MicrosoftTodoConnectionStateEntity { UserProfileId = userProfileId };
            db.MicrosoftTodoConnectionStates.Add(connectionState);
        }

        connectionState.Generation = generation;
        var connection = await db.MicrosoftTodoConnections.SingleOrDefaultAsync(row => row.UserProfileId == userProfileId, cancellationToken);
        if (connection is not null)
        {
            connection.Generation = generation;
            connection.RefreshAttempt = Guid.Empty;
            connection.RefreshLeaseExpiresAt = null;
        }

        db.AuthStates.Add(new AuthStateEntity
        {
            StateHash = KanbanAuthService.HashSecret(state),
            Provider = "microsoft-todo",
            Purpose = "connect",
            ReturnUrl = safeReturnUrl,
            ClientKind = NormalizeClientKind(clientKind),
            UserProfileId = userProfileId,
            MicrosoftTodoConnectionGeneration = generation,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10)
        });
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var query = new Dictionary<string, string?>
        {
            ["client_id"] = configured.ClientId,
            ["response_type"] = "code",
            ["redirect_uri"] = ResolveCallbackUrl(configured),
            ["response_mode"] = "query",
            ["scope"] = string.Join(' ', OAuthScopes),
            ["state"] = state,
            ["prompt"] = "select_account"
        };

        return new ProviderAuthorizeUrlDto
        {
            AuthorizeUrl = $"{Authority(configured)}/oauth2/v2.0/authorize?{BuildQuery(query)}"
        };
    }

    public async Task<string> HandleCallbackAsync(
        string code,
        string state,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
        {
            throw new UnauthorizedAccessException("Microsoft To Do authorization response was incomplete.");
        }

        var stateHash = KanbanAuthService.HashSecret(state);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var authState = await db.AuthStates.AsNoTracking().SingleOrDefaultAsync(item => item.StateHash == stateHash, cancellationToken);
        if (authState == null ||
            authState.ConsumedAt != null ||
            authState.ExpiresAt <= DateTimeOffset.UtcNow ||
            authState.UserProfileId is not > 0 || authState.MicrosoftTodoConnectionGeneration is null ||
            !authState.Provider.Equals("microsoft-todo", StringComparison.OrdinalIgnoreCase) ||
            !authState.Purpose.Equals("connect", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Microsoft To Do authorization state expired.");
        }

        // Consume before calling the provider: authorization codes must not be
        // exchanged by competing callbacks, even if the winner loses its response.
        await ConsumeConnectStateAsync(db, authState, stateHash, cancellationToken);

        var token = await ExchangeCodeAsync(code, cancellationToken);
        var identity = ReadMicrosoftIdentity(token);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, authState.UserProfileId.Value, cancellationToken);
        await UpsertConnectionAsync(db, authState.UserProfileId.Value, authState.MicrosoftTodoConnectionGeneration.Value, identity, token, cancellationToken);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsConnectionIdentityConflict(exception))
        {
            throw new MicrosoftTodoConnectionConflictException("This Microsoft To Do account is already connected to another Kanban account.");
        }
        return authState.ReturnUrl;
    }

    public async Task<string?> TryGetReturnUrlAsync(string state, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(state))
        {
            return null;
        }

        var stateHash = KanbanAuthService.HashSecret(state);
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var authState = await db.AuthStates
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.StateHash == stateHash, cancellationToken);
        return authState == null ||
               authState.ExpiresAt <= DateTimeOffset.UtcNow ||
               !authState.Provider.Equals("microsoft-todo", StringComparison.OrdinalIgnoreCase) ||
               !authState.Purpose.Equals("connect", StringComparison.OrdinalIgnoreCase)
            ? null
            : authState.ReturnUrl;
    }

    public async Task<MicrosoftTodoStatusDto> GetStatusAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.MicrosoftTodoConnections
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserProfileId == userProfileId, cancellationToken);
        if (connection == null || connection.RevokedAt != null)
        {
            return new MicrosoftTodoStatusDto
            {
                IsAvailable = false,
                RequiresMicrosoftSignIn = true,
                IsConnected = false,
                Code = "microsoft_todo_connection_required",
                Message = "Connect Microsoft To Do to import tasks."
            };
        }

        if (!CanReadConnectionTokens(connection))
        {
            return new MicrosoftTodoStatusDto
            {
                IsAvailable = false,
                RequiresMicrosoftSignIn = true,
                IsConnected = false,
                CanDisconnect = true,
                Code = "microsoft_todo_connection_required",
                Message = "Reconnect Microsoft To Do to restore access."
            };
        }

        return new MicrosoftTodoStatusDto
        {
            IsAvailable = true,
            RequiresMicrosoftSignIn = false,
            IsConnected = true,
            CanDisconnect = true,
            AccountName = AccountName(connection),
            ConnectedAt = connection.ConnectedAt,
            LastRefreshAt = connection.LastRefreshAt,
            Message = "Microsoft To Do is connected."
        };
    }

    public async Task<MicrosoftTodoStatusDto> DisconnectAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var connectionState = await db.MicrosoftTodoConnectionStates.SingleOrDefaultAsync(row => row.UserProfileId == userProfileId, cancellationToken);
        if (connectionState is not null)
        {
            connectionState.Generation = Guid.NewGuid();
        }

        var connection = await db.MicrosoftTodoConnections.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId,
            cancellationToken);
        if (connection != null)
        {
            RevokeConnection(connection);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new MicrosoftTodoStatusDto
        {
            IsAvailable = false,
            RequiresMicrosoftSignIn = true,
            IsConnected = false,
            Code = "microsoft_todo_connection_required",
            Message = "Microsoft To Do disconnected."
        };
    }

    public async Task<string> GetAccessTokenAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        MicrosoftTodoConnectionEntity connection;
        MicrosoftTodoRefreshClaim claim;
        string refreshToken;
        bool claimed;
        await using (var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken))
        {
            await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
            connection = await db.MicrosoftTodoConnections.AsNoTracking().SingleOrDefaultAsync(
                item => item.UserProfileId == userProfileId && item.RevokedAt == null, cancellationToken)
                ?? throw new MicrosoftTodoConnectionRequiredException();

            if (connection.AccessTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2))
            {
                return UnprotectConnectionToken(connection.ProtectedAccessToken);
            }

            // A missing key must not claim/revoke recoverable credentials. The
            // account lock covers admission only, never the external token call.
            refreshToken = UnprotectConnectionToken(connection.ProtectedRefreshToken);
            claim = new(connection.Id, connection.Generation, Guid.NewGuid(), connection.RefreshAttempt);
            claimed = await MicrosoftTodoRefreshOwnership.TryClaimAsync(db, claim, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }

        if (!claimed)
        {
            return await WaitForCurrentAccessTokenAsync(userProfileId, connection.Generation, cancellationToken);
        }

        return await RefreshOwnedConnectionAsync(db, connection, claim, refreshToken, cancellationToken);
    }

    private async Task<string> RefreshOwnedConnectionAsync(
        KanbanDbContext db, MicrosoftTodoConnectionEntity connection, MicrosoftTodoRefreshClaim claim,
        string refreshToken, CancellationToken cancellationToken)
    {
        var completed = false;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var refreshed = await RefreshTokenAsync(refreshToken, deadline.Token);
            completed = await CompleteRefreshAsync(db, connection, claim, refreshed, cancellationToken);
            if (!completed)
            {
                throw new MicrosoftTodoConnectionBusyException();
            }

            return refreshed.AccessToken;
        }
        catch (MicrosoftTodoConnectionRequiredException)
        {
            completed = await RevokeRefreshAsync(db, connection.UserProfileId, claim, cancellationToken);
            if (!completed)
            {
                throw new MicrosoftTodoConnectionBusyException();
            }

            throw;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MicrosoftTodoConnectionBusyException();
        }
        finally
        {
            if (!completed)
            {
                await ReleaseRefreshClaimAsync(db, claim);
            }
        }
    }

    private async Task ReleaseRefreshClaimAsync(KanbanDbContext db, MicrosoftTodoRefreshClaim claim)
    {
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await MicrosoftTodoRefreshOwnership.ReleaseAsync(db, claim, deadline.Token);
        }
        catch (Exception exception)
        {
            logger?.LogWarning("Microsoft To Do refresh ownership release failed; expiry permits recovery. ErrorType={ErrorType}", exception.GetType().Name);
        }
    }

    private async Task<string> WaitForCurrentAccessTokenAsync(int userProfileId, Guid generation, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken);
            await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await ProfileMutationLock.BeginAsync(db, userProfileId, cancellationToken);
            await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
            var current = await db.MicrosoftTodoConnections.AsNoTracking()
                .SingleOrDefaultAsync(row => row.UserProfileId == userProfileId, cancellationToken);
            if (current is null || current.RevokedAt is not null)
            {
                throw new MicrosoftTodoConnectionRequiredException();
            }

            if (current.Generation != generation)
            {
                throw new MicrosoftTodoConnectionBusyException();
            }

            if (current.AccessTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2))
            {
                return UnprotectConnectionToken(current.ProtectedAccessToken);
            }
        }

        throw new MicrosoftTodoConnectionBusyException();
    }

    private string UnprotectConnectionToken(string protectedToken)
    {
        try
        {
            return _tokenProtector.Unprotect(protectedToken);
        }
        catch (CryptographicException)
        {
            // Keep ciphertext and the provider-account binding intact: restoring a
            // missing key may recover the connection. Only an explicit disconnect or
            // provider invalid_grant revokes it. Never include token/key details.
            throw new MicrosoftTodoConnectionRequiredException("Reconnect Microsoft To Do to restore access.");
        }
    }

    private bool CanReadConnectionTokens(MicrosoftTodoConnectionEntity connection)
    {
        try
        {
            _ = UnprotectConnectionToken(connection.ProtectedRefreshToken);
            if (connection.AccessTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(2))
            {
                _ = UnprotectConnectionToken(connection.ProtectedAccessToken);
            }

            return true;
        }
        catch (MicrosoftTodoConnectionRequiredException)
        {
            return false;
        }
    }

    public async Task<string?> GetAccountNameAsync(int userProfileId, CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken);
        var connection = await db.MicrosoftTodoConnections
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserProfileId == userProfileId && item.RevokedAt == null, cancellationToken);
        return connection == null ? null : AccountName(connection);
    }

    private async Task UpsertConnectionAsync(
        KanbanDbContext db,
        int userProfileId,
        Guid generation,
        VerifiedProviderIdentity identity,
        TokenResponse token,
        CancellationToken cancellationToken)
    {
        await ProfileMutationLock.RequireActiveActorAsync(db, userProfileId, cancellationToken);
        var isCurrent = await db.MicrosoftTodoConnectionStates.AnyAsync(
            row => row.UserProfileId == userProfileId && row.Generation == generation, cancellationToken);
        if (!isCurrent)
        {
            throw new MicrosoftTodoConnectionConflictException("The connection attempt is no longer current. Start a new connection.");
        }

        var connectedElsewhere = await db.MicrosoftTodoConnections.SingleOrDefaultAsync(
            item => item.Issuer == identity.Issuer &&
                    item.Subject == identity.Subject &&
                    item.RevokedAt == null &&
                    item.UserProfileId != userProfileId,
            cancellationToken);
        if (connectedElsewhere != null)
        {
            throw new MicrosoftTodoConnectionConflictException("This Microsoft To Do account is already connected to another Kanban account.");
        }

        var connection = await db.MicrosoftTodoConnections.SingleOrDefaultAsync(
            item => item.UserProfileId == userProfileId,
            cancellationToken);
        if (connection == null)
        {
            connection = new MicrosoftTodoConnectionEntity
            {
                UserProfileId = userProfileId,
                Generation = generation,
                ConnectedAt = DateTimeOffset.UtcNow
            };
            db.MicrosoftTodoConnections.Add(connection);
        }
        else if (connection.RevokedAt == null &&
                 (!connection.Issuer.Equals(identity.Issuer, StringComparison.OrdinalIgnoreCase) ||
                  !connection.Subject.Equals(identity.Subject, StringComparison.OrdinalIgnoreCase)))
        {
            throw new MicrosoftTodoConnectionConflictException("Disconnect the current Microsoft To Do account before connecting a different one.");
        }

        connection.Issuer = identity.Issuer;
        connection.TenantId = identity.TenantId;
        connection.Subject = identity.Subject;
        connection.Email = identity.Email;
        connection.DisplayName = identity.DisplayName;
        connection.ProtectedAccessToken = _tokenProtector.Protect(token.AccessToken);
        connection.ProtectedRefreshToken = _tokenProtector.Protect(token.RefreshToken);
        connection.AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn));
        connection.LastRefreshAt = DateTimeOffset.UtcNow;
        connection.RevokedAt = null;
        // Installing callback credentials must also fence requests that read the
        // previous credentials but have not acquired a refresh lease yet.
        connection.RefreshAttempt = Guid.NewGuid();
        connection.RefreshLeaseExpiresAt = null;
    }

    private async Task<TokenResponse> ExchangeCodeAsync(string code, CancellationToken cancellationToken)
    {
        var configured = EnsureConfigured();
        var values = new Dictionary<string, string>
        {
            ["client_id"] = configured.ClientId,
            ["client_secret"] = configured.ClientSecret,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = ResolveCallbackUrl(configured),
            ["scope"] = string.Join(' ', OAuthScopes)
        };

        return await SendTokenRequestAsync(configured, values, cancellationToken);
    }

    private async Task<TokenResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var configured = EnsureConfigured();
        var values = new Dictionary<string, string>
        {
            ["client_id"] = configured.ClientId,
            ["client_secret"] = configured.ClientSecret,
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = string.Join(' ', OAuthScopes)
        };

        return await SendTokenRequestAsync(configured, values, cancellationToken);
    }

    private async Task<TokenResponse> SendTokenRequestAsync(
        MicrosoftTodoOAuthOptions configured,
        Dictionary<string, string> values,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        cancellationToken = deadline.Token;
        using var response = await httpClient.PostAsync(
            $"{Authority(configured)}/oauth2/v2.0/token",
            new FormUrlEncodedContent(values),
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized &&
                body.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
            {
                throw new MicrosoftTodoConnectionRequiredException("Reconnect Microsoft To Do to refresh permission.");
            }

            throw new InvalidOperationException($"Microsoft To Do token exchange failed with {(int)response.StatusCode}.");
        }

        var token = await response.Content.ReadFromJsonAsync<TokenResponse>(cancellationToken);
        if (token == null || string.IsNullOrWhiteSpace(token.AccessToken))
        {
            throw new InvalidOperationException("Microsoft To Do token exchange returned an empty token.");
        }

        if (string.IsNullOrWhiteSpace(token.RefreshToken) && values.ContainsKey("code"))
        {
            throw new InvalidOperationException("Microsoft To Do token exchange did not return a refresh token.");
        }

        return token;
    }

    private VerifiedProviderIdentity ReadMicrosoftIdentity(TokenResponse token)
    {
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(
            string.IsNullOrWhiteSpace(token.IdToken) ? token.AccessToken : token.IdToken);
        var subject = jwt.Claims.FirstOrDefault(claim => claim.Type == "oid")?.Value ??
                      jwt.Claims.FirstOrDefault(claim => claim.Type == "sub")?.Value ??
                      throw new UnauthorizedAccessException("Microsoft To Do token does not include a stable subject.");
        var issuer = jwt.Claims.FirstOrDefault(claim => claim.Type == "iss")?.Value ??
                     "https://login.microsoftonline.com/common/v2.0";
        var tenantId = jwt.Claims.FirstOrDefault(claim => claim.Type == "tid")?.Value ?? string.Empty;
        var email = jwt.Claims.FirstOrDefault(claim => claim.Type == "preferred_username")?.Value ??
                    jwt.Claims.FirstOrDefault(claim => claim.Type == ClaimTypes.Email)?.Value ??
                    jwt.Claims.FirstOrDefault(claim => claim.Type == "email")?.Value ??
                    string.Empty;
        var name = jwt.Claims.FirstOrDefault(claim => claim.Type == "name")?.Value ?? email;

        return new VerifiedProviderIdentity("microsoft-todo", issuer, subject, tenantId, email, !string.IsNullOrWhiteSpace(email), name);
    }

    private MicrosoftTodoOAuthOptions EnsureConfigured()
    {
        var configured = options.Value;
        if (string.IsNullOrWhiteSpace(configured.ClientId) ||
            string.IsNullOrWhiteSpace(configured.ClientSecret))
        {
            throw new InvalidOperationException("Microsoft To Do connection is not configured.");
        }

        return configured;
    }

    private string ResolveCallbackUrl(MicrosoftTodoOAuthOptions configured)
    {
        if (!string.IsNullOrWhiteSpace(configured.CallbackUrl))
        {
            return configured.CallbackUrl;
        }

        var request = httpContextAccessor.HttpContext?.Request
            ?? throw new InvalidOperationException("Cannot resolve Microsoft To Do callback URL outside an HTTP request.");
        return $"{request.Scheme}://{request.Host}/api/v1/microsoft-todo/callback";
    }

    private static string ValidateReturnUrl(string returnUrl, MicrosoftTodoOAuthOptions configured)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            throw new ArgumentException("Return URL is required.", nameof(returnUrl));
        }

        if (!ReturnUrlAllowlist.IsAllowed(
                returnUrl,
                configured.AllowedReturnUrls.Concat(configured.AllowedReturnUrlPrefixes),
                [
                    PackageDefaults.Scheme + "://microsoft-todo",
                    PackageDefaults.Scheme + "://microsoft-todo/connect"
                ]))
        {
            throw new ArgumentException("Return URL is not allowed.", nameof(returnUrl));
        }

        return returnUrl;
    }

    private static string Authority(MicrosoftTodoOAuthOptions configured)
    {
        var instance = string.IsNullOrWhiteSpace(configured.Instance)
            ? "https://login.microsoftonline.com/"
            : configured.Instance;
        return $"{instance.TrimEnd('/')}/{(string.IsNullOrWhiteSpace(configured.TenantId) ? "common" : configured.TenantId)}";
    }

    private static string BuildQuery(Dictionary<string, string?> values) =>
        string.Join("&", values
            .Where(item => !string.IsNullOrWhiteSpace(item.Value))
            .Select(item => $"{Uri.EscapeDataString(item.Key)}={Uri.EscapeDataString(item.Value!)}"));

    private static bool IsConnectionIdentityConflict(DbUpdateException exception) =>
        exception.InnerException is Npgsql.PostgresException { SqlState: "23505", ConstraintName: "IX_MicrosoftTodoConnections_Issuer_Subject" } ||
        exception.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 } sql && sql.Message.Contains("IX_MicrosoftTodoConnections_Issuer_Subject", StringComparison.Ordinal) ||
        exception.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 } sqlite && sqlite.Message.Contains("MicrosoftTodoConnections.Issuer, MicrosoftTodoConnections.Subject", StringComparison.Ordinal);

    private static string CreateRandomToken(int byteCount = 48)
    {
        Span<byte> bytes = stackalloc byte[byteCount];
        RandomNumberGenerator.Fill(bytes);
        return Base64UrlEncoder.Encode(bytes.ToArray());
    }

    private static string NormalizeClientKind(string clientKind) =>
        string.IsNullOrWhiteSpace(clientKind) ? "web" : clientKind.Trim()[..Math.Min(clientKind.Trim().Length, 40)];

    private static string AccountName(MicrosoftTodoConnectionEntity connection) =>
        string.IsNullOrWhiteSpace(connection.Email) ? connection.DisplayName : connection.Email;

    private static void RevokeConnection(MicrosoftTodoConnectionEntity connection)
    {
        connection.RevokedAt ??= DateTimeOffset.UtcNow;
        connection.Generation = Guid.NewGuid();
        connection.RefreshAttempt = Guid.Empty;
        connection.RefreshLeaseExpiresAt = null;
        connection.ProtectedAccessToken = string.Empty;
        connection.ProtectedRefreshToken = string.Empty;
        connection.AccessTokenExpiresAt = DateTimeOffset.UnixEpoch;
        if (!connection.Subject.StartsWith("revoked:", StringComparison.Ordinal))
        {
            connection.Subject = $"revoked:{connection.Id}:{Guid.NewGuid():N}";
        }
    }

    private sealed class TokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;

        [JsonPropertyName("id_token")]
        public string IdToken { get; set; } = string.Empty;

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }
    }
}

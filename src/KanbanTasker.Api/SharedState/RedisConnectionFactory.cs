using Azure.Identity;
using StackExchange.Redis;

namespace KanbanTasker.Api.SharedState;

internal static class RedisConnectionFactory
{
    public static async Task<ConnectionMultiplexer> ConnectAsync(RedisConnectionOptions options,
        string environment, string clientName, CancellationToken cancellationToken)
    {
        options.Validate(environment);
        var configuration = CreateConfiguration(options, clientName);
        var deadline = TimeSpan.FromMilliseconds(options.ConnectTimeoutMilliseconds);
        if (options.Authentication == RedisAuthentication.ManagedIdentity)
            await AuthenticateAsync(configuration, options, deadline, cancellationToken);

        var connecting = ConnectionMultiplexer.ConnectAsync(configuration);
        try { return await connecting.WaitAsync(deadline, cancellationToken); }
        catch
        {
            _ = DisposeLateConnectionAsync(connecting);
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The shared Redis connection could not be established.");
        }
    }

    public static ConfigurationOptions CreateConfiguration(RedisConnectionOptions options, string clientName) => new()
    {
        EndPoints = { { options.Host, options.Port } },
        Ssl = options.Tls,
        AbortOnConnectFail = true,
        ConnectRetry = 0,
        ConnectTimeout = options.ConnectTimeoutMilliseconds,
        AsyncTimeout = options.CommandTimeoutMilliseconds,
        SyncTimeout = options.CommandTimeoutMilliseconds,
        BacklogPolicy = BacklogPolicy.FailFast,
        Protocol = RedisProtocol.Resp3,
        DefaultDatabase = 0,
        ClientName = clientName
    };

    private static async Task AuthenticateAsync(ConfigurationOptions configuration, RedisConnectionOptions options,
        TimeSpan deadline, CancellationToken cancellationToken)
    {
        var identity = options.ManagedIdentityClientId is { Length: > 0 } clientId
            ? ManagedIdentityId.FromUserAssignedClientId(clientId) : ManagedIdentityId.SystemAssigned;
        var credentialOptions = new ManagedIdentityCredentialOptions(identity);
        credentialOptions.Retry.MaxRetries = 0;
        credentialOptions.Retry.NetworkTimeout = deadline;
        var authentication = configuration.ConfigureForAzureWithTokenCredentialAsync(new ManagedIdentityCredential(credentialOptions));
        try { await authentication.WaitAsync(deadline, cancellationToken); }
        catch
        {
            _ = ObserveAuthenticationAsync(authentication);
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("Managed identity authentication for shared Redis failed.");
        }
    }

    private static async Task DisposeLateConnectionAsync(Task<ConnectionMultiplexer> connecting)
    {
        try { await (await connecting).DisposeAsync(); }
        catch { /* Observe late failure without logging connection details. */ }
    }

    private static async Task ObserveAuthenticationAsync(Task authentication)
    {
        try { await authentication; }
        catch { /* Observe late token acquisition failure without logging credentials. */ }
    }
}

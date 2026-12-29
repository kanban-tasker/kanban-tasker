using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace KanbanTasker.WinUI.Services.OneDrive;

public sealed class GraphAuthService : IGraphAuthService
{
    private static readonly string[] DefaultScopes =
    [
        "User.Read",
        "Files.ReadWrite.AppFolder",
        "Files.ReadWrite"
    ];

    private readonly IConfiguration _configuration;
    private readonly IWindowHandleService _windowHandleService;
    private readonly ISettingsService _settings;
    private readonly ILoggerService _logger;
    private readonly ClientEnvironmentOptions _clientEnvironment;
    private readonly SemaphoreSlim _clientGate = new(1, 1);
    private IPublicClientApplication? _brokerClient;
    private IPublicClientApplication? _browserClient;
    private MsalCacheHelper? _tokenCacheHelper;

    public GraphAuthService(
        IConfiguration configuration,
        IWindowHandleService windowHandleService,
        ISettingsService settings,
        ILoggerService logger,
        ClientEnvironmentOptions clientEnvironment)
    {
        _configuration = configuration;
        _windowHandleService = windowHandleService;
        _settings = settings;
        _logger = logger;
        _clientEnvironment = clientEnvironment;
    }

    public async Task<string> GetAccessTokenAsync(params string[] scopes)
    {
        var requestedScopes = ResolveScopes(scopes);

        if (UseBroker())
        {
            try
            {
                return await GetBrokerTokenAsync(requestedScopes);
            }
            catch (MsalException ex) when (FallbackToBrowser())
            {
                LogBrokerFailure(ex);
            }
        }

        return await GetBrowserTokenAsync(requestedScopes);
    }

    public async Task<string> SignInInteractiveAsync(string[] scopes, bool selectAccount = true)
    {
        var requestedScopes = ResolveScopes(scopes);

        if (UseBroker())
        {
            try
            {
                return await GetBrokerInteractiveTokenAsync(requestedScopes, selectAccount);
            }
            catch (MsalException ex) when (FallbackToBrowser())
            {
                LogBrokerFailure(ex);
            }
        }

        return await GetBrowserInteractiveTokenAsync(requestedScopes, selectAccount);
    }

    public async Task<string?> TryGetAccessTokenSilentAsync(params string[] scopes)
    {
        var requestedScopes = ResolveScopes(scopes);

        if (UseBroker())
        {
            var brokerToken = await TryGetBrokerTokenSilentAsync(requestedScopes);
            if (!string.IsNullOrWhiteSpace(brokerToken))
            {
                return brokerToken;
            }
        }

        return await TryGetBrowserTokenSilentAsync(requestedScopes);
    }

    public async Task<string?> GetSignedInAccountAsync(params string[] scopes)
    {
        var requestedScopes = ResolveScopes(scopes);

        if (UseBroker())
        {
            var brokerAccount = await TryGetSignedInBrokerAccountAsync(requestedScopes);
            if (!string.IsNullOrWhiteSpace(brokerAccount))
            {
                return brokerAccount;
            }
        }

        return await TryGetSignedInBrowserAccountAsync(requestedScopes);
    }

    public async Task SignOutAsync()
    {
        foreach (var client in new[] { await GetBrokerClientAsync(requireConfiguredClient: false), await GetBrowserClientAsync(requireConfiguredClient: false) })
        {
            if (client == null)
            {
                continue;
            }

            foreach (var account in await client.GetAccountsAsync())
            {
                await client.RemoveAsync(account);
            }
        }

        _settings.Set("GraphLastAccountName", string.Empty);
        _settings.Set("OneDriveLastAccountName", string.Empty);
    }

    private async Task<string> GetBrokerTokenAsync(string[] requestedScopes)
    {
        var client = await GetRequiredBrokerClientAsync();
        var token = await TryGetTokenFromKnownAccountsAsync(client, requestedScopes);
        if (!string.IsNullOrWhiteSpace(token))
        {
            return token;
        }

        try
        {
            var operatingSystemResult = await client.AcquireTokenSilent(requestedScopes, PublicClientApplication.OperatingSystemAccount)
                .ExecuteAsync();
            RememberAccount(operatingSystemResult);
            return operatingSystemResult.AccessToken;
        }
        catch (MsalUiRequiredException)
        {
        }

        return await GetBrokerInteractiveTokenAsync(requestedScopes, selectAccount: false);
    }

    private async Task<string> GetBrowserTokenAsync(string[] requestedScopes)
    {
        var client = await GetRequiredBrowserClientAsync();
        var token = await TryGetTokenFromKnownAccountsAsync(client, requestedScopes);
        if (!string.IsNullOrWhiteSpace(token))
        {
            return token;
        }

        return await GetBrowserInteractiveTokenAsync(requestedScopes, selectAccount: false);
    }

    private async Task<string> GetBrokerInteractiveTokenAsync(string[] requestedScopes, bool selectAccount)
    {
        var client = await GetRequiredBrokerClientAsync();
        var interactiveBuilder = client.AcquireTokenInteractive(requestedScopes);
        if (selectAccount)
        {
            interactiveBuilder = interactiveBuilder.WithPrompt(Prompt.SelectAccount);
        }

        interactiveBuilder = ApplyWindowHandle(interactiveBuilder);
        var interactiveResult = await interactiveBuilder.ExecuteAsync();
        RememberAccount(interactiveResult);
        return interactiveResult.AccessToken;
    }

    private async Task<string> GetBrowserInteractiveTokenAsync(string[] requestedScopes, bool selectAccount)
    {
        var client = await GetRequiredBrowserClientAsync();
        var interactiveBuilder = client.AcquireTokenInteractive(requestedScopes)
            .WithUseEmbeddedWebView(false)
            .WithSystemWebViewOptions(MicrosoftSystemBrowserOptions.Create(_clientEnvironment.ProtocolScheme));
        if (selectAccount)
        {
            interactiveBuilder = interactiveBuilder.WithPrompt(Prompt.SelectAccount);
        }

        interactiveBuilder = ApplyWindowHandle(interactiveBuilder);
        var interactiveResult = await interactiveBuilder.ExecuteAsync();
        RememberAccount(interactiveResult);
        return interactiveResult.AccessToken;
    }

    private async Task<string?> TryGetBrokerTokenSilentAsync(string[] requestedScopes)
    {
        var client = await GetBrokerClientAsync(requireConfiguredClient: false);
        if (client == null)
        {
            return null;
        }

        var token = await TryGetTokenFromKnownAccountsAsync(client, requestedScopes);
        if (!string.IsNullOrWhiteSpace(token))
        {
            return token;
        }

        try
        {
            var result = await client.AcquireTokenSilent(requestedScopes, PublicClientApplication.OperatingSystemAccount)
                .ExecuteAsync();
            RememberAccount(result);
            return result.AccessToken;
        }
        catch (MsalUiRequiredException)
        {
            return null;
        }
        catch (MsalException ex)
        {
            LogBrokerFailure(ex);
            return null;
        }
    }

    private async Task<string?> TryGetBrowserTokenSilentAsync(string[] requestedScopes)
    {
        var client = await GetBrowserClientAsync(requireConfiguredClient: false);
        if (client == null)
        {
            return null;
        }

        return await TryGetTokenFromKnownAccountsAsync(client, requestedScopes);
    }

    private async Task<string?> TryGetTokenFromKnownAccountsAsync(IPublicClientApplication client, string[] requestedScopes)
    {
        var accounts = await client.GetAccountsAsync();
        foreach (var account in accounts)
        {
            try
            {
                var result = await client.AcquireTokenSilent(requestedScopes, account).ExecuteAsync();
                RememberAccount(result);
                return result.AccessToken;
            }
            catch (MsalUiRequiredException)
            {
            }
            catch (MsalException ex)
            {
                _logger.Warn($"Silent Microsoft token acquisition failed: {ex.ErrorCode}");
            }
        }

        return null;
    }

    private async Task<string?> TryGetSignedInBrokerAccountAsync(string[] requestedScopes)
    {
        var client = await GetBrokerClientAsync(requireConfiguredClient: false);
        if (client == null)
        {
            return null;
        }

        var account = await TryGetSignedInKnownAccountAsync(client, requestedScopes);
        if (!string.IsNullOrWhiteSpace(account))
        {
            return account;
        }

        try
        {
            var result = await client.AcquireTokenSilent(requestedScopes, PublicClientApplication.OperatingSystemAccount)
                .ExecuteAsync();
            RememberAccount(result);
            return result.Account?.Username;
        }
        catch (MsalUiRequiredException)
        {
            return null;
        }
        catch (MsalException ex)
        {
            LogBrokerFailure(ex);
            return null;
        }
    }

    private async Task<string?> TryGetSignedInBrowserAccountAsync(string[] requestedScopes)
    {
        var client = await GetBrowserClientAsync(requireConfiguredClient: false);
        if (client == null)
        {
            return null;
        }

        return await TryGetSignedInKnownAccountAsync(client, requestedScopes);
    }

    private async Task<string?> TryGetSignedInKnownAccountAsync(IPublicClientApplication client, string[] requestedScopes)
    {
        var accounts = await client.GetAccountsAsync();
        var account = accounts.FirstOrDefault();
        if (account == null)
        {
            return null;
        }

        try
        {
            var result = await client.AcquireTokenSilent(requestedScopes, account).ExecuteAsync();
            RememberAccount(result);
            return result.Account?.Username ?? account.Username;
        }
        catch (MsalUiRequiredException)
        {
            return null;
        }
        catch (MsalException ex)
        {
            _logger.Warn($"Silent Microsoft account lookup failed: {ex.ErrorCode}");
            return null;
        }
    }

    private async Task<IPublicClientApplication> GetRequiredBrokerClientAsync() =>
        await GetBrokerClientAsync() ?? throw new InvalidOperationException("Configure Graph:ClientId in appsettings.json before signing in.");

    private async Task<IPublicClientApplication> GetRequiredBrowserClientAsync() =>
        await GetBrowserClientAsync() ?? throw new InvalidOperationException("Configure Graph:ClientId in appsettings.json before signing in.");

    private async Task<IPublicClientApplication?> GetBrokerClientAsync(bool requireConfiguredClient = true)
    {
        if (_brokerClient != null)
        {
            return _brokerClient;
        }

        await _clientGate.WaitAsync();
        try
        {
            if (_brokerClient != null)
            {
                return _brokerClient;
            }

            var clientId = GetClientId(requireConfiguredClient);
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return null;
            }

            var redirectUri = (_configuration["Graph:BrokerRedirectUri"] ?? BuildBrokerRedirectUri(clientId)).Trim();
            var builder = CreateBaseBuilder(clientId, redirectUri);
            var brokerOptions = new BrokerOptions(BrokerOptions.OperatingSystems.Windows)
            {
                Title = "Kanban Tasker"
            };

            _brokerClient = builder.WithBroker(brokerOptions).Build();
            await RegisterTokenCacheAsync(_brokerClient);
            return _brokerClient;
        }
        finally
        {
            _clientGate.Release();
        }
    }

    private async Task<IPublicClientApplication?> GetBrowserClientAsync(bool requireConfiguredClient = true)
    {
        if (_browserClient != null)
        {
            return _browserClient;
        }

        await _clientGate.WaitAsync();
        try
        {
            if (_browserClient != null)
            {
                return _browserClient;
            }

            var clientId = GetClientId(requireConfiguredClient);
            if (string.IsNullOrWhiteSpace(clientId))
            {
                return null;
            }

            var redirectUri = (_configuration["Graph:BrowserRedirectUri"] ?? "http://localhost").Trim();
            _browserClient = CreateBaseBuilder(clientId, redirectUri).Build();
            await RegisterTokenCacheAsync(_browserClient);
            return _browserClient;
        }
        finally
        {
            _clientGate.Release();
        }
    }

    private PublicClientApplicationBuilder CreateBaseBuilder(string clientId, string redirectUri) =>
        PublicClientApplicationBuilder
            .Create(clientId)
            .WithAuthority((_configuration["Graph:Authority"] ?? "https://login.microsoftonline.com/common").Trim())
            .WithRedirectUri(redirectUri);

    private string GetClientId(bool requireConfiguredClient)
    {
        var clientId = (_configuration["Graph:ClientId"] ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(clientId) || !requireConfiguredClient)
        {
            return clientId;
        }

        throw new InvalidOperationException("Configure Graph:ClientId in appsettings.json before signing in.");
    }

    private AcquireTokenInteractiveParameterBuilder ApplyWindowHandle(AcquireTokenInteractiveParameterBuilder builder)
    {
        var windowHandle = _windowHandleService.GetWindowHandle();
        return windowHandle == IntPtr.Zero
            ? builder
            : builder.WithParentActivityOrWindow(windowHandle);
    }

    private bool UseBroker() => _configuration.GetValue("Graph:UseBroker", false);

    private bool FallbackToBrowser() => _configuration.GetValue("Graph:FallbackToBrowser", true);

    private static string BuildBrokerRedirectUri(string clientId) =>
        $"ms-appx-web://microsoft.aad.brokerplugin/{clientId}";

    private async Task RegisterTokenCacheAsync(IPublicClientApplication client)
    {
        var cacheDirectory = Path.Combine(ApplicationData.Current.LocalFolder.Path, "Auth");
        Directory.CreateDirectory(cacheDirectory);
        const string cacheName = "kanban-tasker.msalcache.bin3";
        var storageProperties = new StorageCreationPropertiesBuilder(cacheName, cacheDirectory).Build();
        _tokenCacheHelper ??= await MsalCacheHelper.CreateAsync(storageProperties);
        _tokenCacheHelper.RegisterCache(client.UserTokenCache);
    }

    private void LogBrokerFailure(MsalException ex)
    {
        _logger.Warn($"Windows account broker sign-in was unavailable. MSAL error: {ex.ErrorCode}");
    }

    private static string[] ResolveScopes(string[] scopes) =>
        scopes.Length == 0 ? DefaultScopes : scopes.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private void RememberAccount(AuthenticationResult result)
    {
        var username = result.Account?.Username;
        if (string.IsNullOrWhiteSpace(username))
        {
            return;
        }

        _settings.Set("GraphLastAccountName", username);
    }
}

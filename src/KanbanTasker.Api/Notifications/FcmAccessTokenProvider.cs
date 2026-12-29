using Google.Apis.Auth.OAuth2;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Notifications;

public interface IFcmAccessTokenProvider
{
    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);
}

public sealed class FcmAccessTokenProvider : IFcmAccessTokenProvider
{
    private const string FirebaseMessagingScope = "https://www.googleapis.com/auth/firebase.messaging";
    private readonly Lazy<Task<GoogleCredential>> _credential;

    public FcmAccessTokenProvider(IOptions<FcmAuthenticationOptions> options)
    {
        _credential = new Lazy<Task<GoogleCredential>>(() => CreateCredentialAsync(options.Value));
    }

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        var credential = await _credential.Value.WaitAsync(cancellationToken);
        return await credential.UnderlyingCredential.GetAccessTokenForRequestAsync(
            cancellationToken: cancellationToken);
    }

    private static async Task<GoogleCredential> CreateCredentialAsync(FcmAuthenticationOptions options)
    {
        GoogleCredential credential;
        if (options.Mode.Equals(
                FcmAuthenticationOptions.AzureWorkloadIdentityMode,
                StringComparison.OrdinalIgnoreCase))
        {
            var adaptedConfiguration = FcmExternalAccountConfiguration.AdaptForAppService(
                options.ExternalAccountConfigJson,
                options.ExpectedAudience,
                Environment.GetEnvironmentVariable("IDENTITY_ENDPOINT") ?? string.Empty,
                Environment.GetEnvironmentVariable("IDENTITY_HEADER") ?? string.Empty);
            credential = CredentialFactory
                .FromJson<UrlSourcedExternalAccountCredential>(adaptedConfiguration)
                .ToGoogleCredential();
        }
        else if (options.Mode.Equals(
                     FcmAuthenticationOptions.ApplicationDefaultMode,
                     StringComparison.OrdinalIgnoreCase))
        {
            credential = await GoogleCredential.GetApplicationDefaultAsync();
        }
        else
        {
            throw new InvalidOperationException("The FCM authentication mode is invalid.");
        }

        return credential.IsCreateScopedRequired
            ? credential.CreateScoped(FirebaseMessagingScope)
            : credential;
    }
}

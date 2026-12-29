using System.Security.Cryptography;
using KanbanTasker.Application.Identity;
using KanbanTasker.Application.Notifications;
using KanbanTasker.DataAccess;
using KanbanTasker.Shared.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace KanbanTasker.Application.Tests.Notifications;

public sealed class NotificationServiceWebPushReadinessTests
{
    [Fact]
    public void GetPushConfig_WhenEnabledConfigurationIsIncomplete_OmitsPublicKey()
    {
        var service = CreateService(new WebPushOptions
        {
            Enabled = true,
            PublicKey = "public-only",
            Subject = "mailto:contact@example.invalid",
            ServiceWorkerPath = "/push-sw.js"
        });

        var config = service.GetPushConfig();

        Assert.True(config.WebPushEnabled);
        Assert.False(config.WebPushReady);
        Assert.Empty(config.WebPushPublicKey);
    }

    [Fact]
    public void GetPushConfig_WhenConfigurationIsValid_ReportsReadyAndReturnsPublicKey()
    {
        var webPush = CreateValidWebPushOptions();
        var service = CreateService(webPush);

        var config = service.GetPushConfig();

        Assert.True(config.WebPushEnabled);
        Assert.True(config.WebPushReady);
        Assert.Equal(webPush.PublicKey, config.WebPushPublicKey);
    }

    [Fact]
    public async Task RegisterPushEndpoint_WhenWebPushIsNotReady_RejectsBeforePersistence()
    {
        var service = CreateService(new WebPushOptions
        {
            Enabled = true,
            Subject = "mailto:contact@example.invalid",
            ServiceWorkerPath = "/push-sw.js"
        });

        var exception = await Assert.ThrowsAsync<PushProviderUnavailableException>(() =>
            service.RegisterPushEndpointAsync(new RegisterNotificationPushEndpointRequestDto
            {
                Provider = NotificationConstants.ProviderWebPush,
                DeviceType = "browser",
                DeviceId = "test-browser",
                SubscriptionJson = "{}"
            }));

        Assert.Equal("web_push_unavailable", exception.Code);
        Assert.Equal(NotificationConstants.ProviderWebPush, exception.Provider);
    }

    [Fact]
    public void GetPushConfig_WhenFcmHasProjectId_ReportsFcmReady()
    {
        var service = CreateService(
            new WebPushOptions(),
            new FcmOptions { Enabled = true, ProjectId = "kanban-staging", Environment = "staging" });

        var config = service.GetPushConfig();

        Assert.True(config.FcmEnabled);
        Assert.True(config.FcmReady);
    }

    [Theory]
    [InlineData("https://127.0.0.1/private")]
    [InlineData("http://public.example.com/push")]
    [InlineData("https://public.example.com:8443/push")]
    [InlineData(" https://public.example.com/push")]
    public async Task RegistrationRejectsUnsafeEndpointBeforePersistence(string endpoint)
    {
        var service = CreateService(CreateValidWebPushOptions());
        await Assert.ThrowsAsync<ArgumentException>(() => service.RegisterPushEndpointAsync(new()
        {
            Provider = NotificationConstants.ProviderWebPush, DeviceType = "browser", DeviceId = "test-browser",
            SubscriptionJson = System.Text.Json.JsonSerializer.Serialize(new { endpoint })
        }));
    }

    [Fact]
    public async Task RegisterPushEndpoint_WhenFcmProjectIsMissing_RejectsBeforePersistence()
    {
        var service = CreateService(
            new WebPushOptions(),
            new FcmOptions { Enabled = true });

        var exception = await Assert.ThrowsAsync<PushProviderUnavailableException>(() =>
            service.RegisterPushEndpointAsync(new RegisterNotificationPushEndpointRequestDto
            {
                Provider = NotificationConstants.ProviderFcm,
                DeviceType = "android",
                DeviceId = "test-android",
                Token = "fcm-token"
            }));

        Assert.Equal("fcm_unavailable", exception.Code);
        Assert.Equal(NotificationConstants.ProviderFcm, exception.Provider);
    }

    [Fact]
    public void GetPushConfig_WhenFcmProjectIdIsInvalid_ReportsUnavailable()
    {
        var service = CreateService(
            new WebPushOptions(),
            new FcmOptions { Enabled = true, ProjectId = "Not A Project" });

        var config = service.GetPushConfig();

        Assert.True(config.FcmEnabled);
        Assert.False(config.FcmReady);
    }

    [Fact]
    public void GetPushConfig_WhenFcmEnvironmentIsMissing_ReportsUnavailable()
    {
        var service = CreateService(
            new WebPushOptions(),
            new FcmOptions { Enabled = true, ProjectId = "kanban-staging" });

        var config = service.GetPushConfig();

        Assert.True(config.FcmEnabled);
        Assert.False(config.FcmReady);
    }

    private static NotificationService CreateService(WebPushOptions webPush, FcmOptions? fcm = null) =>
        new(
            new UnexpectedDbContextFactory(),
            new FixedCurrentUserAccessor(new CurrentUser("test", "subject", "Test", "test@example.com", 7)),
            Options.Create(new NotificationOptions
            {
                Push = new NotificationPushOptions
                {
                    WebPush = webPush,
                    Fcm = fcm ?? new FcmOptions()
                }
            }),
            TimeProvider.System);

    private static WebPushOptions CreateValidWebPushOptions()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(true);
        var publicKey = new byte[65];
        publicKey[0] = 4;
        parameters.Q.X!.CopyTo(publicKey, 1);
        parameters.Q.Y!.CopyTo(publicKey, 33);

        return new WebPushOptions
        {
            Enabled = true,
            PublicKey = EncodeBase64Url(publicKey),
            PrivateKey = EncodeBase64Url(parameters.D!),
            Subject = "mailto:contact@example.invalid",
            ServiceWorkerPath = "/push-sw.js"
        };
    }

    private static string EncodeBase64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class FixedCurrentUserAccessor(CurrentUser currentUser) : ICurrentUserAccessor
    {
        public CurrentUser GetCurrentUser() => currentUser;
    }

    private sealed class UnexpectedDbContextFactory : IDbContextFactory<KanbanDbContext>
    {
        public KanbanDbContext CreateDbContext() =>
            throw new InvalidOperationException("Persistence should not be reached for unavailable Web Push.");

        public ValueTask<KanbanDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Persistence should not be reached for unavailable Web Push.");
    }
}

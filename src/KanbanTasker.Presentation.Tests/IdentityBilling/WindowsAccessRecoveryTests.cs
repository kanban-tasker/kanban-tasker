using System.Net;
using System.Reflection;
using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Services;
using KanbanTasker.WinUI.Configuration;
using KanbanTasker.WinUI.Services.Billing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace KanbanTasker.Presentation.Tests.IdentityBilling;

public sealed class WindowsAccessRecoveryTests
{
    [Theory]
    [InlineData(true, 0, "Sign in required", "Sign in again to refresh workspace access.")]
    [InlineData(true, 401, "Sign in required", "Sign in from Account to check workspace access.")]
    [InlineData(true, 429, "Access refresh paused", "Your server is temporarily limiting requests.")]
    [InlineData(false, 0, "Sign in required", "Sign in again to refresh cloud billing and workspace access.")]
    [InlineData(false, 401, "Sign in required", "Sign in from Account & plan to load billing and workspace access.")]
    [InlineData(false, 429, "Billing refresh paused", "Billing is temporarily limiting requests.")]
    public async Task RefreshDoesNotAdvertiseBillingWithoutConfirmedServerSupport(
        bool independent, int status, string title, string message)
    {
        var handler = new FailureHandler((HttpStatusCode)status);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.invalid/") };
        var service = CreateService(http, independent, new Token(status != 0), "DesktopBridge");

        var snapshot = await service.RefreshCloudAsync();
        Assert.Equal(ClientBillingState.Unavailable, snapshot.State);
        Assert.Equal(title, snapshot.Title);
        Assert.StartsWith(message, snapshot.Message);
        Assert.Equal(status != 0, handler.Called);
    }

    [Theory]
    [InlineData(true, "DesktopBridge", "https://api.example.invalid/billing/checkout/return?result=", "https://api.example.invalid/billing/checkout/return?billing_portal=return")]
    [InlineData(false, "DesktopBridge", "https://api.example.invalid/billing/checkout/return?result=", "https://api.example.invalid/billing/checkout/return?billing_portal=return")]
    [InlineData(true, "Web", "https://web.example.invalid/account?checkout=", "https://web.example.invalid/account?billing_portal=return")]
    [InlineData(false, "Protocol", "hosted-test://billing/checkout/", "hosted-test://billing/portal/return")]
    public void CheckoutAndPortalStayOnTheSelectedOperator(bool independent, string mode, string prefix, string portal)
    {
        using var http = new HttpClient(new FailureHandler(HttpStatusCode.Forbidden)) { BaseAddress = new Uri("https://api.example.invalid/") };
        var service = CreateService(http, independent, new Token(false), mode);
        Assert.StartsWith(prefix + "success", service.GetCheckoutSuccessUrl());
        Assert.StartsWith(prefix + "cancel", service.GetCheckoutCancelUrl());
        Assert.Equal(portal, service.GetPortalReturnUrl());
    }

    private static WinUiBillingService CreateService(HttpClient http, bool independent, Token token, string mode)
    {
        var backend = DispatchProxy.Create<IBackendSessionService, WorkspacesViewModelTests.SessionProxy>();
        ((WorkspacesViewModelTests.SessionProxy)(object)backend).ServerSignIn = independent;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Backend:BaseUrl"] = http.BaseAddress!.AbsoluteUri,
            ["Billing:CheckoutReturnMode"] = mode
        }).Build();
        var scheme = independent ? "kanban-community" : "hosted-test";
        return new WinUiBillingService(new KanbanApiClient(http), token, configuration,
            DispatchProxy.Create<IBillingBrowserLauncher, AiAssistantCheckoutFeedbackTests.Proxy>(),
            DispatchProxy.Create<IBackendAvailabilityService, BoardsDiscoveryPagingTests.Source>(),
            DispatchProxy.Create<IWorkspaceDataModeService, AiAssistantCheckoutFeedbackTests.Proxy>(),
            new ClientEnvironmentOptions { ProtocolScheme = scheme, WebBaseUrl = "https://web.example.invalid" }, backend);
    }

    private sealed class Token(bool signedIn) : IApiAccessTokenProvider
    {
        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(signedIn ? "test" : null);
    }

    private sealed class FailureHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public bool Called { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Called = true;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") });
        }
    }
}

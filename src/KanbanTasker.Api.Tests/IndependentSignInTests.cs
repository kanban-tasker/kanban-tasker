using KanbanTasker.Api.Auth;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.Api.Tests;

public sealed class IndependentSignInTests
{
    private const string AndroidReturn = "https://boards.example.invalid/mobile/callback";

    private static IndependentSignIn Read(params (string Key, string Value)[] values) =>
        IndependentSignIn.Read(new ConfigurationBuilder().AddInMemoryCollection(
            values.ToDictionary(item => item.Key, item => (string?)item.Value)).Build(), false);

    [Fact]
    public void OperatorRegistrationAloneDoesNotEnableEndUserSignIn()
    {
        var oidc = Read(("AzureAd:ClientId", Guid.NewGuid().ToString()));
        Assert.True(oidc.Oidc);
        Assert.False(oidc.Supports("microsoft/exchange"));
        Assert.False(oidc.Supports("identities/google/link"));
        Assert.False(oidc.Supports("apple/callback"));
        Assert.True(oidc.Supports("session/refresh"));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    public void IndependentProvidersAreScopedToInstallationAndIndependentOfBilling(string billing)
    {
        var auth = Read(("Authentication:Mode", "Providers"), ("Billing:Enabled", billing),
            ("Authentication:Microsoft:Enabled", "true"), ("AzureAd:TenantId", "common"),
            ("AzureAd:Instance", "https://login.microsoftonline.com/"), ("AzureAd:ClientId", Guid.NewGuid().ToString()),
            ("Authentication:Google:Enabled", "true"), ("Authentication:Google:ServerClientId", "demo.apps.googleusercontent.com"));
        Assert.False(auth.Oidc);
        Assert.True(auth.Supports("microsoft/exchange"));
        Assert.True(auth.Supports("identities/google/link/challenge"));
        Assert.False(auth.Supports("apple/native"));
        Assert.False(auth.Supports("identities/{identityId:int}/unlink/reauthorization/apple"));
        Assert.True(auth.Supports("identities/{identityId:int}/unlink"));
    }

    [Fact]
    public void RejectsUnknownIncompleteAndMixedRegistrations()
    {
        Assert.Throws<InvalidOperationException>(() => Read(("Authentication:Mode", "typo")));
        Assert.Throws<InvalidOperationException>(() => Read(("Authentication:Mode", "Providers")));
        foreach (var name in new[] { "Microsoft", "Google", "AppleSignIn" })
        {
            var enabled = ($"Authentication:{name}:Enabled", "true");
            Assert.Throws<InvalidOperationException>(() => Read(enabled));
            Assert.Throws<InvalidOperationException>(() => Read(("Authentication:Mode", "Providers"), enabled));
        }
        Assert.Throws<InvalidOperationException>(() => Read(("Authentication:Mode", "Providers"),
            ("Authentication:Oidc:Authority", "https://login.example.invalid"),
            ("Authentication:Google:Enabled", "true"), ("Authentication:Google:ServerClientId", "demo.apps.googleusercontent.com")));
    }

    [Fact]
    public void AndroidAppleLoginPreservesStateOnlyOnTheRegisteredAppLink()
    {
        var configured = new AppleSignInOptions { IndependentRegistration = true, AllowedReturnUrls = [AndroidReturn] };
        string Login(string dest) => AppleSignInService.NormalizeReturnUrl(dest, configured, "android", "login");
        var valid = AndroidReturn + "?state=" + new string('w', 43);
        Assert.Equal(valid, Login(valid));
        Assert.Equal(AndroidReturn, AppleSignInService.NormalizeReturnUrl(AndroidReturn, configured, "android", "link"));
        foreach (var invalid in new[] { AndroidReturn, valid + "&extra=1", valid[..^1], valid.Replace("boards.", "other.") })
            Assert.Throws<InvalidOperationException>(() => Login(invalid));
        configured.IndependentRegistration = false;
        Assert.Equal(AndroidReturn, Login(AndroidReturn));
    }
}

using System.Security.Cryptography;
using System.Text;
using KanbanTasker.Api.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;

namespace KanbanTasker.Api.Tests;

public sealed class NativeSignInTests
{
    private static string RandomValue() => WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    [Theory]
    [InlineData("ios", "boards-apple")]
    [InlineData("android", "boards-android")]
    [InlineData("winui", "kanban-community")]
    public void NativeTicketRequiresCorrectApplicationAndProof(string client, string scheme)
    {
        var native = new NativeSignIn(new EphemeralDataProtectionProvider());
        var verifier = RandomValue();
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = RandomValue();
        var properties = new AuthenticationProperties();
        properties.Items["client"] = client;
        properties.Items["challenge"] = challenge;
        properties.Items["nativeState"] = state;
        var uri = new Uri(native.Redirect("secret-code", properties));
        Assert.Equal($"{scheme}://auth/callback", uri.GetLeftPart(UriPartial.Path));
        Assert.DoesNotContain("secret-code", uri.Query);
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal(state, query["state"].ToString());
        var ticket = query["ticket"].ToString();
        var proof = $"native.{ticket}.{verifier}";
        Assert.Equal("secret-code", native.Redeem(client, proof));
        Assert.Throws<UnauthorizedAccessException>(() => native.Redeem(client, $"native.{ticket}.{RandomValue()}"));
        Assert.Throws<UnauthorizedAccessException>(() => native.Redeem(client == "ios" ? "android" : "ios", proof));
        Assert.Throws<UnauthorizedAccessException>(() => native.Redeem(client, proof + ".extra"));
    }

    [Fact]
    public void RejectsArbitraryCallbacksAndMalformedProofs()
    {
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start(null, RandomValue(), RandomValue())).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start("android", null, RandomValue())).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start("android", RandomValue(), null)).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start("web", RandomValue(), RandomValue())).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start("android", "weak", RandomValue())).StatusCode);
        Assert.Equal(400, ((IStatusCodeHttpResult)NativeSignIn.Start("ios", RandomValue(), "invalid")).StatusCode);
    }
}

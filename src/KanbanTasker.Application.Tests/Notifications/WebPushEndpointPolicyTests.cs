using KanbanTasker.Application.Notifications;
using Xunit;

namespace KanbanTasker.Application.Tests.Notifications;

public sealed class WebPushEndpointPolicyTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://push.example.com/path")]
    [InlineData("https://push.example.com:8443/path")]
    [InlineData("https://push.example.com:0443/path")]
    [InlineData("https://user:secret@push.example.com/path")]
    [InlineData("https://push.example.com/path#fragment")]
    [InlineData("https://push.example.com/path#")]
    [InlineData(" https://push.example.com/path")]
    [InlineData("https://push.example.com/path\n")]
    [InlineData("https://push.example.com\\@localhost/path")]
    [InlineData("https://%70ush.example.com/path")]
    [InlineData("https://push.example.com./path")]
    [InlineData("https://push..example.com/path")]
    [InlineData("https://localhost/path")]
    [InlineData("https://push.localhost/path")]
    [InlineData("https://push.local/path")]
    [InlineData("https://push.internal/path")]
    [InlineData("https://push.home.arpa/path")]
    [InlineData("https://push.test/path")]
    [InlineData("https://push.onion/path")]
    [InlineData("https://singlelabel/path")]
    [InlineData("https://127.0.0.1/path")]
    [InlineData("https://8.8.8.8/path")]
    [InlineData("https://2130706433/path")]
    [InlineData("https://0177.0.0.1/path")]
    [InlineData("https://0x7f000001/path")]
    [InlineData("https://[::1]/path")]
    [InlineData("https://[::ffff:127.0.0.1]/path")]
    [InlineData("https://[2606:4700:4700::1111]/path")]
    [InlineData("https://püsh.example.com/path")]
    public void RejectsNonPublicOrAmbiguousAuthorityWithoutEchoingIt(string? value)
    {
        Assert.False(WebPushEndpointPolicy.TryParse(value, out _));
        var error = Assert.Throws<ArgumentException>(() => WebPushEndpointPolicy.RequireEndpoint(value));
        Assert.DoesNotContain("secret", error.Message);
        Assert.DoesNotContain("example.com", error.Message);
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/opaque?token=a%2Fb")]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/opaque")]
    [InlineData("https://web.push.apple.com/Q123/opaque")]
    [InlineData("https://owned-push.example.com:443/opaque?token=x")]
    [InlineData("HTTPS://PUSH.EXAMPLE.COM/opaque")]
    [InlineData("https://xn--bcher-kva.example.com/opaque")]
    public void AcceptsExtensiblePublicDnsSyntaxWithoutChangingPathOrQuery(string value)
    {
        Assert.True(WebPushEndpointPolicy.TryParse(value, out var uri));
        Assert.Equal(new Uri(value).PathAndQuery, uri!.PathAndQuery);
    }

    [Fact]
    public void RejectsOversizedEndpoint() => Assert.False(WebPushEndpointPolicy.TryParse("https://push.example.com/" + new string('a', 2048), out _));
}

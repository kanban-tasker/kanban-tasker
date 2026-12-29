using System.Security.Cryptography;
using KanbanTasker.Application.Notifications;
using Xunit;

namespace KanbanTasker.Application.Tests.Notifications;

public sealed class WebPushConfigurationEvaluatorTests
{
    [Fact]
    public void Evaluate_WhenDisabled_ReturnsDisabled()
    {
        var status = WebPushConfigurationEvaluator.Evaluate(new WebPushOptions());

        Assert.False(status.IsEnabled);
        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.DisabledReason, status.ReasonCode);
    }

    [Fact]
    public void Evaluate_WhenKeysAreMissing_ReturnsNotReady()
    {
        var status = WebPushConfigurationEvaluator.Evaluate(new WebPushOptions { Enabled = true });

        Assert.True(status.IsEnabled);
        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.MissingKeysReason, status.ReasonCode);
    }

    [Theory]
    [InlineData("not-base64", "also-not-base64")]
    [InlineData("AQID", "BAUG")]
    [InlineData("AQID+", "BAUG/")]
    public void Evaluate_WhenKeysAreMalformed_ReturnsNotReady(string publicKey, string privateKey)
    {
        var status = WebPushConfigurationEvaluator.Evaluate(CreateOptions(publicKey, privateKey));

        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.InvalidKeysReason, status.ReasonCode);
    }

    [Fact]
    public void Evaluate_WhenKeysDoNotMatch_ReturnsNotReady()
    {
        var first = CreateKeyPair();
        var second = CreateKeyPair();

        var status = WebPushConfigurationEvaluator.Evaluate(CreateOptions(first.PublicKey, second.PrivateKey));

        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.InvalidKeysReason, status.ReasonCode);
    }

    [Theory]
    [InlineData("not-a-uri")]
    [InlineData("ftp://example.com/push")]
    [InlineData("mailto:")]
    public void Evaluate_WhenSubjectIsInvalid_ReturnsNotReady(string subject)
    {
        var pair = CreateKeyPair();
        var options = CreateOptions(pair.PublicKey, pair.PrivateKey);
        options.Subject = subject;

        var status = WebPushConfigurationEvaluator.Evaluate(options);

        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.InvalidSubjectReason, status.ReasonCode);
    }

    [Theory]
    [InlineData("push-sw.js")]
    [InlineData("//cdn.example.com/push-sw.js")]
    [InlineData("/push-sw.js?version=1")]
    public void Evaluate_WhenServiceWorkerPathIsInvalid_ReturnsNotReady(string path)
    {
        var pair = CreateKeyPair();
        var options = CreateOptions(pair.PublicKey, pair.PrivateKey);
        options.ServiceWorkerPath = path;

        var status = WebPushConfigurationEvaluator.Evaluate(options);

        Assert.False(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.InvalidServiceWorkerPathReason, status.ReasonCode);
    }

    [Theory]
    [InlineData("mailto:support@example.invalid")]
    [InlineData("https://example.invalid/push-contact")]
    public void Evaluate_WhenConfigurationIsValid_ReturnsReady(string subject)
    {
        var pair = CreateKeyPair();
        var options = CreateOptions(pair.PublicKey, pair.PrivateKey);
        options.Subject = subject;

        var status = WebPushConfigurationEvaluator.Evaluate(options);

        Assert.True(status.IsEnabled);
        Assert.True(status.IsReady);
        Assert.Equal(WebPushConfigurationEvaluator.ReadyReason, status.ReasonCode);
    }

    private static WebPushOptions CreateOptions(string publicKey, string privateKey) => new()
    {
        Enabled = true,
        PublicKey = publicKey,
        PrivateKey = privateKey,
        Subject = "mailto:support@example.invalid",
        ServiceWorkerPath = "/push-sw.js"
    };

    private static (string PublicKey, string PrivateKey) CreateKeyPair()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(true);
        var publicKey = new byte[65];
        publicKey[0] = 4;
        parameters.Q.X!.CopyTo(publicKey, 1);
        parameters.Q.Y!.CopyTo(publicKey, 33);
        return (Encode(publicKey), Encode(parameters.D!));
    }

    private static string Encode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

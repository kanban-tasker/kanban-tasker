using KanbanTasker.Api.Hosting;
using Microsoft.Extensions.Configuration;

namespace KanbanTasker.Api.Tests;

public class PublisherGoogleTests
{
    private static ConfigurationManager Settings() => new()
    {
        ["Authentication:Google:ServerClientId"] = "development",
        ["Authentication:Google:ServerClientSecret"] = "development-fixture",
        ["Authentication:Google:AllowedAuthorizedPartyClientIds:0"] = "original-android",
        ["Authentication:Google:AllowedAuthorizedPartyClientIds:1"] = "original-apple",
        ["Publisher:PlayLocalGoogleClientId"] = "rehearsal",
        ["Publisher:PlayLocalGoogleParties:0"] = "test-android",
        ["Publisher:PlayLocalGoogleParties:1"] = "test-apple"
    };

    [Fact]
    public void DevelopmentDoesNotSelectStoreSettingsImplicitly()
    {
        var settings = Settings();
        InstallProfile.ConfigureLocalStoreGoogle(settings);
        Assert.Equal("development", settings["Authentication:Google:ServerClientId"]);
        Assert.Equal("development-fixture", settings["Authentication:Google:ServerClientSecret"]);
        Assert.Equal("original-apple", settings["Authentication:Google:AllowedAuthorizedPartyClientIds:1"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("store-fixture")]
    public void LocalStoreModeReplacesBothNativePartiesAndIsolatesTheBrokerSecret(string? secret)
    {
        var settings = Settings();
        settings["Publisher:PlayLocal"] = "true";
        settings["Publisher:PlayLocalGoogleServerClientSecret"] = secret;
        InstallProfile.ConfigureLocalStoreGoogle(settings);
        var google = settings.GetSection("Authentication:Google");
        Assert.True(google.GetValue<bool>("Enabled"));
        Assert.Equal("rehearsal", google["ServerClientId"]);
        Assert.Equal(secret ?? "", google["ServerClientSecret"]);
        Assert.Equal(new[] { "test-android", "test-apple" },
            google.GetSection("AllowedAuthorizedPartyClientIds").Get<string[]>());
    }

    [Theory]
    [InlineData("Publisher:PlayLocalGoogleClientId", "")]
    [InlineData("Publisher:PlayLocalGoogleParties:0", " ")]
    [InlineData("Publisher:PlayLocalGoogleParties:0", "test-apple")]
    [InlineData("Publisher:PlayLocalGoogleParties:0", "rehearsal")]
    [InlineData("Publisher:PlayLocalGoogleParties:2", "extra")]
    [InlineData("Authentication:Google:AllowedAuthorizedPartyClientIds:2", "unexpected")]
    public void IncompleteOrMixedPartiesFailBeforeSwitching(string key, string value)
    {
        var settings = Settings();
        settings["Publisher:PlayLocal"] = "true";
        settings[key] = value;
        Assert.Throws<InvalidOperationException>(() => InstallProfile.ConfigureLocalStoreGoogle(settings));
        Assert.Equal("development", settings["Authentication:Google:ServerClientId"]);
    }
}

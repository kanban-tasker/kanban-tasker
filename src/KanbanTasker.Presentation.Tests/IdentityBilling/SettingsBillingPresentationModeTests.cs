using KanbanTasker.Presentation.ViewModels;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class SettingsBillingPresentationModeTests
{
    [Fact]
    public void PersistedNumericValuesRemainBackwardCompatible()
    {
        Assert.Equal(SettingsBillingPresentationMode.Local, (SettingsBillingPresentationMode)0);
        Assert.Equal(SettingsBillingPresentationMode.CloudOpen, (SettingsBillingPresentationMode)1);
        Assert.Equal(SettingsBillingPresentationMode.Locked, (SettingsBillingPresentationMode)2);
        Assert.Equal(SettingsBillingPresentationMode.Active, (SettingsBillingPresentationMode)3);
        Assert.Equal(SettingsBillingPresentationMode.Unavailable, (SettingsBillingPresentationMode)4);
        Assert.Equal(SettingsBillingPresentationMode.EnvironmentAccessDenied, (SettingsBillingPresentationMode)5);
    }
}

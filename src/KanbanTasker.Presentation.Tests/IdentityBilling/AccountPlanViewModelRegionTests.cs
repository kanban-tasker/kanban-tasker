using KanbanTasker.Shared.Dto;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AccountPlanViewModelIdentityOperationTests
{
    [Fact]
    public async Task IndependentAccountDoesNotAdvertiseCreditsBeforeMeteredAccessIsConfirmed()
    {
        var model = CreateViewModel(new FakeBackendSessionService { UsesServerSignIn = true },
            regionalApi: RegionApiFixture.Create(new(false, AiAvailabilityDto.Unverified, "test")));

        await model.RefreshRegionalAvailabilityAsync();

        Assert.False(model.ShowCommerce);
        Assert.Equal("Account", model.AccountTitle);
        Assert.False(model.IsCreditRegionAvailable);
        Assert.DoesNotContain("credit", model.AiCreditPackStatus, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(AiAvailabilityDto.Unsupported)]
    [InlineData(AiAvailabilityDto.Unverified)]
    [InlineData(AiAvailabilityDto.Unavailable)]
    public async Task AccountHidesCreditOffersWithoutChangingSubscriptionPresentation(string reason)
    {
        var model = CreateViewModel(new FakeBackendSessionService(),
            regionalApi: RegionApiFixture.Create(new(false, reason, "test")));
        var plans = model.SubscriptionPlans;
        var subscriptionsVisible = model.ShowSubscriptionPlans;
        var entitlementDescription = model.BillingAiAccess;

        await model.RefreshRegionalAvailabilityAsync();

        Assert.False(model.IsCreditRegionAvailable);
        Assert.False(model.CanPurchaseAiCreditPacks);
        Assert.Equal("Not currently available", model.KoraAvailabilitySummary);
        Assert.Equal(entitlementDescription, model.BillingAiAccess);
        Assert.True(model.ShowAiCreditPackStatus);
        Assert.DoesNotContain("require the Personal plan", model.AiCreditPackStatus);
        Assert.Same(plans, model.SubscriptionPlans);
        Assert.Equal(subscriptionsVisible, model.ShowSubscriptionPlans);
    }

    [Fact]
    public async Task AllowedAccountRegionDoesNotGrantMissingAiEntitlement()
    {
        var model = CreateViewModel(new FakeBackendSessionService(), regionalApi: RegionApiFixture.Create());
        typeof(KanbanTasker.Presentation.ViewModels.AccountPlanViewModel)
            .GetProperty(nameof(model.CanPurchaseAiCreditPacks))!.SetValue(model, false);

        await model.RefreshRegionalAvailabilityAsync();

        Assert.True(model.IsCreditRegionAvailable);
        Assert.Equal(model.BillingAiAccess, model.KoraAvailabilitySummary);
        Assert.False(model.CanPurchaseAiCreditPacks);
    }
}

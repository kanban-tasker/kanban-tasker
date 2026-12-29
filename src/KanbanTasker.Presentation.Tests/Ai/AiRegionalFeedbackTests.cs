using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using KanbanTasker.Presentation.Services;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed partial class AiConversationLibraryPagingTests
{
    [Theory]
    [InlineData(AiAvailabilityDto.Unsupported)]
    [InlineData(AiAvailabilityDto.Unverified)]
    [InlineData(AiAvailabilityDto.Unavailable)]
    public async Task SendPreflightDenialRefreshesPreviouslyAllowedRegionalPresentation(string reason)
    {
        var region = new AiAvailabilityDto(true, null, "test");
        var store = DispatchProxy.Create<IExchangeStore, ExchangeStore>();
        var state = (ExchangeStore)(object)store;
        var workspace = DispatchProxy.Create<IWorkspaceSelectionService, RemoteAiConversationPagingTests.State>();
        var model = Create(store, workspace: workspace, api: RegionApiFixture.CreateDynamic(() => region));
        Assert.True(model.IsRegionAvailable);
        model.Prompt = "Keep after network change";
        region = new(false, reason, "test");

        await ((IAsyncRelayCommand)model.SendCommand).ExecuteAsync(null);

        Assert.False(model.IsRegionAvailable);
        Assert.False(model.ShowCreditPacks);
        Assert.True(model.ShowRegionalNotice);
        Assert.Equal("Keep after network change", model.Prompt);
        Assert.Equal(0, state.Creates);
        Assert.Equal(0, state.Sends);
    }

    [Theory]
    [InlineData(AiAvailabilityDto.Unsupported, false)]
    [InlineData(AiAvailabilityDto.Unverified, false)]
    [InlineData(AiAvailabilityDto.Unavailable, false)]
    [InlineData(AiAvailabilityDto.Unsupported, true)]
    [InlineData(AiAvailabilityDto.Unverified, true)]
    [InlineData(AiAvailabilityDto.Unavailable, true)]
    public async Task NoCreditsPurchasePromptTracksRegionWithoutChangingTheBalance(string reason, bool independent)
    {
        var backend = Stub<IBackendSessionService>();
        ((AiAssistantCheckoutFeedbackTests.Proxy)(object)backend).ServerSignIn = independent;
        var region = new AiAvailabilityDto(true, null, "test");
        var billing = Stub<IClientBillingService>();
        var billingState = (AiAssistantCheckoutFeedbackTests.Proxy)(object)billing;
        billingState.Refresh = Task.FromResult(ClientBillingSnapshot.LocalOpen() with
        {
            State = ClientBillingState.Active,
            IsCloudStatus = true,
            AiCredits = new(true, 0, 0, 0, 0, 0, 0, 0, 0, null)
        });
        var model = Create(DispatchProxy.Create<IExchangeStore, ExchangeStore>(),
            backend: backend, billingService: billing, api: RegionApiFixture.CreateDynamic(() => region));
        Assert.True(model.ShowNoAiCreditsWarning);
        var balance = model.CreditsRemainingText;
        var notifications = new List<string?>();
        model.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        region = new(false, reason, "test");

        await model.RefreshRegionalAvailabilityAsync();

        Assert.False(model.ShowNoAiCreditsWarning);
        Assert.Equal(reason != AiAvailabilityDto.Unavailable,
            model.RegionalNotice.Contains("credits", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(nameof(model.ShowNoAiCreditsWarning), notifications);
        Assert.Equal(balance, model.CreditsRemainingText);
        region = new(true, null, "test");
        await model.RefreshRegionalAvailabilityAsync();
        Assert.True(model.ShowNoAiCreditsWarning);
        Assert.Equal(balance, model.CreditsRemainingText);
    }
}

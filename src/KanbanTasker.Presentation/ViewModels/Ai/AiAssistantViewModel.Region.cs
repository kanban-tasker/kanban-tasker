using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AiAssistantViewModel
{
    private AiAvailabilityDto? _regionalAvailability;
    private long _regionCheckGeneration;

    public bool IsRegionAvailable => _regionalAvailability?.Available == true;
    public bool ShowRegionalNotice => !IsRegionAvailable;
    public string RegionalNotice => _regionalAvailability is null
        ? "Checking Kora regional availability…"
        : RegionalMessage(_regionalAvailability.Reason);

    private string RegionalMessage(string? reason) =>
        AiRegionUnavailableException.MessageFor(reason, includeCredits: !_backendSessionService.UsesServerSignIn || ShowCreditWallet);

    public async Task RefreshRegionalAvailabilityAsync()
    {
        var generation = ++_regionCheckGeneration;
        AiAvailabilityDto result;
        try
        {
            result = await _apiClient.GetAiAvailabilityAsync();
        }
        catch (InvalidOperationException)
        {
            // A missing local API address cannot establish a country for BYOK.
            result = new(false, AiAvailabilityDto.Unavailable, "unknown");
        }

        if (generation != _regionCheckGeneration) return;
        _regionalAvailability = result;
        OnPropertyChanged(nameof(IsRegionAvailable));
        OnPropertyChanged(nameof(ShowRegionalNotice));
        OnPropertyChanged(nameof(RegionalNotice));
        OnPropertyChanged(nameof(ShowCreditPacks));
        OnPropertyChanged(nameof(ShowNoAiCreditsWarning));
        StartCreditCheckoutCommand.NotifyCanExecuteChanged();
        RefreshInputCommands();
    }
}

using KanbanTasker.Api.Client;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Presentation.ViewModels;

public sealed partial class AccountPlanViewModel
{
    private readonly KanbanApiClient? _regionalApiClient;
    private AiAvailabilityDto? _creditRegion;
    private long _creditRegionGeneration;

    public bool IsCreditRegionAvailable => _creditRegion?.Available == true;

    public string KoraAvailabilitySummary => IsCreditRegionAvailable
        ? BillingAiAccess
        : "Not currently available";

    private string CreditRegionNotice => _creditRegion is null
        ? "Checking Kora regional availability…"
        : AiRegionUnavailableException.MessageFor(_creditRegion.Reason, includeCredits: ShowCommerce);

    public async Task RefreshRegionalAvailabilityAsync()
    {
        var generation = ++_creditRegionGeneration;
        _creditRegion = null;
        NotifyCreditRegionChanged();
        AiAvailabilityDto result;
        try
        {
            result = _regionalApiClient is null
                ? new(false, AiAvailabilityDto.Unavailable, "unknown")
                : await _regionalApiClient.GetAiAvailabilityAsync();
        }
        catch (InvalidOperationException)
        {
            result = new(false, AiAvailabilityDto.Unavailable, "unknown");
        }

        if (generation != _creditRegionGeneration) return;
        _creditRegion = result;
        NotifyCreditRegionChanged();
    }

    private void NotifyCreditRegionChanged()
    {
        OnPropertyChanged(nameof(IsCreditRegionAvailable));
        OnPropertyChanged(nameof(KoraAvailabilitySummary));
        OnPropertyChanged(nameof(CanPurchaseAiCreditPacks));
        OnPropertyChanged(nameof(AiCreditPackStatus));
        OnPropertyChanged(nameof(ShowAiCreditPackStatus));
    }
}

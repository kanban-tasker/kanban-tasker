using KanbanTasker.Shared.Enums;

namespace KanbanTasker.Shared.Services;

/// <summary>A desktop-only destination, with refresh requested by external account/billing returns.</summary>
public sealed record AccountPlanNavigationRequest(AccountPlanSection Section, bool RefreshAccount = false, bool RecoverDeletion = false)
{
    public static AccountPlanSection ResolveSection(object? parameter) => parameter switch
    {
        AccountPlanNavigationRequest request when Enum.IsDefined(request.Section) => request.Section,
        AccountPlanSection section when Enum.IsDefined(section) => section,
        // Frame navigation may project a boxed enum as its underlying integer.
        int value when Enum.IsDefined(typeof(AccountPlanSection), value) => (AccountPlanSection)value,
        _ => AccountPlanSection.Account
    };
}

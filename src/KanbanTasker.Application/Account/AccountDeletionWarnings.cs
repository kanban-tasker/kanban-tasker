namespace KanbanTasker.Application.Account;

public static class AccountDeletionWarnings
{
    public static string Describe(string code) => code switch
    {
        "apple_subscription_external_management_required" =>
            "Manage or cancel any remaining App Store subscription in your Apple account settings. Deleting Kanban does not cancel it.",
        "google_play_subscription_external_management_required" =>
            "Manage or cancel any remaining Google Play subscription in Google Play. Deleting Kanban does not cancel it.",
        "billing_provider_cancel_not_supported" =>
            "A billing provider requires you to manage the subscription directly.",
        "billing_provider_contact_anonymization_not_supported" =>
            "A billing provider requires follow-up to remove retained contact information.",
        _ => "An account deletion outcome requires support review."
    };
}

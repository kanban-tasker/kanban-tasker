namespace KanbanTasker.Api.Notifications;

public sealed class FcmAuthenticationOptions
{
    public const string SectionName = "Notifications:Push:Fcm:Authentication";
    public const string ApplicationDefaultMode = "ApplicationDefault";
    public const string AzureWorkloadIdentityMode = "AzureWorkloadIdentity";

    public string Mode { get; set; } = ApplicationDefaultMode;
    public string ExternalAccountConfigJson { get; set; } = string.Empty;
    public string ExpectedAudience { get; set; } = string.Empty;
}

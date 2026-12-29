namespace KanbanTasker.Api.Attachments;

public sealed class AttachmentStorageOptions
{
    public string Provider { get; set; } = "AzureBlob";

    public string ConnectionString { get; set; } = string.Empty;

    public string AccountUrl { get; set; } = string.Empty;

    public string Container { get; set; } = "kanban-attachments";

    public bool UseManagedIdentity { get; set; }

    public bool DirectAccessCorsEnabled { get; set; } = true;

    public bool ConfigureCorsOnStartup { get; set; }

    public string[] CorsAllowedOrigins { get; set; } = [];

    public int CorsMaxAgeSeconds { get; set; } = 3600;
}

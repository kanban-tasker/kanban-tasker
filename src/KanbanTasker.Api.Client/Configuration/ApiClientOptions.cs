namespace KanbanTasker.Api.Client;

public sealed class ApiClientOptions
{
    public string BaseUrl { get; set; } = "http://localhost:5002";

    public int TimeoutSeconds { get; set; } = 10;

    public int AiTimeoutSeconds { get; set; } = 120;
}

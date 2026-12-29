namespace KanbanTasker.Api.Mcp.Admission;

public sealed class McpConcurrencyOptions
{
    public int Ingress { get; set; } = 128;
    public int Reads { get; set; } = 112;
    public int Writes { get; set; } = 16;
    public int QueueMilliseconds { get; set; } = 500;

    public int WritesPerUser { get; set; } = 2;
    public int WriteQueueLimit { get; set; } = 96;
    public int WriteQueueMilliseconds { get; set; } = 1500;
    public int IngressQueueMilliseconds { get; set; } = 1000;

    internal bool IsValid => Ingress is >= 2 and <= 1024 && Reads > 0 && Reads < Ingress &&
        Writes > 0 && Writes <= Ingress - Reads && QueueMilliseconds is >= 1 and <= 2000 &&
        IngressQueueMilliseconds is >= 1 and <= 2000 && WriteQueueMilliseconds is >= 1 and <= 2000 &&
        WriteQueueLimit is >= 0 and <= 1024 &&
        WritesPerUser is >= 1 and <= 4;
}

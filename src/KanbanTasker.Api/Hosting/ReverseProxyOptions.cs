namespace KanbanTasker.Api.Hosting;

public sealed class ReverseProxyOptions
{
    public const string SectionName = "ReverseProxy";

    public bool Enabled { get; set; }
    public bool NormalizeAppServiceMcpForwarding { get; set; }
    public int ForwardLimit { get; set; } = 1;
    public string[] KnownNetworks { get; set; } = [];
}

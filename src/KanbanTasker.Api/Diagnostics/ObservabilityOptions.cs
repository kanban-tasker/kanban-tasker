namespace KanbanTasker.Api.Diagnostics;

public sealed class ObservabilityOptions
{
    public const string SectionName = "OpenTelemetry";

    public bool Enabled { get; set; }
    public string Exporter { get; set; } = "None";
    public string ServiceName { get; set; } = "KanbanTasker.Api";
    public string OtlpEndpoint { get; set; } = string.Empty;
    public double CaptureRatio { get; set; } = 1.0;
}


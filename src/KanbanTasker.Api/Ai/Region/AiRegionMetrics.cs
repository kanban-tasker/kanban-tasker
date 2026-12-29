using System.Diagnostics.Metrics;
using KanbanTasker.Api.Diagnostics;

namespace KanbanTasker.Api.Ai.Region;

internal static class AiRegionMetrics
{
    private static readonly Meter Meter = new(KanbanApiMeters.Name);
    internal static readonly Counter<long> Decisions = Meter.CreateCounter<long>("kora_region_decisions_total");
    internal static readonly Counter<long> Updates = Meter.CreateCounter<long>("kora_region_database_updates_total");
    internal static readonly Histogram<double> PublisherCheckAge = Meter.CreateHistogram<double>("kora_region_publisher_check_age_seconds", "s");
    internal static readonly Histogram<double> DatabaseAge = Meter.CreateHistogram<double>("kora_region_database_age_seconds", "s");
}

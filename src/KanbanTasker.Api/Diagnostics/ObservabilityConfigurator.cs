using System.Diagnostics;
using System.Reflection;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;

namespace KanbanTasker.Api.Diagnostics;

public static class ObservabilityConfigurator
{
    // Separate API/worker processes can share one machine. A process-lifetime
    // opaque identifier avoids merging their measurements or exposing host names.
    private static readonly string ProcessInstanceId = Guid.NewGuid().ToString("D");

    public static void Configure(WebApplicationBuilder builder)
    {
        var configured = builder.Configuration
            .GetSection(ObservabilityOptions.SectionName)
            .Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        var aiConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
        var otlpEnvironmentEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
        var exporter = ResolveExporter(configured, aiConnectionString, otlpEnvironmentEndpoint);
        var otlpEndpoint = exporter == "Otlp"
            ? ResolveOtlpEndpoint(configured.OtlpEndpoint, otlpEnvironmentEndpoint)
            : null;

        if (exporter == "None")
        {
            return;
        }

        ConfigureLogging(builder.Logging, otlpEndpoint);

        var serviceName = string.IsNullOrWhiteSpace(configured.ServiceName)
            ? "KanbanTasker.Api"
            : configured.ServiceName.Trim();
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
            Assembly.GetExecutingAssembly().GetName().Version?.ToString() ??
            "unknown";
        var captureRatio = Math.Clamp(configured.CaptureRatio, 0.01, 1.0);
        var openTelemetry = builder.Services.AddOpenTelemetry();
        // Export processors may queue the same Activity immediately. Sanitize
        // before any exporter is registered, including Azure Monitor's pipeline.
        openTelemetry.WithTracing(tracing => tracing.AddProcessor(new SafeActivityProcessor()));

        if (exporter == "AzureMonitor")
        {
            // Azure resource detectors run as part of UseAzureMonitor. Apply the
            // product identity afterwards so the App Service name cannot replace
            // the stable logical service name.
            openTelemetry.UseAzureMonitor(options =>
            {
                options.ConnectionString = aiConnectionString;
                options.SamplingRatio = (float)captureRatio;
                // The category filter below applies request sampling to routine logs.
                options.EnableTraceBasedLogsSampler = false;
            });
        }

        openTelemetry.WithTracing(tracing =>
        {
            tracing
                .SetSampler(new TraceIdRatioBasedSampler(captureRatio))
                .AddSource(KanbanApiMeters.Name)
                .AddSource(KanbanTasker.DataAccess.Diagnostics.PersistenceTelemetry.SourceName);
            Npgsql.TracerProviderBuilderExtensions.AddNpgsql(tracing);
            if (exporter == "Otlp")
            {
                tracing
                    .AddAspNetCoreInstrumentation(options => options.RecordException = false)
                    .AddHttpClientInstrumentation(options => options.RecordException = false);
            }
        });

        openTelemetry.WithMetrics(metrics =>
        {
            metrics
                .AddRuntimeInstrumentation()
                .AddMeter(KanbanApiMeters.Name, KanbanTasker.Application.Diagnostics.KanbanApplicationMeters.Name,
                    Mcp.Admission.McpAdmissionMetrics.Name)
                .AddView(instrument => ResolveMetricView(instrument.Name));
            Npgsql.MeterProviderBuilderExtensions.AddNpgsqlInstrumentation(metrics, _ => { });
            if (exporter == "Otlp")
            {
                metrics
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation();
            }
        });

        openTelemetry.ConfigureResource(resourceBuilder =>
        {
            resourceBuilder.AddService(serviceName, serviceVersion: version,
                serviceInstanceId: ResolveInstanceId(Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID")));
            resourceBuilder.AddAttributes(new Dictionary<string, object>
            {
                ["deployment.environment.name"] = builder.Environment.EnvironmentName
            });
        });

        if (exporter == "Otlp")
        {
            openTelemetry.WithTracing(tracing => tracing.AddOtlpExporter(options =>
            {
                options.Endpoint = otlpEndpoint!;
                options.Protocol = OtlpExportProtocol.Grpc;
            }));
            openTelemetry.WithMetrics(metrics => metrics.AddOtlpExporter(options =>
            {
                options.Endpoint = otlpEndpoint!;
                options.Protocol = OtlpExportProtocol.Grpc;
            }));
        }
    }

    public static string ResolveExporter(
        ObservabilityOptions configured,
        string? applicationInsightsConnectionString,
        string? otlpEnvironmentEndpoint)
    {
        if (!configured.Enabled)
        {
            return "None";
        }

        var requested = configured.Exporter?.Trim();
        if (string.IsNullOrWhiteSpace(requested) || requested.Equals("Auto", StringComparison.OrdinalIgnoreCase))
        {
            requested = !string.IsNullOrWhiteSpace(applicationInsightsConnectionString)
                ? "AzureMonitor"
                : !string.IsNullOrWhiteSpace(configured.OtlpEndpoint) ||
                  !string.IsNullOrWhiteSpace(otlpEnvironmentEndpoint)
                    ? "Otlp"
                    : "None";
        }

        if (requested.Equals("AzureMonitor", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
            {
                throw new InvalidOperationException(
                    "APPLICATIONINSIGHTS_CONNECTION_STRING is required for the AzureMonitor exporter.");
            }
            if (!string.IsNullOrWhiteSpace(configured.OtlpEndpoint) ||
                !string.IsNullOrWhiteSpace(otlpEnvironmentEndpoint))
            {
                throw new InvalidOperationException(
                    "AzureMonitor and OTLP exporters cannot be enabled at the same time.");
            }
            return "AzureMonitor";
        }

        if (requested.Equals("Otlp", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
            {
                throw new InvalidOperationException(
                    "AzureMonitor and OTLP exporters cannot be enabled at the same time.");
            }
            return "Otlp";
        }

        if (requested.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "None";
        }

        throw new InvalidOperationException("OpenTelemetry:Exporter must be None, AzureMonitor, Otlp, or Auto.");
    }

    internal static void ConfigureLogging(ILoggingBuilder logging, Uri? otlpEndpoint)
    {
        logging.AddOpenTelemetry(options =>
        {
            options.IncludeFormattedMessage = false;
            // ASP.NET logging scopes carry raw RequestPath, connection, and
            // request identifiers. The safe telemetry category supplies only
            // its explicit allowlisted state plus OpenTelemetry correlation.
            options.IncludeScopes = false;
            options.ParseStateValues = true;
            if (otlpEndpoint is not null)
            {
                options.AddOtlpExporter(exporterOptions =>
                {
                    exporterOptions.Endpoint = otlpEndpoint;
                    exporterOptions.Protocol = OtlpExportProtocol.Grpc;
                });
            }
        });
        logging.Services.Configure<AspNetCoreTraceInstrumentationOptions>(options =>
            options.RecordException = false);
        logging.Services.Configure<HttpClientTraceInstrumentationOptions>(options =>
            options.RecordException = false);
        logging.AddFilter<OpenTelemetryLoggerProvider>((category, level) =>
            ShouldExportLogCategory(category, level));
    }

    internal static bool ShouldExportLogCategory(string? category, LogLevel level) =>
        (category == SafeTelemetry.StagingForwardingLogCategory && level == LogLevel.Information) ||
        (string.Equals(category, SafeTelemetry.FailureLogCategory, StringComparison.Ordinal) && level == LogLevel.Warning) ||
        (string.Equals(category, SafeTelemetry.LogCategory, StringComparison.Ordinal) &&
        level >= LogLevel.Information && (Activity.Current is null || Activity.Current.Recorded));

    internal static MetricStreamConfiguration? ResolveMetricView(string instrumentName)
    {
        if (instrumentName.StartsWith("http.client.", StringComparison.Ordinal))
        {
            return MetricStreamConfiguration.Drop;
        }

        if (instrumentName.StartsWith("db.client.", StringComparison.Ordinal))
        {
            return new MetricStreamConfiguration
            {
                // Npgsql operation metrics include the server host and port by
                // default. Keep only bounded logical dimensions in durable
                // production telemetry.
                TagKeys =
                [
                    "db.client.connection.pool.name",
                    "db.client.connection.state",
                    "db.system.name"
                ]
            };
        }

        return null;
    }

    internal static string ResolveInstanceId(string? platformInstanceId) =>
        string.IsNullOrWhiteSpace(platformInstanceId) ? ProcessInstanceId : platformInstanceId.Trim();

    private static Uri ResolveOtlpEndpoint(string? configuredEndpoint, string? environmentEndpoint)
    {
        var endpoint = string.IsNullOrWhiteSpace(configuredEndpoint)
            ? environmentEndpoint
            : configuredEndpoint;
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                "OpenTelemetry:OtlpEndpoint must be an absolute HTTP or HTTPS URI.");
        }

        return uri;
    }
}

using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Attachments;

public sealed class AttachmentStorageCorsStartupService(
    AzureBlobAttachmentStorage storage,
    IOptions<AttachmentStorageOptions> options,
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ILogger<AttachmentStorageCorsStartupService> logger) : IHostedService
{
    private static readonly string[] DevelopmentOrigins =
    [
        "http://localhost:5173",
        "http://localhost:5174",
        "http://localhost:5175",
        "https://localhost:5173"
    ];

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value;
        if (!configured.DirectAccessCorsEnabled || !configured.ConfigureCorsOnStartup)
        {
            return;
        }

        var origins = ResolveAllowedOrigins(configured);

        if (origins.Length == 0)
        {
            logger.LogWarning("Attachment storage CORS startup configuration is enabled but no allowed origins are configured.");
            return;
        }

        try
        {
            await storage.ConfigureCorsAsync(origins, configured.CorsMaxAgeSeconds, cancellationToken);
            logger.LogInformation(
                "Configured attachment storage Blob CORS for {OriginCount} origin(s).",
                origins.Length);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Attachment storage Blob CORS startup configuration failed. Direct browser uploads may fail preflight until storage CORS is configured.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private string[] ResolveAllowedOrigins(AttachmentStorageOptions configured)
    {
        var attachmentOrigins = NormalizeOrigins(configured.CorsAllowedOrigins);
        if (attachmentOrigins.Length > 0)
        {
            return attachmentOrigins;
        }

        var apiOrigins = NormalizeOrigins(configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []);
        if (apiOrigins.Length > 0)
        {
            return apiOrigins;
        }

        return environment.IsDevelopment()
            ? DevelopmentOrigins
            : [];
    }

    private static string[] NormalizeOrigins(IEnumerable<string> origins) =>
        origins
            .Select(origin => origin.Trim())
            .Where(origin => origin.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

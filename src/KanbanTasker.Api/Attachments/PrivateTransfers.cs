using KanbanTasker.Application.Attachments;
using KanbanTasker.Application.Feedback;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Attachments;

public static class PrivateTransfers
{
    // Only the server-issued export key selects a fixed file name. Ordinary uploads
    // retain their existing disposition even when their original name ends in .zip.
    internal static string DownloadDisposition(string key) =>
        key.StartsWith("workspace-exports/", StringComparison.Ordinal) && key.EndsWith(".zip", StringComparison.Ordinal)
            ? "attachment; filename=\"kanban-workspace.zip\""
            : "attachment";

    // The key comes from the protected upload grant, never the client filename.
    internal static long UploadLimit(string key, AttachmentOptions tasks, FeedbackOptions feedback) =>
        key.StartsWith("feedback/", StringComparison.Ordinal)
            ? feedback.Screenshots.MaxImageSizeBytes : tasks.MaxFileSizeBytes;

    public static void MapPrivateTransfers(this WebApplication app)
    {
        // As with Azure SAS, issuance requires the normal workspace or feedback authorization.
        // Redemption requires a short-lived, operation-specific grant. Never trust a filename in the request.
        app.MapPut("/transfers", async (HttpContext context, DiskStorage storage, IOptions<AttachmentOptions> options,
            IOptions<FeedbackOptions> feedback, CancellationToken ct) =>
        {
            var grant = storage.ReadGrant(context.Request.Query["grant"]);
            if (grant?.Length is not long length) return Results.StatusCode(403);
            if (length < 0 || length > UploadLimit(grant.Key, options.Value, feedback.Value) || context.Request.ContentLength != length)
                return Results.BadRequest();
            var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = length;
            try
            {
                await storage.CommitAsync(grant.Key, context.Request.Body, grant.ContentType, length, null, ct);
                var metadata = await storage.GetPropertiesAsync(grant.Key, ct);
                context.Response.Headers.ETag = metadata.ETag;
                return Results.StatusCode(201);
            }
            catch (InvalidOperationException) { return Results.Conflict(); }
            catch (InvalidDataException) { return Results.BadRequest(); }
        }).AllowAnonymous();

        app.MapGet("/transfers", async (HttpContext context, DiskStorage storage, CancellationToken ct) =>
        {
            if (storage.ReadGrant(context.Request.Query["grant"]) is not { Length: null } grant)
                return Results.StatusCode(403);
            try
            {
                var download = await storage.OpenReadAsync(grant.Key, ct);
                context.Response.Headers.CacheControl = "private, no-store";
                context.Response.Headers.ContentDisposition = DownloadDisposition(grant.Key);
                return Results.Stream(download.Content, "application/octet-stream");
            }
            catch (AttachmentStorageNotFoundException) { return Results.NotFound(); }
        }).AllowAnonymous();
    }
}

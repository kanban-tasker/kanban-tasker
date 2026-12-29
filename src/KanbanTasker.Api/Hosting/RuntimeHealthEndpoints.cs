namespace KanbanTasker.Api.Hosting;

public static class RuntimeHealthEndpoints
{
    public static void MapRuntimeHealth(this WebApplication app)
    {
        app.MapGet("/health/live", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Json(new { status = "Healthy" });
        }).AllowAnonymous().DisableRateLimiting();

        app.MapGet("/health/ready", async (HttpContext context, RuntimeReadinessProbe readiness) =>
        {
            var ready = await readiness.IsReadyAsync(context.RequestAborted);
            context.Response.Headers.CacheControl = "no-store";
            if (!ready) context.Response.Headers.RetryAfter = "5";
            return Results.Json(new { status = ready ? "Healthy" : "Unhealthy" },
                statusCode: ready ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        }).AllowAnonymous().DisableRateLimiting();
    }
}

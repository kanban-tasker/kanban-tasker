using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;

namespace KanbanTasker.Api.Diagnostics;

public sealed class SafeRequestTelemetryMiddleware(
    RequestDelegate next,
    ILoggerFactory loggerFactory,
    RequestFailureEvidenceEmitter? failureEvidence = null,
    RequestLifecycleEvidenceEmitter? lifecycleEvidence = null)
{
    private readonly ILogger logger = loggerFactory.CreateLogger(SafeTelemetry.LogCategory);

    public async Task InvokeAsync(HttpContext context)
    {
        var stopwatch = Stopwatch.StartNew();
        context.Response.Headers[SafeTelemetry.TraceHeader] = SafeTelemetry.TraceId(context);
        RequestLifecycleEvidenceScope? lifecycle = null;
        try
        {
            lifecycle = lifecycleEvidence?.Begin(Activity.Current?.TraceId.ToString(),
                RequestFailureEvidence.Operation(context), context.RequestAborted);
        }
        catch
        {
            // Optional diagnostics must not prevent request dispatch.
        }

        try
        {
            await next(context);
        }
        finally
        {
            stopwatch.Stop();
            try
            {
                lifecycle?.Complete(context.Response.StatusCode);
            }
            catch
            {
                // Diagnostic observation cannot replace the HTTP outcome.
            }
            finally
            {
                lifecycle?.Dispose();
            }
            try
            {
                failureEvidence?.Record(context, stopwatch.Elapsed);
            }
            catch
            {
                // Diagnostic listeners must not replace the HTTP outcome or original failure.
            }
            var exception = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            var errorCode = SafeTelemetry.ErrorCode(context, exception);
            Activity.Current?.SetTag("kanban.error_code", errorCode);
            logger.LogInformation(
                "Request completed. Method={Method}; Route={Route}; StatusCode={StatusCode}; DurationMs={DurationMs}; TraceId={TraceId}; ErrorCode={ErrorCode}; ErrorType={ErrorType}; StackFrames={StackFrames}",
                context.Request.Method,
                SafeTelemetry.ResolveRoute(context),
                context.Response.StatusCode,
                stopwatch.Elapsed.TotalMilliseconds,
                SafeTelemetry.TraceId(context),
                errorCode,
                SafeTelemetry.ExceptionType(exception),
                SafeTelemetry.SanitizeStackFrames(exception));
        }
    }
}

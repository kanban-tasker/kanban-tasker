using System.Globalization;
using KanbanTasker.Api.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace KanbanTasker.Api.RateLimiting;

/// <summary>Asynchronous enforcement without synchronous Redis calls or a per-process fallback.</summary>
public sealed class RequestRateLimitingMiddleware(
    RequestDelegate next,
    IRequestRateLimiter limiter,
    RequestRateLimitPolicies policies)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint?.Metadata.GetMetadata<DisableRateLimitingAttribute>() is not null)
        {
            await next(context);
            return;
        }

        // Charge global first, including calls subsequently rejected by the endpoint
        // budget. A rejection must not refund or bypass the global abuse ceiling.
        var decision = await limiter.AcquireAsync(policies.Global(context), context.RequestAborted);
        if (decision.Outcome == RateLimitOutcome.Granted &&
            endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>() is { } enabled)
        {
            var policyName = enabled.PolicyName
                ?? throw new InvalidOperationException("Only registered named rate-limit policies are supported.");
            decision = await limiter.AcquireAsync(policies.Endpoint(context, policyName), context.RequestAborted);
        }

        if (decision.Outcome == RateLimitOutcome.Granted)
        {
            await next(context);
            return;
        }

        await RejectAsync(context, decision);
    }

    private static Task RejectAsync(HttpContext context, RateLimitDecision decision)
    {
        var exhausted = decision.Outcome == RateLimitOutcome.Exhausted;
        if (exhausted)
        {
            context.RequestServices.GetService<IApiAbuseEventLogger>()?.RecordRateLimited(context);
        }

        context.Response.StatusCode = exhausted
            ? StatusCodes.Status429TooManyRequests
            : StatusCodes.Status503ServiceUnavailable;
        if (!exhausted)
            RequestFailureEvidence.CaptureCode(context, "request_protection_unavailable");
        context.Response.Headers.RetryAfter = Math.Max(1, (long)Math.Ceiling(decision.RetryAfter.TotalSeconds))
            .ToString(CultureInfo.InvariantCulture);

        return context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = context.Response.StatusCode,
            Title = exhausted ? "Too many requests" : "Service temporarily unavailable",
            Detail = exhausted ? "Please wait a moment and try again." : "Request protection is temporarily unavailable. Please try again later."
        }, options: null, contentType: "application/problem+json", cancellationToken: context.RequestAborted);
    }
}

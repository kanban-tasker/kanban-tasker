using System.Net;
using KanbanTasker.Api.Diagnostics;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Hosting;

internal sealed record StagingForwardingProbe(bool PeerTrusted, int AddressCount, int SchemeCount,
    bool ForwardedHttps, IPAddress? ForwardedAddress)
{
    internal const string Header = "X-Kanban-Forwarding-Probe";

    internal static IApplicationBuilder UseTrustedForwarding(IApplicationBuilder app, IHostEnvironment environment,
        string? mcpHost = null, string? stagingHost = null)
    {
        var staging = environment.IsStaging();
        if (!staging && mcpHost is null) return app.UseForwardedHeaders();

        var options = app.ApplicationServices.GetRequiredService<IOptions<ForwardedHeadersOptions>>().Value;
        var nextAllowed = 0L;
        app.Use((context, next) =>
        {
            var probeHealth = staging && HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/health/live" &&
                              context.Request.Headers[Header] is { Count: 1 } marker && marker[0] == "1";
            var mcp = context.Request.Path == "/mcp" || context.Request.Path == "/mcp/";
            if (!mcp && !probeHealth) return next(context);
            var addressValues = context.Request.Headers[options.ForwardedForHeaderName];
            var multipleAddresses = addressValues.Count > 1 || (addressValues.Count == 1 && addressValues[0]?.Contains(',') == true);
            var expectedHost = mcp ? mcpHost ?? stagingHost : stagingHost;
            var nearest = multipleAddresses && IsCanonicalHost(context.Request.Host, expectedHost)
                ? GetNearestAppServiceEndpoint(context, options) : null;
            if (staging && (probeHealth || multipleAddresses))
            {
                // Bound diagnostic volume independently of health checks and their rate-limit exemption.
                var now = Environment.TickCount64;
                var previous = Volatile.Read(ref nextAllowed);
                if (now >= previous && Interlocked.CompareExchange(ref nextAllowed, now + 60_000, previous) == previous)
                    context.Features.Set(Capture(context, options, nearest));
            }
            if (nearest is not null) context.Request.Headers[options.ForwardedForHeaderName] = nearest;
            return next(context);
        });
        app.UseForwardedHeaders();
        if (!staging) return app;
        var logger = app.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger(SafeTelemetry.StagingForwardingLogCategory);
        return app.Use((context, next) =>
        {
            if (context.Features.Get<StagingForwardingProbe>() is { } probe)
            {
                context.Features.Set<StagingForwardingProbe>(null);
                try { probe.Report(context, options, logger, stagingHost); }
                catch (AggregateException) { /* A failed logging provider must not fail liveness. */ }
            }
            return next(context);
        });
    }

    // App Service appends its observed client endpoint to XFF, but emits one scheme for the TLS hop.
    // Retain only that endpoint before the framework validates and consumes the pair.
    private static string? GetNearestAppServiceEndpoint(HttpContext context, ForwardedHeadersOptions options)
    {
        var headers = context.Request.Headers;
        var addressValues = headers[options.ForwardedForHeaderName];
        var peer = context.Connection.RemoteIpAddress;
        if (options.ForwardLimit != 1 || peer is null || !IsTrusted(peer, options) ||
            headers[options.ForwardedProtoHeaderName] is not { Count: 1 } schemes ||
            !string.Equals(schemes[0], "https", StringComparison.OrdinalIgnoreCase))
            return null;

        var finalValue = addressValues[^1];
        if (string.IsNullOrWhiteSpace(finalValue)) return null;
        var nearest = finalValue[(finalValue.LastIndexOf(',') + 1)..].Trim();
        return IPEndPoint.TryParse(nearest, out var endpoint) && endpoint.Port != 0 ? nearest : null;
    }

    private static StagingForwardingProbe Capture(HttpContext context, ForwardedHeadersOptions options, string? nearest)
    {
        var peer = context.Connection.RemoteIpAddress;
        var trusted = peer is not null && IsTrusted(peer, options);
        var headers = context.Request.Headers;
        var addresses = headers.GetCommaSeparatedValues(options.ForwardedForHeaderName);
        var schemes = headers.GetCommaSeparatedValues(options.ForwardedProtoHeaderName);
        var expected = nearest ?? (addresses.Length == 1 ? addresses[0] : null);
        var address = expected is not null && IPEndPoint.TryParse(expected, out var endpoint)
            ? endpoint.Address : null;
        return new(trusted, addresses.Length, schemes.Length,
            schemes.Length == 1 && string.Equals(schemes[0], "https", StringComparison.OrdinalIgnoreCase), address);
    }

    private static bool IsKnown(IPAddress address, ForwardedHeadersOptions options) =>
        options.KnownProxies.Contains(address) || options.KnownIPNetworks.Any(network => network.Contains(address));

    private static bool IsTrusted(IPAddress address, ForwardedHeadersOptions options) =>
        IsKnown(address, options) || (address.IsIPv4MappedToIPv6 && IsKnown(address.MapToIPv4(), options));

    private static bool IsCanonicalHost(HostString host, string? expected) =>
        !string.IsNullOrEmpty(expected) && (
            string.Equals(host.Value, expected, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host.Value, expected + ":443", StringComparison.OrdinalIgnoreCase));

    private void Report(HttpContext context, ForwardedHeadersOptions options, ILogger logger, string? stagingHost)
    {
        var headers = context.Request.Headers;
        var consumed = ForwardedAddress is not null && SchemeCount == 1 &&
            !headers.ContainsKey(options.ForwardedForHeaderName) && !headers.ContainsKey(options.ForwardedProtoHeaderName);
        var host = context.Request.Host;
        logger.LogInformation("StagingForwardingProbe PeerTrusted={PeerTrusted} AddressCount={AddressCount} " +
            "SchemeCount={SchemeCount} ForwardedHttps={ForwardedHttps} PairConsumed={PairConsumed} " +
            "ClientMatches={ClientMatches} EffectiveHttps={EffectiveHttps} HostMatches={HostMatches}",
            PeerTrusted, AddressCount, SchemeCount, ForwardedHttps, consumed,
            ForwardedAddress is not null && ForwardedAddress.Equals(context.Connection.RemoteIpAddress),
            context.Request.IsHttps, IsCanonicalHost(host, stagingHost));
    }
}

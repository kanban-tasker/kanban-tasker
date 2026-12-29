using System;
using System.Threading;
using System.Threading.Tasks;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;

namespace KanbanTasker.WinUI.Diagnostics;

internal static class LocalOnlySentryOptions
{
    internal static void Configure(SentryOptions options, Action<SentryEvent> observe)
    {
        // The SDK requires a syntactically valid DSN to enable its exception hooks.
        // This reserved, non-routable name is never contacted: both events and transport are blocked.
        options.Dsn = "https://local-only@diagnostics.invalid/1";
        options.IsGlobalModeEnabled = true;
        options.SendDefaultPii = false;
        options.AutoSessionTracking = false;
        options.SendClientReports = false;
        options.MaxBreadcrumbs = 0;
        options.TracesSampleRate = 0;
        options.CacheDirectoryPath = null;
        options.DisableSystemDiagnosticsMetricsIntegration();
        options.DisableDiagnosticSourceIntegration();
        options.DisableUnobservedTaskExceptionCapture();
        options.Transport = new NeverNetworkTransport();
        options.SetBeforeSendLog(_ => null);
        options.SetBeforeSendMetric(_ => null);
        options.SetBeforeSend((evt, _) =>
        {
            try { observe(evt); } catch (Exception) { }
            return null; // Never serialize, cache or upload the original SDK event.
        });
    }

    private sealed class NeverNetworkTransport : ITransport
    {
        public Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

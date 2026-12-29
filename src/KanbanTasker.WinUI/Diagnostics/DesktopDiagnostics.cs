using System;
using System.IO;
using System.Linq;
using KanbanTasker.Diagnostics;
using Microsoft.UI.Dispatching;
using Sentry;
using Windows.Storage;

namespace KanbanTasker.WinUI.Diagnostics;

/// <summary>Optional, local-only capture, independent of account and workspace mode.</summary>
internal static class DesktopDiagnostics
{
    internal static IncidentStore? Store { get; private set; }
    internal static ManagedFaultRecorder? Recorder { get; private set; }
    internal static string CaptureStatus { get; private set; } = "disabled";
    private static IDisposable? sdk;
    private static bool initialized;
    private static bool captureEnabled;
    private static string appVersion = "0.0.0.0";

    internal static void InitializeProcess(string? reportRoot = null, bool enabled = true)
    {
        if (initialized) return;
        initialized = true;
        captureEnabled = enabled;
        try
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            appVersion = $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
            Store = new IncidentStore(reportRoot ?? Path.Combine(ApplicationData.Current.LocalFolder.Path, "Diagnostics"));
            Recorder = new ManagedFaultRecorder(Store);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
        }
        catch (Exception ex) { CaptureStatus = "unavailable:" + ex.GetType().Name; }
    }

    // Called in App's constructor: the SDK's WinUI integration needs Application.Current.
    internal static void InitializeApplication()
    {
        if (!captureEnabled || Store is null || sdk is not null) return;
        try
        {
            sdk = SentrySdk.Init(options => LocalOnlySentryOptions.Configure(options, ObserveSdkEvent));
            CaptureStatus = "sdk-local-only";
        }
        catch (Exception ex) { CaptureStatus = "unavailable:" + ex.GetType().Name; }
    }

    internal static void RunStartupCallback(Action callback) =>
        FatalCallbackBoundary.Run(callback, exception => CaptureEscapingCallback(exception, null));

    internal static bool TryEnqueueObserved(DispatcherQueue dispatcher, Action callback, DispatcherQueuePriority priority) =>
        dispatcher.TryEnqueue(priority, () => FatalCallbackBoundary.Run(callback,
            exception => CaptureEscapingCallback(exception, dispatcher)));

    internal static void CaptureEscapingCallback(Exception exception, DispatcherQueue? dispatcher)
    {
        try
        {
            if (!captureEnabled || Recorder is null) return;
            var id = Recorder.Capture(exception, recoverable: dispatcher is not null, appVersion);
            if (id != Guid.Empty && dispatcher is not null)
                dispatcher.TryEnqueue(() =>
                {
                    try { Recorder.DiscardRecovered(exception, id); } catch (Exception) { }
                });
        }
        catch (Exception) { /* Failure to record must never alter exception propagation. */ }
    }

    private static void ObserveSdkEvent(SentryEvent evt)
    {
        var fatal = evt.SentryExceptions?.Any(e => e.Mechanism?.Handled == false &&
            e.Mechanism.Type?.Contains("UnhandledException", StringComparison.Ordinal) == true) == true;
        if (!fatal || evt.Exception is null) return;
        // If XAML recovers and its UI loop resumes, discard this provisional observation.
        var dispatcher = evt.SentryExceptions?.Any(e => e.Mechanism?.Type == "Microsoft.UI.Xaml.UnhandledException") == true
            ? DispatcherQueue.GetForCurrentThread() : null;
        CaptureEscapingCallback(evt.Exception, dispatcher);
    }

    private static void Shutdown()
    {
        try { Store?.MarkCleanExit(); } catch (Exception) { }
        try { sdk?.Dispose(); } catch (Exception) { }
    }
}

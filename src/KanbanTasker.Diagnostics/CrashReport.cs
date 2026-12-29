using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Serialization;

namespace KanbanTasker.Diagnostics;

public enum CaptureBackend { ManagedSdk, Crashpad }
public enum ReportDecision { AwaitingConsent, Approved, Sent, Declined }
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TechnicalFrame(Guid ModuleId, int MethodToken, int IlOffset);

// A closed schema: never serialize Exception, SentryEvent, logs, paths, or memory.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrashReport(
    Guid ReportId, Guid SessionId, DateTimeOffset OccurredAt, CaptureBackend Backend,
    string AppVersion, string RuntimeVersion, string OsVersion, string Architecture,
    uint ExceptionCode, string ExceptionType, TechnicalFrame[] Frames,
    Guid? NativeModuleId = null, ulong? NativeModuleOffset = null)
{
    public static CrashReport FromException(Guid sessionId, Exception exception, string appVersion = "2.0.4.0")
    {
        var frames = new StackTrace(exception, false).GetFrames() ?? [];
        var safeFrames = frames.Select(SafeFrame).Where(f => f is not null)
            .Cast<TechnicalFrame>().Take(16).ToArray();
        var type = exception.GetType();
        var exceptionType = type.Assembly == typeof(Exception).Assembly
            ? type.FullName ?? "Exception" : "ApplicationException";
        return new(Guid.NewGuid(), sessionId, DateTimeOffset.UtcNow, CaptureBackend.ManagedSdk,
            appVersion, Environment.Version.ToString(), Environment.OSVersion.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            unchecked((uint)exception.HResult), exceptionType, safeFrames);
    }

    private static TechnicalFrame? SafeFrame(StackFrame frame)
    {
        try
        {
            var method = frame.GetMethod();
            if (method is null || !IsApplicationModule(method.Module)) return null;
            return new(method.Module.ModuleVersionId, method.MetadataToken, frame.GetILOffset());
        }
        catch (Exception) { return null; }
    }

    private static bool IsApplicationModule(Module module) =>
        module.Assembly.GetName().Name?.StartsWith("KanbanTasker.", StringComparison.Ordinal) == true;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReportRecord(CrashReport Report, ReportDecision Decision, DateTimeOffset? ApprovedAt = null,
    DateTimeOffset? PromptedAt = null);
public sealed record CrashSession(Guid Id, int ProcessId, long ProcessStartTicks, bool CleanExit);

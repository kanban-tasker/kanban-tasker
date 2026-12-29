using System;
using System.Diagnostics;
using System.Text;

namespace KanbanTasker.WinUI.Helpers;

internal enum UnhandledExceptionSource { Xaml, AppDomain, UnobservedTask }

/// Exception messages, Data and rendered stack traces may contain customer data.
/// Only bounded runtime type/method metadata is admitted to this diagnostic.
internal static class UnhandledExceptionDiagnostic
{
    internal const int MaximumInnerExceptions = 3;
    internal const int MaximumFrames = 16;
    internal const int MaximumIdentifierLength = 160;
    internal const int MaximumLength = 4096;

    internal static string Format(UnhandledExceptionSource source, Exception? exception)
    {
        var result = new StringBuilder("Native exception. Source=");
        result.Append(SourceName(source));
        var remainingFrames = MaximumFrames;
        for (var depth = 0; exception is not null && depth <= MaximumInnerExceptions; depth++)
        {
            result.Append("; Exception[").Append(depth).Append("]=");
            AppendIdentifier(result, exception.GetType().FullName);
            result.Append("; HResult=0x").Append(exception.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture));
            AppendFrames(result, exception, ref remainingFrames);
            exception = exception.InnerException;
        }
        if (exception is not null) result.Append("; InnerTruncated=true");
        return result.ToString(0, Math.Min(result.Length, MaximumLength));
    }

    internal static void Write(UnhandledExceptionSource source, Exception? exception,
        Action<string> log, Action<string> sanitizedFallback)
    {
        string diagnostic;
        try { diagnostic = Format(source, exception); }
        catch { diagnostic = "Native exception diagnostic unavailable. Source=" + SourceName(source); }
        try { log(diagnostic); }
        catch
        {
            // A logger/provider failure must never replace the original fatal event.
            try { sanitizedFallback(diagnostic); }
            catch { }
        }
    }

    private static void AppendFrames(StringBuilder result, Exception exception, ref int remainingFrames)
    {
        var stack = new StackTrace(exception, false);
        var count = Math.Min(stack.FrameCount, remainingFrames);
        for (var index = 0; index < count; index++)
        {
            var method = stack.GetFrame(index)?.GetMethod();
            if (method is null) continue;
            result.Append("; Frame=");
            AppendIdentifier(result, method.DeclaringType?.FullName);
            result.Append('.');
            AppendIdentifier(result, method.Name);
        }
        remainingFrames -= count;
        if (stack.FrameCount > count) result.Append("; FramesTruncated=true");
    }

    private static void AppendIdentifier(StringBuilder result, string? identifier)
    {
        if (identifier is null) { result.Append("unknown"); return; }
        foreach (var character in identifier.AsSpan(0, Math.Min(identifier.Length, MaximumIdentifierLength)))
            result.Append(char.IsAsciiLetterOrDigit(character) || "._+`<>".IndexOf(character) >= 0 ? character : '_');
    }

    private static string SourceName(UnhandledExceptionSource source) => source switch
    {
        UnhandledExceptionSource.Xaml => "Xaml",
        UnhandledExceptionSource.AppDomain => "AppDomain",
        UnhandledExceptionSource.UnobservedTask => "UnobservedTask",
        _ => "Unknown"
    };
}

using System.Runtime.CompilerServices;
using KanbanTasker.WinUI.Helpers;
using Xunit;

namespace KanbanTasker.Presentation.Tests;

public sealed class UnhandledExceptionDiagnosticTests
{
    [Fact]
    public void OnlyTypeHResultAndMethodMetadataAreLogged()
    {
        var exception = Capture(3);
        exception.Data["secret-key"] = "private-token";
        var text = UnhandledExceptionDiagnostic.Format(UnhandledExceptionSource.Xaml, exception);
        Assert.Contains("Source=Xaml", text);
        Assert.Contains("System.InvalidOperationException", text);
        Assert.Contains("HResult=0x80131509", text);
        Assert.Contains("ThrowDeep", text);
        Assert.DoesNotContain("private-token", text);
        Assert.DoesNotContain("secret-key", text);
        Assert.DoesNotContain("https://", text);
        Assert.DoesNotContain("private-file", text);
        Assert.DoesNotContain(".cs:", text);
        Assert.DoesNotContain("line ", text);
    }

    [Fact]
    public void FramesAndInnerDepthAreBoundedAcrossEntireDiagnostic()
    {
        Exception exception = Capture(40);
        for (var index = 0; index < 10; index++) exception = new ApplicationException("private-token", exception);
        var text = UnhandledExceptionDiagnostic.Format(UnhandledExceptionSource.AppDomain, exception);
        Assert.Equal(4, text.Split("; Exception[").Length - 1);
        Assert.Contains("InnerTruncated=true", text);
        Assert.True(text.Length <= UnhandledExceptionDiagnostic.MaximumLength);
        text = UnhandledExceptionDiagnostic.Format(UnhandledExceptionSource.AppDomain, Capture(40));
        Assert.Equal(UnhandledExceptionDiagnostic.MaximumFrames, text.Split("; Frame=").Length - 1);
        Assert.Contains("FramesTruncated=true", text);
    }

    [Fact]
    public void SuccessfulLoggerDoesNotUseFallback()
    {
        string? logged = null;
        UnhandledExceptionDiagnostic.Write(UnhandledExceptionSource.UnobservedTask, Capture(1),
            value => logged = value, _ => throw new InvalidOperationException("Fallback must not execute"));
        Assert.Contains("Source=UnobservedTask", logged);
    }

    [Fact]
    public void ThrowingLoggerUsesOnlySanitizedFallbackAndCannotReplaceOriginalException()
    {
        var original = Capture(1);
        string? fallback = null;
        var failure = Record.Exception(() => UnhandledExceptionDiagnostic.Write(UnhandledExceptionSource.Xaml, original,
            _ => throw new IOException("logger-private-token"), value => fallback = value));
        Assert.Null(failure);
        Assert.Contains("System.InvalidOperationException", fallback);
        Assert.DoesNotContain("private-token", fallback);
        Assert.Same(original, Assert.Throws<InvalidOperationException>((Action)(() => throw original)));
    }

    [Fact]
    public void ThrowingFallbackAlsoCannotEscape()
    {
        Assert.Null(Record.Exception(() => UnhandledExceptionDiagnostic.Write(UnhandledExceptionSource.Xaml, Capture(1),
            _ => throw new IOException(), _ => throw new IOException())));
    }

    [Fact]
    public void NonExceptionAppDomainPayloadIsNeverStringified()
    {
        var text = UnhandledExceptionDiagnostic.Format(UnhandledExceptionSource.AppDomain, null);
        Assert.Equal("Native exception. Source=AppDomain", text);
        Assert.Equal("Native exception. Source=Unknown",
            UnhandledExceptionDiagnostic.Format((UnhandledExceptionSource)999, null));
    }

    [Fact]
    public void UnsafeExceptionPropertiesAreNeverEvaluated()
    {
        var text = UnhandledExceptionDiagnostic.Format(UnhandledExceptionSource.Xaml, new UnsafePropertiesException());
        Assert.Contains(nameof(UnsafePropertiesException), text);
        Assert.True(text.Length <= UnhandledExceptionDiagnostic.MaximumLength);
    }

    [Fact]
    public void ActualApplicationHooksPreserveUnhandledAndUnobservedSemantics()
    {
        using var stream = typeof(UnhandledExceptionDiagnosticTests).Assembly.GetManifestResourceStream("WinUi.App.Source");
        Assert.NotNull(stream);
        using var reader = new StreamReader(stream);
        var source = reader.ReadToEnd();
        Assert.Contains("UnhandledException += Application_UnhandledException;", source);
        Assert.Contains("AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;", source);
        Assert.Contains("TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;", source);
        var handlers = source[source.IndexOf("private void CurrentDomain_UnhandledException", StringComparison.Ordinal)..
            source.IndexOf("private async Task InitializeApplication", StringComparison.Ordinal)];
        Assert.DoesNotContain("Handled =", handlers);
        Assert.DoesNotContain(".Message", handlers);
        Assert.DoesNotContain(".StackTrace", handlers);
        Assert.Contains("e.SetObserved();", handlers);
        Assert.Contains("logger.Fatal(diagnostic)", handlers);
        Assert.Contains("logger.Error(diagnostic)", handlers);
    }

    private static Exception Capture(int depth)
    {
        try { ThrowDeep(depth); }
        catch (Exception exception) { return exception; }
        throw new InvalidOperationException("Expected fixture exception");
    }

    private sealed class UnsafePropertiesException : Exception
    {
        public override string Message => throw new InvalidOperationException("private-message");
        public override System.Collections.IDictionary Data => throw new InvalidOperationException("private-data");
        public override string? StackTrace => throw new InvalidOperationException("private-path");
        public override string ToString() => throw new InvalidOperationException("private-rendering");
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    private static void ThrowDeep(int depth)
    {
        if (depth == 0) throw new InvalidOperationException("private-token https://private.example/private-file");
        try { ThrowDeep(depth - 1); }
        finally { GC.KeepAlive(depth); }
    }
}

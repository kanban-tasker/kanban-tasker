using System.Text.RegularExpressions;

namespace KanbanTasker.Diagnostics;

public static partial class ReportValidation
{
    public static bool IsValid(CrashReport? report)
    {
        if (report is null || report.ReportId == Guid.Empty || report.SessionId == Guid.Empty || !Enum.IsDefined(report.Backend) ||
            report.Frames is null || report.Frames.Length > 16 ||
            !VersionPattern().IsMatch(report.AppVersion ?? "") ||
            !VersionPattern().IsMatch(report.RuntimeVersion ?? "") ||
            !VersionPattern().IsMatch(report.OsVersion ?? "") ||
            report.Architecture is not ("X64" or "X86" or "Arm64")) return false;
        if (report.Backend == CaptureBackend.Crashpad) return report.ExceptionType == "NativeException" && report.Frames.Length == 0;
        return IsExceptionType(report.ExceptionType) && report.Frames.All(f => f is not null &&
            f.ModuleId != Guid.Empty && IsMethodDefinitionToken(f.MethodToken) && f.IlOffset >= -1);
    }

    // ECMA-335 MethodDef table (0x06), with a nonzero row. Symbol resolution also checks the actual table size.
    public static bool IsMethodDefinitionToken(int token) =>
        ((uint)token >> 24) == 0x06 && (token & 0x00ffffff) != 0;

    private static bool IsExceptionType(string? name)
    {
        if (name == "ApplicationException") return true;
        if (string.IsNullOrWhiteSpace(name)) return false;
        try
        {
            var type = typeof(Exception).Assembly.GetType(name, false);
            return type is not null && typeof(Exception).IsAssignableFrom(type);
        }
        catch (Exception) { return false; } // Untrusted report metadata must not disable the store or intake.
    }

    [GeneratedRegex(@"^\d{1,5}(\.\d{1,5}){1,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}

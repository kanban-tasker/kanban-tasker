using System.Diagnostics;
using System.Globalization;

namespace KanbanTasker.Api.Diagnostics;

internal sealed record ReminderProcessIdentity(string InstanceId, int ProcessId, DateTimeOffset StartedAt,
    ulong LinuxStartTicks, string PidNamespace, string BootId)
{
    internal static ReminderProcessIdentity? Read()
    {
        try
        {
            if (!OperatingSystem.IsLinux()) return null;
            var instance = Environment.GetEnvironmentVariable("WEBSITE_INSTANCE_ID");
            if (instance is not { Length: > 0 and <= 128 } ||
                instance.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('-' or '_')))
                return null;
            var stat = File.ReadAllText("/proc/self/stat");
            var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var ticks = ulong.Parse(fields[19], CultureInfo.InvariantCulture);
            var pidNamespace = new FileInfo("/proc/self/ns/pid").LinkTarget;
            var boot = File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
            if (ticks == 0 || pidNamespace is not { Length: > 6 and < 64 } ||
                !pidNamespace.StartsWith("pid:[", StringComparison.Ordinal) || !pidNamespace.EndsWith(']') ||
                !ulong.TryParse(pidNamespace.AsSpan(5, pidNamespace.Length - 6), out _) ||
                !Guid.TryParseExact(boot, "D", out _)) return null;
            using var process = Process.GetCurrentProcess();
            return new(instance, process.Id, new DateTimeOffset(process.StartTime.ToUniversalTime()), ticks, pidNamespace, boot);
        }
        catch { return null; }
    }
}

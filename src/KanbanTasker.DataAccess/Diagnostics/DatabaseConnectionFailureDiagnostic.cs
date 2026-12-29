using System.Net.Sockets;
using Npgsql;

namespace KanbanTasker.DataAccess.Diagnostics;

/// <summary>Bounded provider diagnostics without messages, endpoints or connection details.</summary>
internal sealed record DatabaseConnectionFailureDiagnostic(string Family, string SqlState)
{
    internal static DatabaseConnectionFailureDiagnostic From(Exception exception)
    {
        var family = "other";
        Exception? current = exception;

        for (var depth = 0; current is not null && depth < 4; depth++, current = current.InnerException)
        {
            if (current is PostgresException server)
                return new("postgres", SafeSqlState(server.SqlState));

            family = current switch
            {
                TimeoutException => "timeout",
                OperationCanceledException => "cancellation",
                SocketException or IOException => "transport",
                NpgsqlException when family == "other" => "driver",
                _ => family
            };
        }

        return new(family, "none");
    }

    private static string SafeSqlState(string value) => value switch
    {
        "53300" or "53400" or "08001" or "08003" or "08006" or
        "57P01" or "57P02" or "57P03" or "57014" or "55P03" or
        "40001" or "40P01" or "28000" or "28P01" => value,
        _ => "other"
    };
}

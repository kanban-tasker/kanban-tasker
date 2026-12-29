using System.Text.Json;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Api.Diagnostics;

public sealed class AdminRuntimeInfo(IHostEnvironment environment) : IAdminRuntimeInfo
{
    public string Environment => environment.EnvironmentName;
    public AdminBuildDto Build { get; } = ReadBuild();

    private static AdminBuildDto ReadBuild()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "build-info.json");
            return JsonSerializer.Deserialize<AdminBuildDto>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))
                ?? new("Local", "Unknown");
        }
        catch (IOException) { return new("Local", "Unknown"); }
        catch (UnauthorizedAccessException) { return new("Local", "Unknown"); }
        catch (JsonException) { return new("Local", "Unknown"); }
    }
}

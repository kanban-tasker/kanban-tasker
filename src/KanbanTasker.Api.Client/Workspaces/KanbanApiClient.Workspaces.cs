using System.Net.Http.Json;
using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Models;

namespace KanbanTasker.Api.Client;

public sealed partial class KanbanApiClient
{
    public async Task<IReadOnlyList<WorkspaceDto>> GetWorkspacesAsync(
        CancellationToken cancellationToken = default,
        bool includeArchived = false,
        string? accountAccessToken = null) =>
        await ReadCompleteCollectionAsync(
            page => GetWorkspacesPageAsync(page, includeArchived, cancellationToken, accountAccessToken),
            cancellationToken);

    public async Task<WorkspaceDto?> GetWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<WorkspaceDto>($"api/v1/workspaces/{workspaceId}", cancellationToken, accountAccessToken: accountAccessToken);

    public async Task<WorkspaceDto> SaveWorkspaceAsync(WorkspaceDto workspace, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(workspace.Id == 0 ? HttpMethod.Post : HttpMethod.Patch,
            workspace.Id == 0 ? "api/v1/workspaces" : $"api/v1/workspaces/{workspace.Id}",
            workspace.Id == 0 ? JsonContent.Create(workspace) : JsonContent.Create(new UpdateWorkspaceRequestDto
            { Name = workspace.Name, Description = workspace.Description }), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WorkspaceDto>(cancellationToken))!;
    }

    public async Task ArchiveWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/archive", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task DeleteWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Delete, $"api/v1/workspaces/{workspaceId}", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<WorkspaceDeletionImpactDto> GetWorkspaceDeletionImpactAsync(
        int workspaceId,
        CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        (await GetJsonAsync<WorkspaceDeletionImpactDto>($"api/v1/workspaces/{workspaceId}/deletion-impact", cancellationToken, accountAccessToken: accountAccessToken))!;

    public async Task<WorkspaceExportJobDto> CreateWorkspaceExportAsync(
        int workspaceId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync($"api/v1/workspaces/{workspaceId}/exports", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WorkspaceExportJobDto>(cancellationToken))!;
    }

    public async Task<WorkspaceExportJobDto> GetWorkspaceExportAsync(
        Guid exportId,
        CancellationToken cancellationToken = default) =>
        (await GetJsonAsync<WorkspaceExportJobDto>($"api/v1/workspace-exports/{exportId}", cancellationToken))!;

    public async Task<WorkspaceExportDownloadLinkDto> CreateWorkspaceExportDownloadLinkAsync(
        Guid exportId,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsync($"api/v1/workspace-exports/{exportId}/download-link", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WorkspaceExportDownloadLinkDto>(cancellationToken))!;
    }

    public async Task<WorkspaceExportDownloadLinkDto> DownloadWorkspaceExportAsync(
        Guid exportId,
        Stream destination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        var link = await CreateWorkspaceExportDownloadLinkAsync(exportId, cancellationToken).ConfigureAwait(false);
        await DownloadBlobAsync(link.Url.AbsoluteUri, destination, cancellationToken).ConfigureAwait(false);
        return link;
    }

    public async Task CancelWorkspaceExportAsync(Guid exportId, CancellationToken cancellationToken = default)
    {
        var response = await httpClient.DeleteAsync($"api/v1/workspace-exports/{exportId}", cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    public async Task<WorkspaceImportCapacityDto> GetWorkspaceImportCapacityAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Get, "api/v1/workspace-imports/capacity", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WorkspaceImportCapacityDto>(cancellationToken)
            ?? throw new InvalidOperationException("The workspace import capacity could not be verified.");
    }

    public async Task<WorkspaceImportAttachmentsCapacityDto> CheckWorkspaceImportAttachmentsAsync(
        WorkspaceImportAttachmentsRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/workspace-imports/attachments/capacity", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WorkspaceImportAttachmentsCapacityDto>(cancellationToken)
            ?? throw new InvalidOperationException("The attachment import capacity could not be verified.");
    }

    public async Task<WorkspaceImportOperationResponseDto> ImportWorkspaceOperationAsync(
        WorkspaceImportOperationRequestDto request, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, "api/v1/workspace-imports/operations", JsonContent.Create(request), accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WorkspaceImportOperationResponseDto>(cancellationToken)
            ?? throw new InvalidOperationException("The workspace import receipt was empty.");
    }

    public async Task<WorkspaceImportOperationResponseDto?> GetWorkspaceImportOperationAsync(
        Guid operationId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Get, $"api/v1/workspace-imports/operations/{operationId:D}", null, accountAccessToken, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<WorkspaceImportOperationResponseDto>(cancellationToken)
            ?? throw new InvalidOperationException("The workspace import receipt was empty.");
    }

    public async Task<WorkspaceImportResponseDto> ImportWorkspaceAsync(
        WorkspaceImportRequestDto request,
        CancellationToken cancellationToken = default)
    {
        var response = await httpClient.PostAsJsonAsync("api/v1/workspace-imports", request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WorkspaceImportResponseDto>(cancellationToken))!;
    }

    public async Task<IReadOnlyList<WorkspaceImportRequestDto>> ExportOffboardingWorkspacesAsync(CancellationToken cancellationToken = default, string? accountAccessToken = null) =>
        await GetJsonAsync<IReadOnlyList<WorkspaceImportRequestDto>>("api/v1/workspace-exports/offboarding", cancellationToken, accountAccessToken: accountAccessToken) ?? [];

    public async Task<WorkspaceDto> RestoreWorkspaceAsync(int workspaceId, CancellationToken cancellationToken = default, string? accountAccessToken = null)
    {
        using var response = await SendAccountRequestAsync(HttpMethod.Post, $"api/v1/workspaces/{workspaceId}/restore", null, accountAccessToken, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<WorkspaceDto>(cancellationToken))!;
    }
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
namespace KanbanTasker.Shared.Services;

public interface ILocalToCloudMigrationService
{
    Task<LocalCloudMigrationAnalysis> AnalyzeAsync(CancellationToken cancellationToken = default);

    Task<LocalCloudMigrationResult> UploadAsync(Func<CancellationToken, Task> cloudHandoff,
        IProgress<CloudMigrationProgress>? progress = null, CancellationToken cancellationToken = default,
        int? expectedUserProfileId = null, long? expectedAuthenticationGeneration = null);

    Task<CloudMigrationRecovery> GetRecoveryAsync(int userProfileId, CancellationToken cancellationToken = default) =>
        Task.FromResult(new CloudMigrationRecovery(CloudMigrationRecoveryState.None, string.Empty));
}


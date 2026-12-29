namespace KanbanTasker.DataAccess.Repositories.Contracts;

public enum RuntimeAdmissionMode { Single, Multi }

/// <summary>Nonsecret identity of the shared infrastructure actually selected by this deployment.</summary>
public sealed record RuntimeAdmissionIdentity(RuntimeAdmissionMode Mode, string Deployment, string ConfigurationHash);

public sealed record RuntimeMembership(Guid ProcessId, long Epoch, RuntimeAdmissionIdentity Identity);

public sealed record RuntimeAdmissionSnapshot(long Epoch, RuntimeAdmissionIdentity? Identity, bool Draining, int ActiveMembers);

public sealed record RuntimeDrainPermit(long Epoch, Guid Token);

public interface IRuntimeAdmissionRepository
{
    Task<RuntimeMembership?> TryJoinAsync(RuntimeAdmissionIdentity identity, Guid processId, int leaseSeconds,
        CancellationToken cancellationToken);

    Task<bool> RenewAsync(RuntimeMembership membership, int leaseSeconds, CancellationToken cancellationToken);

    Task ReleaseAsync(RuntimeMembership membership, CancellationToken cancellationToken);

    Task<RuntimeAdmissionSnapshot> InspectAsync(CancellationToken cancellationToken);

    Task<RuntimeDrainPermit?> BeginDrainAsync(long expectedEpoch, CancellationToken cancellationToken);

    /// <summary>Operator-only boundary: expiry alone never proves that old binaries and external work stopped.</summary>
    Task<bool> TransitionAsync(RuntimeDrainPermit permit, RuntimeAdmissionIdentity target,
        bool oldProcessesVerifiedStopped, CancellationToken cancellationToken);
}

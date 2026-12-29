namespace KanbanTasker.DataAccess.Repositories.Contracts;

public interface IAccountDeletionProfileReader
{
    Task<AccountDeletionProfileSnapshot?> FindAsync(int? authenticatedProfileId, string provider,
        string subject, CancellationToken cancellationToken);
}

public sealed record AccountDeletionProfileSnapshot(
    int Id, string Email, string DisplayName, IReadOnlyList<AccountDeletionAppleIdentity> AppleIdentities);

public sealed record AccountDeletionAppleIdentity(string Issuer, string Subject);

namespace KanbanTasker.DataAccess.Repositories.Contracts;

/// <summary>New actor-owned work cannot begin after durable account deletion admission.</summary>
public class AccountDeletionAdmissionException() : Exception(
    "Account deletion has already been accepted. Check its progress before starting new work.");

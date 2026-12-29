namespace KanbanTasker.Application.Account;

public sealed class AccountDeletionConfirmationException()
    : InvalidOperationException("Type DELETE to confirm account deletion.");

using System;

namespace KanbanTasker.Shared.Services;

// An abandoned account's operation must not publish feedback into its replacement.
public sealed class ClientBillingAccountChangedException(string message) : OperationCanceledException(message);

using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess.Entities;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Email;

public sealed class ConfiguredTransactionalEmailSender(
    IOptions<EmailOptions> options,
    IEnumerable<ITransactionalEmailProviderSender> providerSenders) : ITransactionalEmailSender
{
    public Task SendAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken = default)
    {
        var provider = NormalizeProvider(options.Value.Provider);
        var sender = providerSenders.FirstOrDefault(candidate =>
            string.Equals(candidate.Provider, provider, StringComparison.OrdinalIgnoreCase));

        if (sender == null)
        {
            throw new InvalidOperationException(
                $"Email provider '{provider}' is not configured. Supported providers are: {GetSupportedProviders()}.");
        }

        return sender.SendAsync(message, cancellationToken);
    }

    private static string NormalizeProvider(string? provider) =>
        string.IsNullOrWhiteSpace(provider) ? "Smtp" : provider.Trim();

    private string GetSupportedProviders() =>
        string.Join(", ", providerSenders.Select(sender => sender.Provider).Order(StringComparer.OrdinalIgnoreCase));
}

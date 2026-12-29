using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess.Entities;
using Microsoft.Extensions.Options;
using PostmarkDotNet;
using System.Collections.Generic;
using System.Globalization;

namespace KanbanTasker.Api.Email;

public sealed class PostmarkTransactionalEmailSender(
    IOptions<EmailOptions> options,
    ILogger<PostmarkTransactionalEmailSender> logger) : ITransactionalEmailProviderSender
{
    public string Provider => "Postmark";

    public async Task SendAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken = default)
    {
        var emailOptions = options.Value;
        ValidateOptions(emailOptions);

        cancellationToken.ThrowIfCancellationRequested();
        var client = new PostmarkClient(emailOptions.Postmark.ServerToken.Trim());
        var response = await client.SendMessageAsync(BuildMessage(message, emailOptions));
        cancellationToken.ThrowIfCancellationRequested();

        if (response.Status != PostmarkStatus.Success)
        {
            throw new InvalidOperationException(
                $"Postmark send failed. ErrorCode={response.ErrorCode}; Message={response.Message}");
        }

        logger.LogInformation(
            "Transactional email sent through Postmark. EmailOutboxMessageId={EmailOutboxMessageId}; Template={EmailTemplate}; PostmarkMessageId={PostmarkMessageId}",
            message.Id,
            message.Template,
            response.MessageID);
    }

    internal static PostmarkMessage BuildMessage(
        TransactionalEmailOutboxMessageEntity message,
        EmailOptions options)
    {
        var postmarkMessage = new PostmarkMessage
        {
            From = FormatAddress(options.FromName, options.FromAddress),
            To = FormatAddress(message.RecipientDisplayName, message.RecipientEmail),
            ReplyTo = GetReplyToAddress(options),
            Subject = message.Subject,
            TextBody = message.BodyText,
            HtmlBody = string.IsNullOrWhiteSpace(message.BodyHtml) ? null : message.BodyHtml,
            MessageStream = string.IsNullOrWhiteSpace(options.Postmark.MessageStream)
                ? "outbound"
                : options.Postmark.MessageStream.Trim(),
            Tag = string.IsNullOrWhiteSpace(message.Template) ? null : message.Template,
            Metadata = new Dictionary<string, string>()
        };
        AddMetadata(postmarkMessage.Metadata, "outbox_id", message.Id.ToString(CultureInfo.InvariantCulture));
        AddMetadata(postmarkMessage.Metadata, "template", message.Template);
        return postmarkMessage;
    }

    private static void AddMetadata(IDictionary<string, string> metadata, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        metadata[key] = value.Length <= 80 ? value : value[..80];
    }

    private static string FormatAddress(string? displayName, string email)
    {
        email = email.Trim();
        return string.IsNullOrWhiteSpace(displayName)
            ? email
            : $"{displayName.Trim()} <{email}>";
    }

    private static string GetReplyToAddress(EmailOptions options) =>
        !string.IsNullOrWhiteSpace(options.ReplyToAddress)
            ? options.ReplyToAddress.Trim()
            : options.SupportEmail.Trim();

    private static void ValidateOptions(EmailOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.FromAddress))
        {
            throw new InvalidOperationException("Email:FromAddress is required when transactional email is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.Postmark.ServerToken))
        {
            throw new InvalidOperationException("Email:Postmark:ServerToken is required when Email:Provider is Postmark.");
        }
    }
}

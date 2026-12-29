using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess.Entities;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace KanbanTasker.Api.Email;

public sealed class SmtpTransactionalEmailSender(
    IOptions<EmailOptions> options,
    ILogger<SmtpTransactionalEmailSender> logger) : ITransactionalEmailProviderSender
{
    public string Provider => "Smtp";

    public async Task SendAsync(
        TransactionalEmailOutboxMessageEntity message,
        CancellationToken cancellationToken = default)
    {
        var emailOptions = options.Value;
        ValidateOptions(emailOptions);

        var mimeMessage = new MimeMessage();
        mimeMessage.From.Add(new MailboxAddress(
            string.IsNullOrWhiteSpace(emailOptions.FromName) ? "Kanban Tasker" : emailOptions.FromName.Trim(),
            emailOptions.FromAddress.Trim()));
        var replyToAddress = GetReplyToAddress(emailOptions);
        if (!string.IsNullOrWhiteSpace(replyToAddress))
        {
            mimeMessage.ReplyTo.Add(new MailboxAddress(
                string.IsNullOrWhiteSpace(emailOptions.FromName) ? "Kanban Tasker" : emailOptions.FromName.Trim(),
                replyToAddress));
        }

        mimeMessage.To.Add(new MailboxAddress(
            string.IsNullOrWhiteSpace(message.RecipientDisplayName) ? message.RecipientEmail : message.RecipientDisplayName,
            message.RecipientEmail));
        mimeMessage.Subject = message.Subject;
        mimeMessage.Body = BuildBody(message);

        using var client = new SmtpClient();
        var secureSocketOptions = emailOptions.Smtp.UseStartTls
            ? SecureSocketOptions.StartTls
            : SecureSocketOptions.None;

        await client.ConnectAsync(
            emailOptions.Smtp.Host.Trim(),
            emailOptions.Smtp.Port,
            secureSocketOptions,
            cancellationToken);
        if (!string.IsNullOrWhiteSpace(emailOptions.Smtp.Username))
        {
            await client.AuthenticateAsync(
                emailOptions.Smtp.Username.Trim(),
                emailOptions.Smtp.Password,
                cancellationToken);
        }

        await client.SendAsync(mimeMessage, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);

        logger.LogInformation(
            "Transactional email sent. EmailOutboxMessageId={EmailOutboxMessageId}; Template={EmailTemplate}",
            message.Id,
            message.Template);
    }

    private static MimeEntity BuildBody(TransactionalEmailOutboxMessageEntity message)
    {
        var builder = new BodyBuilder
        {
            TextBody = message.BodyText
        };
        if (!string.IsNullOrWhiteSpace(message.BodyHtml))
        {
            builder.HtmlBody = message.BodyHtml;
        }

        return builder.ToMessageBody();
    }

    private static void ValidateOptions(EmailOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.FromAddress))
        {
            throw new InvalidOperationException("Email:FromAddress is required when transactional email is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.Smtp.Host))
        {
            throw new InvalidOperationException("Email:Smtp:Host is required when transactional email is enabled.");
        }

        if (options.Smtp.Port <= 0)
        {
            throw new InvalidOperationException("Email:Smtp:Port must be a positive port number.");
        }
    }

    private static string GetReplyToAddress(EmailOptions options) =>
        !string.IsNullOrWhiteSpace(options.ReplyToAddress)
            ? options.ReplyToAddress.Trim()
            : options.SupportEmail.Trim();
}

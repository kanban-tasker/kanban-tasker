using System.Net.Mail;
using KanbanTasker.Api.Diagnostics;
using KanbanTasker.Application.Email;
using KanbanTasker.Application.Feedback;
using KanbanTasker.Application.Workers;
using Microsoft.Extensions.Options;
using KanbanTasker.DataAccess.Repositories.Contracts;

namespace KanbanTasker.Api.Feedback;

public sealed class FeedbackSupportEmailRecoveryService(
    IServiceScopeFactory scopeFactory,
    IOptions<EmailOptions> emailOptions,
    IOptions<FeedbackOptions> feedbackOptions,
    ILogger<FeedbackSupportEmailRecoveryService> logger,
    IWorkerShutdown? shutdown = null) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, shutdown?.StoppingToken ?? default);
        stoppingToken = stopping.Token;
        if (!IsConfigured(emailOptions.Value, feedbackOptions.Value))
        {
            logger.LogDebug("Feedback support email recovery is disabled because transactional support email is not configured.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                using var scope = scopeFactory.CreateScope();
                var service = scope.ServiceProvider.GetRequiredService<IUserFeedbackService>();
                var recovered = 0;
                var ran = await scope.ServiceProvider.GetRequiredService<WorkerSweepCoordinator>()
                    .RunAsync(WorkerSweep.FeedbackSupportEmails, Interval,
                        async token => { recovered = await service.RecoverMissingSupportEmailsAsync(token); }, stoppingToken);
                if (recovered > 0)
                {
                    logger.LogInformation("Recovered {FeedbackEmailCount} missing feedback support email outbox records.", recovered);
                }
                SafeTelemetry.RecordWorker("feedback-email-recovery", ran ? "success" : "not_due", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                SafeTelemetry.RecordWorker("feedback-email-recovery", "transient_failure", System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
                logger.LogWarning("Feedback support email recovery failed. ErrorType={ErrorType}", ex.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private static bool IsConfigured(EmailOptions email, FeedbackOptions feedback) =>
        email.Enabled &&
        MailAddress.TryCreate(feedback.SupportEmail?.Trim(), out _);
}

using System.Globalization;
using System.Text.RegularExpressions;
using KanbanTasker.DataAccess.Repositories.Contracts;
using KanbanTasker.Shared.Dto;

namespace KanbanTasker.Application.Admin;

public sealed partial class AdminFeedbackTriageService(
    IAdminFeedbackTriageRepository repository,
    IAdminObservabilityRepository audit)
{
    public async Task<AdminFeedbackTriageDto> GetAsync(long id, CancellationToken ct)
    {
        var result = await RunAsync(id, "feedback.triage.view", () => repository.GetAsync(id, ct));
        await audit.RecordAsync("feedback.triage.view", "feedback", Key(id), "succeeded", ct);
        return result;
    }

    public Task<AdminFeedbackTriageDto> UpdateAsync(long id, UpdateAdminFeedbackTriageDto request, CancellationToken ct) =>
        RunAsync(id, "feedback.triage", () =>
        {
            Validate(request);
            return repository.UpdateAsync(id, request, ct);
        });

    public async Task UpdateStatusAsync(long id, string status, CancellationToken ct) =>
        await RunAsync(id, "feedback.status", async () =>
        {
            ValidateStatus(status);
            await repository.UpdateStatusAsync(id, status, ct);
            return true;
        });

    private async Task<T> RunAsync<T>(long id, string action, Func<Task<T>> operation)
    {
        try { return await operation(); }
        catch (Exception ex)
        {
            var outcome = ex switch
            {
                AdminTriageConflictException => "conflict",
                ArgumentException => "invalid-request",
                KeyNotFoundException => "not-found",
                OperationCanceledException => "canceled",
                _ => "failed"
            };
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await audit.RecordAsync(action, "feedback", Key(id), outcome, timeout.Token);
            throw;
        }
    }

    private static void Validate(UpdateAdminFeedbackTriageDto request)
    {
        if (request.ExpectedRevision is null or < 0)
            throw new ArgumentException("An expected triage revision is required.");
        ValidateStatus(request.Status);
        if (request.Priority is not ("low" or "normal" or "high" or "urgent"))
            throw new ArgumentException("Choose a valid priority.");
        if (request.ResolutionNote?.Length > 4000)
            throw new ArgumentException("Resolution notes cannot exceed 4,000 characters.");
        if (request.DuplicateOfId is <= 0)
            throw new ArgumentException("Choose a valid original submission ID.");
        request.ResolutionNote = EmptyToNull(request.ResolutionNote);
        request.GithubIssueUrl = EmptyToNull(request.GithubIssueUrl);
        if (request.GithubIssueUrl is { } url && (url.Length > 2048 || !IssueUrl().IsMatch(url)))
            throw new ArgumentException("Use a canonical HTTPS GitHub issue URL, without a query or fragment.");
    }

    private static void ValidateStatus(string status)
    {
        if (status is not ("new" or "reviewed" or "closed"))
            throw new ArgumentException("Choose a valid feedback status.");
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string Key(long id) => id.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"\Ahttps://github\.com/[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/[A-Za-z0-9_-][A-Za-z0-9_.-]*/issues/[1-9][0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex IssueUrl();
}

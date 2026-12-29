using KanbanTasker.Shared.Services;
using KanbanTasker.Shared.Enums;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace KanbanTasker.WinUI.Services.Auth;

public sealed class ExternalAuthReturnCoordinator(
    INavigationService navigationService,
    ISettingsService settingsService,
    ILoggerService logger,
    Configuration.ClientEnvironmentOptions clientEnvironment) : IExternalAuthReturnCoordinator
{
    private const string PendingStatusSetting = "CloudWorkspace.PendingExternalAuthStatus";
    internal const string FeedbackScopeSetting = "CloudWorkspace.ExternalAuthFeedbackScope";
    private readonly ConcurrentQueue<Uri> _pendingUris = new();
    private readonly object _sync = new();
    private Attempt? _active;
    private PendingFeedback? _statusMessage;
    private sealed record PendingFeedback(string Message, string Scope);

    public IExternalAuthAttempt BeginAttempt(string returnUrl, ExternalAuthOperation operation, CancellationToken cancellationToken = default)
    {
        var uri = new Uri(returnUrl, UriKind.Absolute);
        if (!IsExternalAuthUri(uri) || !string.IsNullOrEmpty(uri.Query) || !Enum.IsDefined(operation)
            || operation == ExternalAuthOperation.AccountDeletionReauthorization && uri.AbsolutePath != "/apple")
            throw new ArgumentException("Invalid external sign-in destination.", nameof(returnUrl));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            if (_active is { IsActive: true })
                throw new InvalidOperationException("Another browser sign-in operation is already running.");
            _active?.Dispose();
            _active = new Attempt(uri, operation, cancellationToken, ReadFeedbackScope());
            return _active;
        }
    }

    public void QueueActivationUri(Uri uri)
    {
        if (IsExternalAuthUri(uri)) _pendingUris.Enqueue(uri);
    }

    public Task ProcessPendingAsync(CancellationToken cancellationToken = default)
    {
        while (_pendingUris.TryDequeue(out var uri))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryParseQuery(uri.Query, out var query))
            {
                logger.Warn("Ignored an ambiguous external sign-in return.");
                continue;
            }
            lock (_sync)
            {
                var attempt = _active;
                if (attempt == null || !attempt.Matches(uri, query))
                {
                    // Never queue credentials from an unsolicited, canceled, or previous-process return.
                    // A stale return must not navigate/refresh a newer operation's page.
                    if (attempt == null)
                    {
                        StoreStatusMessage($"This sign-in return is no longer active. Start sign-in again from {AccountLabel}.");
                        navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage,
                            new AccountPlanNavigationRequest(AccountPlanSection.Account));
                    }
                    continue;
                }

                if (!TryReadResult(attempt.Operation, uri, query, out var result, out var error)) continue;
                if (error != null)
                {
                    StoreStatusMessage(error, attempt.FeedbackScope);
                    attempt.Fail(new InvalidOperationException(error));
                }
                else
                {
                    // Feedback from an earlier unsolicited return does not belong
                    // to this successfully correlated authentication attempt.
                    _ = ConsumeStatusMessage();
                    attempt.Complete(result!);
                }
                // The owning command saves the session and refreshes account state.
                navigationService.NavigateTo(NavigationPageKeys.AccountPlanPage,
                    new AccountPlanNavigationRequest(AccountPlanSection.Account));
            }
        }
        return Task.CompletedTask;
    }

    // A failed sign-in cannot establish whether the independent server offers plans.
    private string AccountLabel => clientEnvironment.ProtocolScheme == "kanban-community" ? "Account" : "Account & plan";

    private string NormalizeAccountLabel(string message) =>
        message.Replace("Account & plan", AccountLabel, StringComparison.OrdinalIgnoreCase);

    private bool TryReadResult(ExternalAuthOperation operation, Uri uri, Dictionary<string, string> query,
        out string? result, out string? error)
    {
        result = null;
        error = null;
        if (uri.AbsolutePath == "/callback")
        {
            if (operation != ExternalAuthOperation.SignIn || query.Count != 2 ||
                !query.TryGetValue("ticket", out var ticket) || ticket.Length is < 20 or > 1900 ||
                !ticket.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return false;
            result = ticket;
            return true;
        }
        if (operation == ExternalAuthOperation.AccountDeletionReauthorization
            && query.GetValueOrDefault("flow") != "reauthorize_delete") return false;
        var expectedFlow = operation switch
        {
            ExternalAuthOperation.SignIn => "login",
            ExternalAuthOperation.Link => "link",
            ExternalAuthOperation.AccountDeletionReauthorization => "reauthorize_delete",
            _ => "reauthorize_unlink"
        };
        // Google's failure return uses the stored purpose; its successful return uses the UI flow.
        if (query.TryGetValue("flow", out var flow) && flow != expectedFlow
            && !(operation == ExternalAuthOperation.IdentityReauthorization && flow == "identity_reauthorization"))
            return false;
        var resultKeys = new[] { "code", "linked", "identityReauthorizationGrant", "appleReauthorizationGrant" };
        var errorKeys = new[] { "appleLinkError", "appleAuthError", "googleAuthError", "identityReauthorizationError", "appleReauthorizationError", "error" };
        var presentResults = resultKeys.Where(query.ContainsKey).ToArray();
        var presentErrors = errorKeys.Where(query.ContainsKey).ToArray();
        if (presentResults.Length + presentErrors.Length != 1) return false;
        if (presentErrors.Length == 1)
        {
            var key = presentErrors[0];
            var code = query[key];
            if (string.IsNullOrWhiteSpace(code)) return false;
            var message = query.GetValueOrDefault("message", string.Empty);
            error = key switch
            {
                "appleLinkError" => FormatAppleLinkError(code, message),
                "appleAuthError" => FormatAppleAuthError(code, message),
                "googleAuthError" => FormatGoogleAuthError(code, message),
                "identityReauthorizationError" => string.IsNullOrWhiteSpace(message) ? "Identity verification could not be completed." : message,
                "appleReauthorizationError" => $"Apple account deletion verification could not be completed. Try again from {AccountLabel}.",
                _ => "Browser sign-in was canceled or failed."
            };
            // Older servers still name Settings in native account-action fallbacks.
            // Keep this desktop presentation translation out of the shared API contract.
            error = NormalizeAccountLabel(error.Replace("from Settings", $"from {AccountLabel}", StringComparison.OrdinalIgnoreCase));
            return true;
        }
        var expected = operation switch
        {
            ExternalAuthOperation.SignIn => "code",
            ExternalAuthOperation.Link => "linked",
            ExternalAuthOperation.AccountDeletionReauthorization => "appleReauthorizationGrant",
            _ => "identityReauthorizationGrant"
        };
        if (presentResults[0] != expected || string.IsNullOrWhiteSpace(query[expected])) return false;
        if (operation == ExternalAuthOperation.Link)
        {
            if (!query[expected].Equals(uri.AbsolutePath.Trim('/'), StringComparison.OrdinalIgnoreCase)) return false;
            result = query.GetValueOrDefault("result", "linked");
        }
        else result = query[expected];
        return true;
    }

    public string? ConsumeStatusMessage()
    {
        lock (_sync)
        {
            var message = _statusMessage;
            if (message is null)
            {
                var saved = settingsService.Get(PendingStatusSetting, string.Empty);
                try { if (!string.IsNullOrWhiteSpace(saved)) message = JsonSerializer.Deserialize<PendingFeedback>(saved); }
                catch (JsonException) { /* Legacy unowned feedback is not an account result. */ }
            }
            _statusMessage = null;
            settingsService.Set(PendingStatusSetting, string.Empty);
            return message?.Scope == ReadFeedbackScope() && message?.Message is string text
                ? NormalizeAccountLabel(text) : null;
        }
    }

    private string ReadFeedbackScope() => settingsService.Get(FeedbackScopeSetting, string.Empty);

    private void StoreStatusMessage(string message, string? scope = null)
    {
        _statusMessage = new PendingFeedback(message, scope ?? ReadFeedbackScope());
        settingsService.Set(PendingStatusSetting, JsonSerializer.Serialize(_statusMessage));
    }

    private bool IsExternalAuthUri(Uri uri) =>
        uri.IsAbsoluteUri
        && uri.Scheme.Equals(clientEnvironment.ProtocolScheme, StringComparison.OrdinalIgnoreCase)
        && uri.Host.Equals("auth", StringComparison.OrdinalIgnoreCase)
        && uri.Port == -1 && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment)
        && ((clientEnvironment.ProtocolScheme == "kanban-community" && uri.AbsolutePath == "/callback")
            || uri.AbsolutePath.Equals("/apple", StringComparison.Ordinal) || uri.AbsolutePath.Equals("/google", StringComparison.Ordinal));

    private static bool TryParseQuery(string query, out Dictionary<string, string> result)
    {
        result = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            if (!result.TryAdd(key, value)) return false;
        }
        return true;
    }

    private sealed class Attempt : IExternalAuthAttempt
    {
        private readonly string _id = Guid.NewGuid().ToString("N");
        private readonly Uri _destination;
        private readonly TaskCompletionSource<string> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationTokenRegistration _cancellation;
        private int _disposed;
        public ExternalAuthOperation Operation { get; }
        public string ReturnUrl { get; }
        public Task<string> Completion => _completion.Task;
        // A received code is not a committed session. The owning exchange retains
        // exclusivity until its using scope ends; canceled/failed attempts can retry.
        public bool IsActive => Volatile.Read(ref _disposed) == 0 && !Completion.IsCanceled && !Completion.IsFaulted;

        public string FeedbackScope { get; }

        public Attempt(Uri destination, ExternalAuthOperation operation, CancellationToken cancellationToken, string feedbackScope)
        {
            FeedbackScope = feedbackScope;
            _destination = destination;
            Operation = operation;
            if (destination.AbsolutePath == "/callback")
            {
                _id = System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
                ReturnUrl = destination.AbsoluteUri + "?state=" + _id;
            }
            else ReturnUrl = destination.AbsoluteUri + "?authAttempt=" + _id;
            // Capture this immutable attempt, never the coordinator's mutable active field.
            _cancellation = cancellationToken.Register(() => _completion.TrySetCanceled(cancellationToken));
        }

        public bool Matches(Uri uri, Dictionary<string, string> query) =>
            !Completion.IsCompleted
            && uri.GetLeftPart(UriPartial.Path).Equals(_destination.GetLeftPart(UriPartial.Path), StringComparison.Ordinal)
            && query.TryGetValue(_destination.AbsolutePath == "/callback" ? "state" : "authAttempt", out var id) && id.Equals(_id, StringComparison.Ordinal);

        public void Complete(string result) => _completion.TrySetResult(result);
        public void Fail(Exception error) => _completion.TrySetException(error);
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _completion.TrySetCanceled();
            _cancellation.Dispose();
        }
    }

    private static string FormatAppleLinkError(string code, string message)
    {
        if (code.Equals("identity_link_conflict", StringComparison.OrdinalIgnoreCase))
        {
            return "That sign-in method is already linked to another Kanban account. Sign in with that account, or unlink it there before linking it here.";
        }

        return string.IsNullOrWhiteSpace(message)
            ? "Apple sign-in linking could not be completed."
            : message;
    }

    private string FormatAppleAuthError(string code, string message)
    {
        if (code.Equals("identity_link_conflict", StringComparison.OrdinalIgnoreCase))
        {
            return "That Apple sign-in method is already linked to another Kanban account.";
        }

        return string.IsNullOrWhiteSpace(message)
            ? $"Apple sign-in could not be completed. Try again from {AccountLabel}."
            : message;
    }

    private string FormatGoogleAuthError(string code, string message)
    {
        if (code.Equals("account_link_required", StringComparison.OrdinalIgnoreCase))
        {
            return $"An account already uses this verified email. Sign in with Microsoft or Apple, then link Google in {AccountLabel}.";
        }

        if (code.Equals("identity_link_conflict", StringComparison.OrdinalIgnoreCase))
        {
            return "That Google sign-in method is already linked to another Kanban account. Unlink it there before linking it here.";
        }

        return string.IsNullOrWhiteSpace(message)
            ? $"Google sign-in could not be completed. Try again from {AccountLabel}."
            : message;
    }
}

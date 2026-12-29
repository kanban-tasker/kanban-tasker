using System;
using System.Collections.Generic;
using KanbanTasker.Shared.Enums;

namespace KanbanTasker.WinUI.Services.Billing;

public static class BillingCheckoutReturnParser
{
    public static bool TryParse(
        Uri uri,
        out BillingCheckoutReturnRequest request,
        string expectedScheme = "kanban-community")
    {
        request = default!;
        if (!uri.IsAbsoluteUri || !uri.Scheme.Equals(expectedScheme, StringComparison.OrdinalIgnoreCase)
            || !uri.Host.Equals("billing", StringComparison.OrdinalIgnoreCase)
            || uri.Port != -1 || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        var query = ReadQuery(uri.Query);
        if (query is null) return false;
        var attemptId = Read(query, "billingAttempt");
        if (attemptId is not null && (!Guid.TryParseExact(attemptId, "N", out var id) || id.ToString("N") != attemptId)) return false;

        var path = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length == 2
            && path[0].Equals("checkout", StringComparison.OrdinalIgnoreCase)
            && path[1].Equals("cancel", StringComparison.OrdinalIgnoreCase))
        {
            request = new BillingCheckoutReturnRequest(
                BillingCheckoutReturnKind.CheckoutCancel,
                ReturnTarget: ReadReturnTarget(query), AttemptId: attemptId);
            return true;
        }

        if (path.Length == 2
            && path[0].Equals("portal", StringComparison.OrdinalIgnoreCase)
            && path[1].Equals("return", StringComparison.OrdinalIgnoreCase))
        {
            request = new BillingCheckoutReturnRequest(BillingCheckoutReturnKind.PortalReturn, AttemptId: attemptId);
            return true;
        }

        if (path.Length == 2
            && path[0].Equals("checkout", StringComparison.OrdinalIgnoreCase)
            && path[1].Equals("success", StringComparison.OrdinalIgnoreCase))
        {
            var provider = Read(query, "provider") ?? "stripe";
            var sessionId = Read(query, "session_id") ?? Read(query, "providerSessionId");
            if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(sessionId))
            {
                return false;
            }

            request = new BillingCheckoutReturnRequest(
                BillingCheckoutReturnKind.CheckoutSuccess,
                provider.Trim(),
                sessionId.Trim(),
                ReadReturnTarget(query), attemptId);
            return true;
        }

        return false;
    }

    private static string? Read(IReadOnlyDictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var value) ? value : null;

    private static BillingCheckoutReturnTarget ReadReturnTarget(IReadOnlyDictionary<string, string> query)
    {
        var value = Read(query, "return_to");
        return value?.Equals("ai_assistant", StringComparison.OrdinalIgnoreCase) == true
            || value?.Equals("ai", StringComparison.OrdinalIgnoreCase) == true
            ? BillingCheckoutReturnTarget.AiAssistant
            : BillingCheckoutReturnTarget.Settings;
    }

    private static IReadOnlyDictionary<string, string>? ReadQuery(string query)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return values;
        }

        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 0 || string.IsNullOrWhiteSpace(pair[0]))
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[0].Replace('+', ' '));
            var value = pair.Length == 2
                ? Uri.UnescapeDataString(pair[1].Replace('+', ' '))
                : string.Empty;
            if (!values.TryAdd(key, value)) return null;
        }

        return values;
    }
}

using KanbanTasker.Shared.Dto;
using KanbanTasker.Shared.Services;
using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KanbanTasker.WinUI.Services.Billing;

// Independent servers can enforce limits without offering a purchase flow.
// Opting in requires an approved return mode and a current account/product match.
internal static class IndependentBillingCatalog
{
    internal static bool IsConfigured(IConfiguration config, BillingOverviewDto overview, int? accountId)
    {
        var product = config["Billing:ProductCode"];
        var mode = config["Billing:CheckoutReturnMode"];
        return config["Billing:CheckoutProvider"] is null or "stripe"
            && product is { Length: >= 2 and <= 120 }
            && product.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_')
            && (string.Equals(mode, "DesktopBridge", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "Web", StringComparison.OrdinalIgnoreCase))
            && overview.BillingEnabled == true && accountId > 0
            && overview.Status is { } status && overview.Entitlements is { } access
            && status.SubscriptionStatus != "disabled" && status.ManagementMode != "disabled"
            && status.ProductCode == product && access.ProductCode == product
            && status.AccountId == accountId.Value.ToString(CultureInfo.InvariantCulture)
            && access.AccountId == status.AccountId;
    }

    // Re-fetching the catalog constructs new DTOs and feature dictionaries. Match
    // the displayed offer and exact currency/amount, not dictionary references.
    internal static bool IsCurrentOffer(IReadOnlyList<BillingPlanOption> offers, BillingPlanOption selected) =>
        selected.CheckoutAvailable && offers.Any(offer => offer.CheckoutAvailable
            && offer == (selected with { Plan = offer.Plan })
            && offer.Plan.UnitAmount == selected.Plan.UnitAmount
            && offer.Plan.Currency == selected.Plan.Currency);

    internal static IReadOnlyList<BillingPlanOption> Plans(BillingOverviewDto overview)
    {
        var plans = new List<BillingPlanOption>();
        foreach (var group in (overview.Plans ?? []).Where(p => !string.IsNullOrWhiteSpace(p?.PlanCode))
                     .GroupBy(p => p.PlanCode, StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() != 1) continue;
            var plan = group.Single();
            var free = string.Equals(plan.PlanCode, "free", StringComparison.OrdinalIgnoreCase);
            if (free ? plan.BillingInterval is not ("free" or "none") : plan.BillingInterval is not ("month" or "year")) continue;
            var name = Name(plan);
            var price = free ? "Free" : Price(plan);
            var status = overview.Status;
            var current = (overview.Entitlements.PlanCode ?? status.PlanCode) == plan.PlanCode;
            var offer = !free && !current && status.ManagementMode == "checkout"
                && IndependentCheckout.IsFree(status.SubscriptionStatus, status.AccessSource, status.PlanCode,
                    overview.Entitlements.PlanCode)
                && !status.CancelAtPeriodEnd && string.IsNullOrEmpty(status.Provider)
                && !plan.EffectiveFeatures.ContainsKey("usage.ai_credits.topup")
                && plan.CheckoutAvailable == true && price.Length != 0;
            var reason = price.Length == 0 ? "Current pricing is unavailable."
                : plan.CheckoutUnavailableReason ?? "Checkout is unavailable.";
            plans.Add(new(plan, plan.PlanCode, name, plan.BillingInterval, price, plan.Description ?? "",
                $"Subscribe to {name}", true, false, 0, offer, offer ? null : reason));
        }
        return plans;
    }

    internal static string? CurrentName(BillingOverviewDto overview)
    {
        var code = overview.Entitlements?.PlanCode ?? overview.Status?.PlanCode;
        if (string.IsNullOrWhiteSpace(code)) return null;
        var matches = overview.Plans?.Where(p => code.Equals(p?.PlanCode, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
        return matches is [var plan] && plan.PlanCode == code ? Name(plan) : null;
    }

    private static string Name(BillingPlanDto plan) =>
        string.IsNullOrWhiteSpace(plan.DisplayName) ? plan.PlanCode : plan.DisplayName;

    private static string Price(BillingPlanDto plan)
    {
        // Billing resolves web checkout against the default USD provider mapping.
        if (plan.UnitAmount is not > 0 || !string.Equals(plan.Currency, "usd", StringComparison.OrdinalIgnoreCase))
            return "";

        var interval = plan.BillingInterval == "year" ? "year" : "month";
        return string.Create(CultureInfo.InvariantCulture, $"USD {plan.UnitAmount.Value / 100m:0.00} / {interval}");
    }
}

using KanbanTasker.Api.Billing;
using KanbanTasker.Api.BillingEvents;
using KanbanTasker.Application.Billing;
using KanbanTasker.Application.Email;
using KanbanTasker.DataAccess.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace KanbanTasker.Api.Tests;

public sealed class BillingEmailTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoredMessagesFollowTheServerCatalogAndDeduplicateEvents(bool managed)
    {
        using var factory = new TestDbFactory();
        await using var db = factory.CreateDbContext();
        db.UserProfiles.Add(new UserProfileEntity { Id = 1, SubjectId = "test", Email = "test@example.invalid" });
        await db.SaveChangesAsync();
        var policy = new BillingOptions
        {
            Enabled = true,
            Catalog = managed ? new CatalogPolicy() : null,
            ProductCode = managed ? null : "studio_boards"
        };
        var outbox = CreateOutbox(factory);

        async Task Send(string eventType, string planCode, int credits = 0)
        {
            var envelope = new BillingProductEventEnvelope(eventType, 1, policy.BoundProduct!, "1", eventType,
                eventType, DateTimeOffset.UtcNow, new("stripe", "checkout_session", "one"), new()
                {
                    ["planCode"] = planCode, ["creditsGranted"] = credits,
                    ["currentPeriodEnd"] = "2028-02-02T10:00:00Z", ["usesManagedCatalog"] = !managed
                });
            foreach (var expected in new[] { "accepted", "duplicate" })
            {
                await using var scope = factory.CreateDbContext();
                var processor = new BillingProductEventProcessor(scope, new NullBillingGateway(), outbox,
                    NullLogger<BillingProductEventProcessor>.Instance, Options.Create(policy));
                Assert.Equal(expected, (await processor.ProcessAsync(envelope, default)).Status);
            }
        }

        var plan = managed ? "personal_monthly" : "studio_monthly";
        await Send("subscription.activated", plan);
        await Send("subscription.cancel_scheduled", plan);
        // Independent operators can use identical SKUs with different grant amounts.
        await Send("ai_credits.granted", "ai_credits_500", managed ? 500 : 42);
        var messages = await db.TransactionalEmailOutboxMessages.AsNoTracking().ToDictionaryAsync(m => m.Template);
        Assert.Equal(3, messages.Count);
        var activation = messages["subscription_activated"];
        var cancellation = messages["subscription_cancel_scheduled"];
        var topUp = messages["ai_credits_purchased"];
        var subject = managed ? "Your Kanban Tasker Personal plan" : "Your Kanban Tasker subscription";
        Assert.Equal($"{subject} is active", activation.Subject);
        Assert.Equal($"{subject} is scheduled to cancel", cancellation.Subject);
        foreach (var body in new[] { activation.BodyText, activation.BodyHtml, cancellation.BodyText, cancellation.BodyHtml })
        {
            Assert.Contains(managed ? "Personal Monthly" : "Studio Monthly", body);
            Assert.Contains("Stripe", body);
        }
        foreach (var body in new[] { topUp.BodyText, topUp.BodyHtml })
            Assert.Contains(managed ? "500 AI credits" : "42 AI credits", body);

        if (managed)
        {
            Assert.Contains("Free Cloud", cancellation.BodyText);
            Assert.Contains("Microsoft To Do", cancellation.BodyHtml);
            Assert.Contains("Kora AI", topUp.BodyHtml);
        }
        else
        {
            foreach (var message in messages.Values)
            {
                foreach (var token in new[] { "Personal", "Free Cloud", "Microsoft To Do", "Kora AI", "500 AI credits" })
                    Assert.DoesNotContain(token, message.Subject + message.BodyText + message.BodyHtml);
            }
        }
    }

    [Fact]
    public async Task IndependentPlanNamesAreEncodedInHtmlAndExcludedFromSubjects()
    {
        using var factory = new TestDbFactory();
        var outbox = CreateOutbox(factory);
        await outbox.EnqueueAsync(new TransactionalEmailRequest(
            TransactionalEmailTemplate.SubscriptionActivated, "test@example.invalid", "Test",
            TemplateData: new Dictionary<string, string?> { ["planName"] = "Studio <Pro> & Team" }));

        await using var db = factory.CreateDbContext();
        var row = await db.TransactionalEmailOutboxMessages.SingleAsync();
        Assert.DoesNotContain("Studio", row.Subject);
        Assert.Contains("Studio <Pro> & Team", row.BodyText);
        Assert.Contains("Studio &lt;Pro&gt; &amp; Team", row.BodyHtml);
        Assert.DoesNotContain("<Pro>", row.BodyHtml);
    }

    private static TransactionalEmailOutbox CreateOutbox(TestDbFactory factory) =>
        new(factory, Options.Create(new EmailOptions { Enabled = true }),
            TimeProvider.System, NullLogger<TransactionalEmailOutbox>.Instance);
}

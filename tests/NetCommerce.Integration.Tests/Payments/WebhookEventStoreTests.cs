using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Finance.Domain.Webhooks;
using NetCommerce.Finance.Infrastructure.Services;
using NetCommerce.Integration.Tests.Fixtures;
using Shouldly;

namespace NetCommerce.Integration.Tests.Payments;

[Trait("Category", "RequiresDocker")]
public sealed class WebhookEventStoreTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    /// <summary>Refunds and disputes carry no PaymentIntent of their own.</summary>
    [Fact]
    public async Task Claim_WithoutPaymentIntent_ShouldSucceedOnce()
    {
        using var scope = Fixture.Host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWebhookEventStore>();
        var eventId = $"evt_{Guid.NewGuid():N}";

        (await store.TryClaimEventAsync(eventId, "charge.dispute.created", paymentIntentId: null)).ShouldBeTrue();
        (await store.TryClaimEventAsync(eventId, "charge.dispute.created", paymentIntentId: null)).ShouldBeFalse();
    }

    [Fact]
    public async Task Purge_ShouldDeleteOnlyEventsPastRetention()
    {
        using var scope = Fixture.Host.Services.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<IWebhookEventStore>();
        var oldEvent = $"evt_{Guid.NewGuid():N}";
        var recentEvent = $"evt_{Guid.NewGuid():N}";
        (await store.TryClaimEventAsync(oldEvent, "charge.refunded", null)).ShouldBeTrue();
        (await store.TryClaimEventAsync(recentEvent, "charge.refunded", null)).ShouldBeTrue();

        await using var db = Fixture.CreateFinanceDbContext();
        var pastRetention = DateTime.UtcNow - WebhookEventPurgeJob.Retention - TimeSpan.FromDays(1);
        await db.Database.ExecuteSqlAsync(
            $"""UPDATE finance.processed_webhook_events SET "ReceivedAt" = {pastRetention} WHERE "StripeEventId" = {oldEvent}""");

        await store.PurgeOldEventsAsync(WebhookEventPurgeJob.Retention);

        var left = await db.Set<ProcessedWebhookEvent>().Select(e => e.StripeEventId).ToListAsync();
        left.ShouldContain(recentEvent);
        left.ShouldNotContain(oldEvent);
    }
}

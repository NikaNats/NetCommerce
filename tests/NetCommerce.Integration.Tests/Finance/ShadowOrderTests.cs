#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Domain.Orders;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Finance;

/// <summary>Money without an order gets exactly one order, however often and however fast it is asked for.</summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public class ShadowOrderTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task OneChargeResolvedManyTimesAtOnce_GetsOnePaidOrder()
    {
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ResolveAsync("pi_ghost")));
        var again = await ResolveAsync("pi_ghost");
        var other = await ResolveAsync("pi_other");

        answers.ShouldAllBe(a => a.IsSuccess && a.Value == again.Value);
        other.Value.ShouldNotBe(again.Value);

        await using var db = Fixture.CreateOrderingDbContext();
        var order = await db.Orders.AsNoTracking()
            .SingleAsync(o => o.PaymentTransactionId == "pi_ghost", TestContext.Current.CancellationToken);
        order.Id.ShouldBe(again.Value);
        order.Status.ShouldBe(OrderStatus.Paid);
        order.TotalAmount.Amount.ShouldBe(85m);
    }

    private async Task<Result<Guid>> ResolveAsync(string charge)
    {
        await using var scope = Fixture.Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result<Guid>>(
            new CreateShadowOrderCommand(charge, 85m, "GEL", "nino", "Found at Stripe"));
    }
}

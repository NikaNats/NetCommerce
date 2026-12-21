#nullable enable
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NetCommerce.Catalog.Application.Products.DTOs;
using NetCommerce.Catalog.Application.Products.Queries;
using NetCommerce.Catalog.Domain.Categories;
using NetCommerce.Catalog.Domain.Products;
using NetCommerce.Domain.Shared;
using NetCommerce.Integration.Tests.Fixtures;
using NetCommerce.Kernel.Application;
using NetCommerce.Kernel.Core.Domain;
using NetCommerce.Kernel.Core.Results;
using NetCommerce.Ordering.Application.Orders.Commands;
using NetCommerce.Ordering.Application.Orders.Queries;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Payments.Domain.Transactions;
using Shouldly;
using Wolverine;

namespace NetCommerce.Integration.Tests.Ordering;

/// <summary>
///     The shop's daily work on orders: find them, ship them by hand, deliver them and
///     refund returns.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
[Trait("Category", "RequiresDocker")]
public sealed class ShopOrderWorkTests(IntegrationTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Fact]
    public async Task PaidOrder_ShippedByHandThenDelivered_ShouldKeepCarrierAndTracking()
    {
        var order = await SeedPaidOrderAsync("Nino Beridze");

        (await InvokeAsync(new ShipOrderManuallyCommand(order.Id, " GP123 ", "Georgian Post"))).IsSuccess.ShouldBeTrue();
        (await InvokeAsync(new ShipOrderManuallyCommand(order.Id, "OTHER", "DHL"))).IsSuccess.ShouldBeFalse();
        (await InvokeAsync(new DeliverOrderCommand(order.Id))).IsSuccess.ShouldBeTrue();

        var read = await QueryAsync<AdminOrderDetailsDto>(new GetShopOrderQuery(order.Id));
        read.Order.Status.ShouldBe(OrderStatus.Delivered);
        read.Order.Carrier.ShouldBe("Georgian Post");
        read.Order.TrackingNumber.ShouldBe("GP123");
        read.ShippingAddress.City.ShouldBe("Tbilisi");
        read.CustomerName.ShouldBe("Nino Beridze");
    }

    [Theory]
    [InlineData("", "DHL")]
    [InlineData("123", " ")]
    public async Task ShippingWithoutCarrierOrTracking_ShouldBeRefused(string tracking, string carrier)
    {
        var order = await SeedPaidOrderAsync();

        (await InvokeAsync(new ShipOrderManuallyCommand(order.Id, tracking, carrier))).IsSuccess.ShouldBeFalse();

        (await ReloadAsync(order.Id)).Status.ShouldBe(OrderStatus.Paid);
    }

    [Fact]
    public async Task CourierLabelArrivingAfterManualShipping_ShouldNotReplaceTheTrackingNumber()
    {
        var order = await SeedPaidOrderAsync();
        await InvokeAsync(new ShipOrderManuallyCommand(order.Id, "BY-HAND", "Georgian Post"));

        (await InvokeAsync(new ShipOrderCommand(order.Id, "LATE-LABEL", "DHL"))).IsSuccess.ShouldBeFalse();

        (await ReloadAsync(order.Id)).TrackingNumber.ShouldBe("BY-HAND");
    }

    [Fact]
    public async Task ReturnedOrder_ShouldBeRefundedOnce()
    {
        var order = await SeedPaidOrderAsync();
        await InvokeAsync(new ShipOrderManuallyCommand(order.Id, "GP1", "Georgian Post"));
        var refund = new RefundReturnedOrderCommand(order.Id, "Wrong size", Restock: false);

        (await InvokeAsync(refund)).IsSuccess.ShouldBeTrue();
        (await InvokeAsync(refund)).IsSuccess.ShouldBeTrue();

        (await ReloadAsync(order.Id)).RefundedAt.ShouldNotBeNull();
        await using var payments = Fixture.CreatePaymentsDbContext();
        (await payments.Transactions.SingleAsync(t => t.OrderId == order.Id)).Status.ShouldBe(PaymentStatus.Refunded);
    }

    [Fact]
    public async Task UnshippedOrder_ShouldNotBeRefundedAsReturn()
    {
        var order = await SeedPaidOrderAsync();

        (await InvokeAsync(new RefundReturnedOrderCommand(order.Id, "Changed mind", false))).IsSuccess.ShouldBeFalse();

        await using var payments = Fixture.CreatePaymentsDbContext();
        (await payments.Transactions.SingleAsync(t => t.OrderId == order.Id)).Status.ShouldBe(PaymentStatus.Completed);
    }

    [Fact]
    public async Task PaidOrder_CancelledByStaff_ShouldRefundTheCustomer()
    {
        var order = await SeedPaidOrderAsync();

        (await InvokeAsync(new CancelOrderCommand(order.Id, "Out of stock"))).IsSuccess.ShouldBeTrue();

        (await ReloadAsync(order.Id)).Status.ShouldBe(OrderStatus.Cancelled);
        // The refund runs as a follow-up message.
        var deadline = DateTime.UtcNow.AddSeconds(20);
        PaymentStatus status;
        do
        {
            await Task.Delay(200);
            await using var payments = Fixture.CreatePaymentsDbContext();
            status = (await payments.Transactions.SingleAsync(t => t.OrderId == order.Id)).Status;
        } while (status != PaymentStatus.Refunded && DateTime.UtcNow < deadline);

        status.ShouldBe(PaymentStatus.Refunded);
    }

    [Fact]
    public async Task OrderList_ShouldFilterByStatusAndFindCustomerInAnyCase()
    {
        var name = $"Finder {Guid.NewGuid():N}";
        var order = await SeedPaidOrderAsync(name);

        var found = await QueryAsync<PagedResult<OrderSummaryDto>>(
            new GetShopOrdersQuery(OrderStatus.Paid, name.ToUpperInvariant()));
        found.Items.ShouldHaveSingleItem().Id.ShouldBe(order.Id);

        var shipped = await QueryAsync<PagedResult<OrderSummaryDto>>(
            new GetShopOrdersQuery(OrderStatus.Shipped, name));
        shipped.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task ProductSearch_ShouldIgnoreCaseAndShowDraftsOnlyToStaff()
    {
        var word = $"walnut{Guid.NewGuid():N}";
        await using (var db = Fixture.CreateCatalogDbContext())
        {
            var category = Category.Create($"Desks {word}", "Desks");
            db.Categories.Add(category);
            var published = Product.Create($"{word.ToUpperInvariant()} Desk", "Desk", $"P-{word}"[..30], Money.Create(10m, "GEL"), category.Id);
            published.Publish();
            var draft = Product.Create($"{word} Chair", "Chair", $"D-{word}"[..30], Money.Create(10m, "GEL"), category.Id);
            ((IHasDomainEvents)published).ClearDomainEvents();
            ((IHasDomainEvents)draft).ClearDomainEvents();
            db.Products.AddRange(published, draft);
            await db.SaveChangesAsync();
        }

        var shoppers = await QueryAsync<PagedResult<ProductListItemDto>>(new SearchProductsQuery(word, null, null, null));
        shoppers.Items.ShouldHaveSingleItem().Status.ShouldBe("Published");

        var staff = await QueryAsync<PagedResult<ProductListItemDto>>(
            new SearchProductsQuery(word, null, null, null, IncludeUnpublished: true));
        staff.TotalCount.ShouldBe(2);
    }

    private async Task<Order> SeedPaidOrderAsync(string customerName = "Test Customer")
    {
        var paymentId = $"pi_{Guid.NewGuid():N}";
        var address = ShippingAddress.Create(customerName, "1 Rustaveli Ave", "Tbilisi", "Tbilisi", "GE", "0108", "+995555112233");
        var order = Order.Create(Guid.NewGuid(), address, $"shop-{Guid.NewGuid():N}");
        order.AddItem(Guid.NewGuid(), "Keyboard", Money.Create(50m, "GEL"), 2, 1.2m, PriceBreakdown.CreateSimple(50m), "SKU-SHOP");
        order.SetCustomerContact("customer@example.com", customerName);
        order.ConfirmGracePeriod();
        order.MarkAsPaid(paymentId);
        ((IHasDomainEvents)order).ClearDomainEvents();

        var payment = PaymentTransaction.Create(order.Id, order.TotalAmount, PaymentProvider.Stripe, $"key-{order.Id:N}");
        payment.MarkAsCompleted(paymentId);
        ((IHasDomainEvents)payment).ClearDomainEvents();

        await using var ordering = Fixture.CreateOrderingDbContext();
        ordering.Orders.Add(order);
        await ordering.SaveChangesAsync();

        await using var payments = Fixture.CreatePaymentsDbContext();
        payments.Transactions.Add(payment);
        await payments.SaveChangesAsync();

        return order;
    }

    private async Task<Result> InvokeAsync(object command)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result>(command);
    }

    private async Task<T> QueryAsync<T>(object query)
    {
        using var scope = Fixture.Host.Services.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<IMessageBus>().InvokeAsync<Result<T>>(query);
        result.IsSuccess.ShouldBeTrue();
        return result.Value!;
    }

    private async Task<Order> ReloadAsync(Guid orderId)
    {
        await using var db = Fixture.CreateOrderingDbContext();
        return await db.Orders.AsNoTracking().SingleAsync(o => o.Id == orderId);
    }
}

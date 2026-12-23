#nullable enable
#region

using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Kernel.Application;
using NetCommerce.Ordering.Domain.Orders;
using NetCommerce.Ordering.Infrastructure.Persistence;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NetCommerce.Kernel.Application.Notifications;
using NetCommerce.Domain.Shared;
using NetCommerce.Domain.Shared.Events;
using NSubstitute.ExceptionExtensions;

#endregion

namespace NetCommerce.Domain.Tests.Ordering;

/// <summary>
///     Tests for OrderNotificationHandler following 2025 best practices.
///     Ensures email notifications are sent reliably via the Event-Driven Notification Sidecar pattern.
/// </summary>
public sealed class OrderNotificationHandlerTests : IDisposable
{
    private static readonly SellerOptions Seller = new()
    {
        LegalName = "შპს მაღაზია",
        IdentificationNumber = "404000000",
        Address = "თბილისი, რუსთაველის 1",
        Email = "help@shop.test",
        Phone = "+995 555 00 00 00",
        WebsiteUrl = "https://shop.test/"
    };

    private readonly SqliteConnection _connection = new("Filename=:memory:");
    private readonly OrderingDbContext _db;
    private readonly InMemoryEmailProvider _emails = new(Substitute.For<ILogger<InMemoryEmailProvider>>());

    /// <summary>SQLite cannot generate PostgreSQL xmin; demote Version.</summary>
    private sealed class TestOrderingDbContext(DbContextOptions<OrderingDbContext> options, ITenantContext tenantContext)
        : OrderingDbContext(options, tenantContext)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.Entity<Order>()
                .Property(o => o.Version)
                .IsConcurrencyToken(false)
                .ValueGeneratedNever()
                .HasDefaultValue(0u);
        }
    }

    public OrderNotificationHandlerTests()
    {
        _connection.Open();
        _db = new TestOrderingDbContext(
            new DbContextOptionsBuilder<OrderingDbContext>().UseSqlite(_connection).Options,
            Substitute.For<ITenantContext>());
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private OrderNotificationHandler Handler(IEmailProvider? emails = null, ILogger<OrderNotificationHandler>? logger = null) =>
        new(_db, emails ?? _emails, new SimpleTemplateEngine(), Options.Create(Seller),
            logger ?? Substitute.For<ILogger<OrderNotificationHandler>>());

    /// <summary>Two lamps of 50 GEL and delivery for 5 GEL.</summary>
    private async Task<OrderPlacedIntegrationEvent> PlaceAsync(
        string language = "ka", bool vat = false, string email = "nino@test.com", string title = "ნათურა", string name = "ნინო")
    {
        var order = Order.Create(
            Guid.NewGuid(),
            ShippingAddress.Create("ნინო ბერიძე", "რუსთაველის 1", "თბილისი", "", "GE", "0108", "555000000"),
            Guid.NewGuid().ToString());
        order.AddItem(Guid.NewGuid(), title, Money.Create(50m, "GEL"), 2, 1m,
            PriceBreakdown.CreateFromLineTotals(50m, 2, 0, vat ? 15.25m : 0m, vat ? 0.18m : 0m, vat ? "VAT" : "None", "GEL", taxIncluded: true));
        order.SetShippingCost(Money.Create(5m, "GEL"), vat ? 0.76m : 0m);
        order.SetLanguage(language);
        _db.Orders.Add(order);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return new OrderPlacedIntegrationEvent(order.Id, order.OrderNumber, email, name, order.TotalAmount, order.Language);
    }

    private async Task<string> SendAsync(OrderPlacedIntegrationEvent placed)
    {
        await Handler().Handle(placed, CancellationToken.None);
        return WebUtility.HtmlDecode(_emails.GetSentEmails().ShouldHaveSingleItem().HtmlBody);
    }

    [Fact]
    public async Task Confirmation_ShouldHoldTheWholeContract()
    {
        var placed = await PlaceAsync("en", title: "Lamp", name: "Nino");

        var html = await SendAsync(placed);

        var email = _emails.GetSentEmails().First();
        email.To.ShouldBe("nino@test.com");
        email.Subject.ShouldBe($"Order received - {placed.OrderNumber}");
        foreach (var part in new[]
                 {
                     "Nino", placed.OrderNumber, "Lamp × 2", "100.00 GEL", "5.00 GEL", "105.00 GEL", "რუსთაველის 1",
                     Seller.LegalName, Seller.IdentificationNumber, Seller.Address, Seller.Email, Seller.Phone,
                     "14 calendar days", "Withdrawal form", "https://shop.test/legal/terms"
                 })
            html.ShouldContain(part);
    }

    [Theory]
    [InlineData("ka", "დღგ")]
    [InlineData("en", "VAT")]
    public async Task Confirmation_ShouldMentionVat_OnlyWhenTheOrderCarriesIt(string language, string vat)
    {
        (await SendAsync(await PlaceAsync(language))).ShouldNotContain(vat);
        _emails.Clear();

        var html = await SendAsync(await PlaceAsync(language, vat: true));
        html.ShouldContain(vat);
        html.ShouldContain("16.01 GEL");
    }

    [Fact]
    public async Task Confirmation_ShouldBeInGeorgian_UnlessTheCustomerChoseEnglish()
    {
        var placed = await PlaceAsync();

        var html = await SendAsync(placed);

        _emails.GetSentEmails().First().Subject.ShouldBe($"შეკვეთა მიღებულია: {placed.OrderNumber}");
        html.ShouldContain("<html lang=\"ka\">");
        html.ShouldContain("გმადლობთ შეკვეთისთვის, ნინო!");
        var text = Regex.Replace(html, "<[^>]*>", " ")
            .Replace(placed.OrderNumber, "").Replace(Seller.Email, "").Replace("GEL", "").Replace("GE", "").Replace("NetCommerce", "");
        text.ShouldNotMatch("[A-Za-z]");
    }

    [Fact]
    public async Task Confirmation_ShouldEncodeWhatPeopleTyped()
    {
        await Handler().Handle(
            await PlaceAsync(name: "<a href=\"https://evil.example\">click</a>", title: "<script>alert(1)</script>"),
            CancellationToken.None);

        var html = _emails.GetSentEmails().ShouldHaveSingleItem().HtmlBody;
        html.ShouldNotContain("evil.example\"");
        html.ShouldNotContain("<script>");
    }

    [Fact]
    public async Task Handle_EmailProviderThrows_ShouldLogErrorAndRethrow()
    {
        var emailProvider = Substitute.For<IEmailProvider>();
        emailProvider.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("SendGrid API failure"));
        var logger = Substitute.For<ILogger<OrderNotificationHandler>>();
        var placed = await PlaceAsync();

        await Should.ThrowAsync<InvalidOperationException>(() =>
            Handler(emailProvider, logger).Handle(placed, CancellationToken.None));

        logger.Received(1).Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o != null && o.ToString()!.Contains("Failed to send order confirmation email")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Handle_MissingCustomerEmail_ShouldSkipSend()
    {
        // The API takes the address from the verified identity token; a token
        // without one yields an empty address. Sending to "" only dead-letters
        // the message, so the handler skips it instead.
        await Handler().Handle(await PlaceAsync(email: ""), CancellationToken.None);

        _emails.GetSentEmails().ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Production", true)]
    [InlineData("Development", false)]
    public void SellerDetails_ShouldBeRequiredInProduction(string environment, bool refused)
    {
        var host = Substitute.For<IHostEnvironment>();
        host.EnvironmentName.Returns(environment);
        var validator = new SellerOptionsValidator(host);

        validator.Validate(null, new SellerOptions()).Failed.ShouldBe(refused);
        validator.Validate(null, Seller).Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(OrderEmailKind.PaymentConfirmed, "Payment received")]
    [InlineData(OrderEmailKind.Shipped, "has shipped")]
    [InlineData(OrderEmailKind.Delivered, "was delivered")]
    [InlineData(OrderEmailKind.Cancelled, "cancelled")]
    [InlineData(OrderEmailKind.Refunded, "refunded")]
    public async Task LifecycleTemplate_ShouldRenderEachKind(OrderEmailKind kind, string subjectFragment)
    {
        var model = new OrderEmailModel(kind, Guid.NewGuid(), "ORD-9", "Nino <b>", 25m, "GEL", "TRK<script>", "en");

        var html = await new SimpleTemplateEngine().RenderAsync(OrderEmailModel.TemplateName, model);

        model.Subject.ShouldContain(subjectFragment);
        html.ShouldContain("ORD-9");
        html.ShouldNotContain("<script>");
        html.ShouldNotContain("Nino <b>");
    }

    [Theory]
    [InlineData(OrderEmailKind.PaymentConfirmed)]
    [InlineData(OrderEmailKind.Shipped)]
    [InlineData(OrderEmailKind.Delivered)]
    [InlineData(OrderEmailKind.Cancelled)]
    [InlineData(OrderEmailKind.Refunded)]
    public async Task LifecycleTemplate_ShouldHaveNoEnglishInGeorgian(OrderEmailKind kind)
    {
        var model = new OrderEmailModel(kind, Guid.NewGuid(), "ORD-9", "", 25m, "GEL", null, "ka");

        var html = await new SimpleTemplateEngine().RenderAsync(OrderEmailModel.TemplateName, model);

        var text = System.Text.RegularExpressions.Regex.Replace(System.Net.WebUtility.HtmlDecode(html), "<[^>]*>", " ")
            .Replace("ORD-9", "").Replace("GEL", "").Replace("NetCommerce", "");
        text.ShouldNotMatch("[A-Za-z]");
        model.Subject.Replace("ORD-9", "").ShouldNotMatch("[A-Za-z]");
    }
}

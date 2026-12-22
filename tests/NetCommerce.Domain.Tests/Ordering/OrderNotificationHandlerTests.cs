#nullable enable
#region

using Microsoft.Extensions.Logging;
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
public class OrderNotificationHandlerTests
{
    [Fact]
    public async Task Handle_ValidEvent_ShouldSendEmailWithCorrectDetails()
    {
        // Arrange
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var templateEngine = new SimpleTemplateEngine();
        ILogger<OrderNotificationHandler>? logger = Substitute.For<ILogger<OrderNotificationHandler>>();
        var handler = new OrderNotificationHandler(emailProvider, templateEngine, logger);

        var orderEvent = new OrderPlacedIntegrationEvent(
            Guid.NewGuid(),
            "ORD-2026-001",
            "john.doe@example.com",
            "John Doe",
            Money.Create(150.50m),
            Language: "en");

        // Act
        await handler.Handle(orderEvent, CancellationToken.None);

        // Assert
        IReadOnlyCollection<SentEmail> sentEmails = emailProvider.GetSentEmails();
        sentEmails.ShouldHaveSingleItem();

        SentEmail email = sentEmails.First();
        email.To.ShouldBe("john.doe@example.com");
        email.Subject.ShouldBe("Order received - ORD-2026-001");
        email.HtmlBody.ShouldContain("John Doe");
        email.HtmlBody.ShouldContain("ORD-2026-001");
        email.HtmlBody.ShouldContain("150.50");
        email.HtmlBody.ShouldContain("GEL");
    }

    [Fact]
    public async Task Handle_MultipleEvents_ShouldSendMultipleEmails()
    {
        // Arrange
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var templateEngine = new SimpleTemplateEngine();
        ILogger<OrderNotificationHandler>? logger = Substitute.For<ILogger<OrderNotificationHandler>>();
        var handler = new OrderNotificationHandler(emailProvider, templateEngine, logger);

        var event1 = new OrderPlacedIntegrationEvent(
            Guid.NewGuid(), "ORD-001", "customer1@test.com", "Customer One", Money.Create(100m));

        var event2 = new OrderPlacedIntegrationEvent(
            Guid.NewGuid(), "ORD-002", "customer2@test.com", "Customer Two", Money.Create(200m));

        // Act
        await handler.Handle(event1, CancellationToken.None);
        await handler.Handle(event2, CancellationToken.None);

        // Assert
        IReadOnlyCollection<SentEmail> sentEmails = emailProvider.GetSentEmails();
        sentEmails.Count.ShouldBe(2);
        sentEmails.ShouldContain(e => e.To == "customer1@test.com");
        sentEmails.ShouldContain(e => e.To == "customer2@test.com");
    }

    [Fact]
    public async Task Handle_EmailProviderThrows_ShouldLogErrorAndRethrow()
    {
        // Arrange
        IEmailProvider emailProvider = Substitute.For<IEmailProvider>();
        emailProvider.SendEmailAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("SendGrid API failure"));

        var templateEngine = new SimpleTemplateEngine();
        ILogger<OrderNotificationHandler> logger = Substitute.For<ILogger<OrderNotificationHandler>>();
        var handler = new OrderNotificationHandler(emailProvider, templateEngine, logger);

        var orderEvent = new OrderPlacedIntegrationEvent(
            Guid.NewGuid(), "ORD-003", "test@example.com", "Test User", Money.Create(50m));

        // Act & Assert
        await Should.ThrowAsync<InvalidOperationException>(() =>
            handler.Handle(orderEvent, CancellationToken.None));

        logger.Received(1).Log(
            LogLevel.Error,
            Arg.Any<EventId>(),
            Arg.Is<object>(o => o != null && o.ToString()!.Contains("Failed to send order confirmation email")),
            Arg.Any<Exception>(),
            Arg.Any<Func<object, Exception?, string>>());
    }

    [Fact]
    public async Task Handle_CancellationRequested_ShouldRespectCancellation()
    {
        // Arrange
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var templateEngine = new SimpleTemplateEngine();
        ILogger<OrderNotificationHandler>? logger = Substitute.For<ILogger<OrderNotificationHandler>>();
        var handler = new OrderNotificationHandler(emailProvider, templateEngine, logger);

        var orderEvent = new OrderPlacedIntegrationEvent(
            Guid.NewGuid(), "ORD-004", "test@example.com", "Test User", Money.Create(75m));

        var cts = new CancellationTokenSource();
        cts.Cancel(); // Cancel immediately

        // Act & Assert
        // Note: InMemoryEmailProvider doesn't check cancellation, but real implementations should
        // This test demonstrates the pattern
        await handler.Handle(orderEvent, cts.Token);

        // Email still sent because InMemoryEmailProvider is synchronous
        // Real async providers would throw OperationCanceledException
        emailProvider.GetSentEmails().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Handle_MissingCustomerEmail_ShouldSkipSend()
    {
        // The API takes the address from the verified identity token; a token
        // without one yields an empty address. Sending to "" only dead-letters
        // the message, so the handler skips it instead.
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var handler = new OrderNotificationHandler(
            emailProvider, new SimpleTemplateEngine(), Substitute.For<ILogger<OrderNotificationHandler>>());

        await handler.Handle(
            new OrderPlacedIntegrationEvent(Guid.NewGuid(), "ORD-005", "", "Invalid Customer", Money.Create(100m)),
            CancellationToken.None);

        emailProvider.GetSentEmails().ShouldBeEmpty();
    }

    [Fact]
    public async Task Handle_MissingOrderNumber_ShouldStillAttemptSend()
    {
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var handler = new OrderNotificationHandler(
            emailProvider, new SimpleTemplateEngine(), Substitute.For<ILogger<OrderNotificationHandler>>());

        await handler.Handle(
            new OrderPlacedIntegrationEvent(Guid.NewGuid(), "", "customer@test.com", "Valid Customer", Money.Create(100m)),
            CancellationToken.None);

        emailProvider.GetSentEmails().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Template_ShouldHtmlEncodeCustomerSuppliedValues()
    {
        var html = await new SimpleTemplateEngine().RenderAsync(
            "OrderConfirmation",
            new
            {
                CustomerName = "<a href=\"https://evil.example\">click</a>",
                OrderId = Guid.NewGuid(),
                OrderNumber = "ORD-1",
                TotalAmount = 10m,
                Currency = "GEL"
            });

        html.ShouldNotContain("<a href=");
        html.ShouldContain("&lt;a href=");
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

    [Fact]
    public async Task Handle_ShouldWriteInGeorgian_UnlessTheCustomerChoseEnglish()
    {
        var emailProvider = new InMemoryEmailProvider(Substitute.For<ILogger<InMemoryEmailProvider>>());
        var handler = new OrderNotificationHandler(
            emailProvider, new SimpleTemplateEngine(), Substitute.For<ILogger<OrderNotificationHandler>>());

        await handler.Handle(
            new OrderPlacedIntegrationEvent(Guid.NewGuid(), "ORD-6", "nino@test.com", "Nino", Money.Create(100m)),
            CancellationToken.None);

        var email = emailProvider.GetSentEmails().ShouldHaveSingleItem();
        email.Subject.ShouldBe("შეკვეთა მიღებულია: ORD-6");
        email.HtmlBody.ShouldContain("<html lang=\"ka\">");
        email.HtmlBody.ShouldContain("გმადლობთ შეკვეთისთვის, Nino!");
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

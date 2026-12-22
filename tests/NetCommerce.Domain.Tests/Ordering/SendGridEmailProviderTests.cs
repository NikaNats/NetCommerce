#nullable enable
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Ordering.Infrastructure.Notifications;
using NSubstitute;

namespace NetCommerce.Domain.Tests.Ordering;

public sealed class SendGridEmailProviderTests
{
    private const string Buyer = "buyer@example.com";

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task Log_NeverHoldsTheBuyersAddress(HttpStatusCode answer)
    {
        using var handler = new Answer(answer);
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://sendgrid.test/") };
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient("SendGrid").Returns(client);
        var logger = new ListLogger();
        var provider = new SendGridEmailProvider(factory, Options.Create(new EmailProviderOptions()), logger);

        await Record.ExceptionAsync(() => provider.SendEmailAsync(Buyer, "Order 1", "<p/>"));

        var line = Assert.Single(logger.Lines);
        Assert.DoesNotContain(Buyer, line, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class Answer(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent($"bad address {Buyer}") });
    }

    private sealed class ListLogger : ILogger<SendGridEmailProvider>
    {
        public List<string> Lines { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Lines.Add(formatter(state, exception));
    }
}

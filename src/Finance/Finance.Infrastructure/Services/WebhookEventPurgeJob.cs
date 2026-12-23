#nullable enable
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetCommerce.Finance.Domain.Webhooks;

namespace NetCommerce.Finance.Infrastructure.Services;

/// <summary>
///     Deletes old rows of the webhook duplicate check once a day, or the table grows forever.
/// </summary>
public sealed class WebhookEventPurgeJob(
    IServiceScopeFactory scopeFactory,
    IHostEnvironment environment,
    ILogger<WebhookEventPurgeJob> logger) : BackgroundService
{
    /// <summary>
    ///     Far longer than the provider can repeat an event: Stripe retries for 3 days, and an event
    ///     can be sent again by hand for 30.
    /// </summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing"))
            return;

        try
        {
            // Let the host finish starting.
            await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken);

            using var timer = new PeriodicTimer(Interval);
            do
            {
                await PurgeAsync(stoppingToken);
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private async Task PurgeAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IWebhookEventStore>()
                .PurgeOldEventsAsync(Retention, cancellationToken);
        }
#pragma warning disable CA1031 // Housekeeping must not stop the host; the next day tries again
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Could not purge old webhook events");
        }
#pragma warning restore CA1031
    }
}

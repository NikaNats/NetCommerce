using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetCommerce.Ordering.Application.Orders.Commands;
using Wolverine;

namespace NetCommerce.Ordering.Infrastructure.BackgroundJobs;

/// <summary>
///     Asks once a day for personal data past its retention period to be erased. The work is done
///     by <see cref="Handlers.EraseExpiredPersonalDataHandler"/>; doing it twice changes nothing,
///     so every replica may ask.
/// </summary>
public sealed class PersonalDataRetentionService(
    IServiceScopeFactory scopeFactory,
    ILogger<PersonalDataRetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        try
        {
            // Let the application finish starting first.
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            do
            {
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IMessageBus>()
                        .PublishAsync(new EraseExpiredPersonalDataCommand());
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Could not start the erasure of expired personal data. Trying again tomorrow.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }
}

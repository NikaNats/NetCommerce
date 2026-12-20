using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NetCommerce.Domain.Shared.Events;
using NetCommerce.Shipping.Application.Repositories;
using NetCommerce.Shipping.Infrastructure.Adapters;
using Wolverine;

namespace NetCommerce.Shipping.Infrastructure.BackgroundJobs;

/// <summary>
///     Periodically asks couriers where open shipments are. Each shipment is
///     polled through a Wolverine command so the status change and the
///     resulting delivery event commit together through the outbox.
/// </summary>
public sealed class ShipmentTrackingJob : BackgroundService
{
    private const int BatchSize = 200;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CourierOptions _options;
    private readonly ILogger<ShipmentTrackingJob> _logger;

    public ShipmentTrackingJob(
        IServiceScopeFactory scopeFactory,
        IOptions<CourierOptions> options,
        ILogger<ShipmentTrackingJob> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _options.TrackingPollMinutes));
        _logger.LogInformation("Shipment tracking job started; polling every {Interval}.", interval);

        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);

            using var timer = new PeriodicTimer(interval);
            do
            {
                try
                {
                    await PollOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Shipment tracking poll failed.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IShipmentRepository>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // Labels younger than 30 minutes cannot have a courier scan yet.
        var shipments = await repository.GetShipmentsNeedingTrackingUpdateAsync(
            TimeSpan.FromMinutes(30), BatchSize, cancellationToken);

        foreach (var shipment in shipments)
            await bus.PublishAsync(new RefreshShipmentTrackingCommand(shipment.Id));

        if (shipments.Count > 0)
            _logger.LogInformation("Queued tracking refresh for {Count} shipments.", shipments.Count);
    }
}

using Infrastructure;

namespace LudenWebAPI;

public sealed class StorePaymentWorker(
    StoreOrders orders, IConfiguration configuration, ILogger<StorePaymentWorker> logger) : BackgroundService
{
    private readonly string? outcome = configuration["DemoPayment:Outcome"];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                foreach (var id in await orders.ProcessingAsync())
                    await orders.ResolvePaymentAsync(id, bill => outcome switch
                    {
                        "decline" => false,
                        "decline-first" => bill.AttemptCount > 1,
                        _ => true
                    });
            }
            catch (Exception error)
            {
                logger.LogError(error, "Could not resolve local demo payments.");
            }
        }
    }
}

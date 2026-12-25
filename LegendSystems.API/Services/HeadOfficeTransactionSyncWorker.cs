namespace LegendSystems.API.Services;

/// <summary>Runs periodic HO imports. If disabled, it exits without touching MySQL.</summary>
public sealed class HeadOfficeTransactionSyncWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<HeadOfficeTransactionSyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("HeadOfficeSync:Enabled")) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var sync = scope.ServiceProvider.GetRequiredService<HeadOfficeTransactionSyncService>();
                var result = await sync.RunCycleAsync(stoppingToken);
                if (result.Transferred > 0 || result.Failed > 0)
                    logger.LogInformation("HO sync: {Sources} sources, {Transferred} transferred, {Failed} failed.",
                        result.Sources, result.Transferred, result.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "HO synchronization cycle failed."); }
            try { await Task.Delay(TimeSpan.FromSeconds(60), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}

using Factory.Module.Execution.Contracts;
using Factory.Module.Workflow.Contracts;

namespace Factory.Api;

internal sealed class CliRecoveryWorker(IServiceScopeFactory scopes, ILogger<CliRecoveryWorker> logger, Guid? repairTask)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scan = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (scan)
                {
                    await scope.ServiceProvider.GetRequiredService<ICliRehearsal>().RecoverPendingAsync(stoppingToken);
                    scan = false;
                }
                if (repairTask == null)
                    return;
                await scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>()
                    .RunLocalRepairAsync(repairTask.Value, stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // A failed poll may have left a live process. Recover its claim before trying more work.
                scan = true;
                logger.LogError("CLI recovery or repair failed ({ErrorType}). Will retry.", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}

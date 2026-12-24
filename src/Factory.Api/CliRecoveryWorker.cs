using Factory.Module.Execution.Contracts;

namespace Factory.Api;

// A startup scan only. Launch is an explicit action in the offline harness.
internal sealed class CliRecoveryWorker(IServiceScopeFactory scopes, ILogger<CliRecoveryWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ICliRehearsal>().RecoverPendingAsync(stoppingToken);
                return;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("CLI recovery failed ({ErrorType}). Will retry.", error.GetType().Name);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }
    }
}

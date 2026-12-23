using Factory.Module.Execution.Contracts;
using Factory.Module.Workflow.Contracts;

namespace Factory.Api;

internal sealed class MockExecutionWorker(IServiceScopeFactory scopes, ILogger<MockExecutionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IContinuationDispatcher>().DispatchPendingAsync(stoppingToken);
                await scope.ServiceProvider.GetRequiredService<IMockAttemptProcessor>().RunPendingAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Mock execution poll failed ({ErrorType}). Will retry.", error.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}

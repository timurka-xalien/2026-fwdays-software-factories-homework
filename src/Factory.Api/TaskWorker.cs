using Factory.Module.Workflow.Contracts;

namespace Factory.Api;

// Moves tasks on. Everything it does is recorded first, so a restarted controller carries on.
internal sealed class TaskWorker(IServiceScopeFactory scopes, ILogger<TaskWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IFactoryTasks>().AdvanceAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Moving tasks on failed ({ErrorType}). Will retry.", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
    }
}

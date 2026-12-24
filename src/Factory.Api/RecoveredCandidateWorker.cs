using Factory.Module.Workflow.Contracts;

namespace Factory.Api;

// Keep polling independently. An interrupted outcome can arrive after the startup scan has finished.
internal sealed class RecoveredCandidateWorker(IServiceScopeFactory scopes, ILogger<RecoveredCandidateWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ICandidateReview>().CheckRecoveredAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Candidate recovery poll failed ({ErrorType}). Will retry.", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }
}

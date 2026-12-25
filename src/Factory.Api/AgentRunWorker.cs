using Factory.Module.Execution.Contracts;

namespace Factory.Api;

// Follows every unfinished run, including those a previous controller left behind: it enforces their time
// limits and stop requests and records how they end. It starts no agent.
internal sealed class AgentRunWorker(IServiceScopeFactory scopes, ILogger<AgentRunWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var following = new Dictionary<Guid, Task>();
        await using (var scope = scopes.CreateAsyncScope())
            if (scope.ServiceProvider.GetRequiredService<IAgentRuns>().RestartWarning is { } warning)
                logger.LogWarning("{Warning}", warning);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var done in following.Where(f => f.Value.IsCompleted).Select(f => f.Key).ToArray())
                    following.Remove(done);
                await using var scope = scopes.CreateAsyncScope();
                foreach (var runId in await scope.ServiceProvider.GetRequiredService<IAgentRuns>()
                             .ListActiveAsync(stoppingToken))
                    if (!following.ContainsKey(runId))
                        following.Add(runId, FollowAsync(runId, stoppingToken));
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError("Listing agent runs failed ({ErrorType}). Will retry.", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task FollowAsync(Guid runId, CancellationToken token)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IAgentRuns>().FollowAsync(runId, token: token);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            // The next listing follows it again.
            logger.LogError("Following agent run {RunId} failed ({ErrorType}).", runId, error.GetType().Name);
        }
        catch (OperationCanceledException)
        {
            // The controller is stopping. The agent keeps running.
        }
    }
}

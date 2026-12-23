using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Factory.Module.Execution.Features.StartAttempt;

internal sealed class StartAttemptHandler(ExecutionDbContext db) : IAttemptRegistry
{
    public async Task<RegisteredAttempt?> FindAsync(Guid requestId, CancellationToken token) =>
        (await db.Attempts.AsNoTracking().SingleOrDefaultAsync(a => a.RequestId == requestId, token))?.ToContract();

    public async Task<RegisteredAttempt> RegisterAsync(AttemptRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.TaskId == Guid.Empty || request.ProjectId == Guid.Empty ||
            request.ConfigurationVersionId == Guid.Empty || request.Number <= 0 || !Enum.IsDefined(request.Subscription))
            throw new ArgumentException("Invalid attempt request.", nameof(request));

        var attempt = new RegisteredAttempt(Guid.CreateVersion7(), request);
        var claimed = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO execution.attempts (id, request_id, project_id, task_id, number, subscription, configuration_version_id)
            VALUES ({attempt.AttemptId}, {request.RequestId}, {request.ProjectId}, {request.TaskId},
                    {request.Number}, {request.Subscription.ToString()}, {request.ConfigurationVersionId})
            ON CONFLICT (request_id) DO NOTHING
            """, token);
        if (claimed == 0)
        {
            var existing = await FindAsync(request.RequestId, token);
            return existing?.Request == request ? existing
                : throw new InvalidOperationException("Request ID reused with different attempt details.");
        }

        return attempt;
    }
}

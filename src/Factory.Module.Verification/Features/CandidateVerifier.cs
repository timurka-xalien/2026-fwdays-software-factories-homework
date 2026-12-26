using System.ComponentModel;
using System.Security.Cryptography;
using System.Text.Json;
using Factory.Infrastructure.Local;
using Factory.Infrastructure.Messaging;
using Factory.Module.Verification.Contracts;
using Factory.Module.Verification.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static Factory.Infrastructure.Local.LocalRepository;

namespace Factory.Module.Verification.Features;

internal sealed class CandidateVerifier(VerificationDbContext db, IEnumerable<ISyntheticCheck> checks,
    ProjectCheck projectCheck, ILogger<CandidateVerifier> logger) : ICandidateVerifier
{
    private readonly Dictionary<CheckVersions, ISyntheticCheck> installed = checks.ToDictionary(check => check.Versions);

    public Task<VerificationReport?> FindAsync(Guid attemptId, CancellationToken token)
        => db.Reports.AsNoTracking().SingleOrDefaultAsync(r => r.AttemptId == attemptId, token);

    public Task<VerificationReport> VerifyAsync(LocalRepository repository, VerificationRequest request,
        CancellationToken token)
        => VerifyAsync(repository.Root, repository.Owner, repository, request, token);

    public Task<VerificationReport> VerifyCommitAsync(string repository, string dataDirectory,
        VerificationRequest request, CancellationToken token)
    {
        if (request.Commands == null)
            throw new InvalidOperationException("Only project commands judge a commit outside a task worktree.");
        return VerifyAsync(Path.GetFullPath(dataDirectory), repository, null, request, token);
    }

    // Checks and evidence go under root. The commit comes from source. A worktree check needs the checkout too.
    private async Task<VerificationReport> VerifyAsync(string root, string source, LocalRepository? repository,
        VerificationRequest request, CancellationToken token)
    {
        RequireCommitId(request.CandidateSha);
        if ((request.Commands != null) != (request.Versions == CheckVersions.ProjectCommandsV1))
            throw new InvalidOperationException("Project commands and their checker version go together.");
        ISyntheticCheck? check = null;
        if (request.Commands == null && !installed.TryGetValue(request.Versions, out check))
            throw new InvalidOperationException("No checker registered for the captured versions.");

        if (await FindAsync(request.AttemptId, token) is { } existing)
        {
            if (existing.ProjectId != request.ProjectId || existing.TaskId != request.TaskId ||
                existing.CandidateSha != request.CandidateSha || existing.ConfigurationVersionId != request.ConfigurationVersionId ||
                existing.RequirementsVersion != request.Versions.RequirementsVersion ||
                existing.CheckerVersion != request.Versions.CheckerVersion)
                throw new InvalidOperationException("Attempt already checked with different inputs.");
            return existing;
        }

        var id = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(root, "checks", id);
        var created = false;
        CheckResult result;
        try
        {
            if (request.Commands is { } commands)
            {
                // A separate clone: project commands leave packages and build output behind.
                result = (await projectCheck.RunAsync(source, request.CandidateSha, commands, directory,
                    token)).Result;
            }
            else
            {
                await GitAsync(source, token, "worktree", "add", "--detach", directory, request.CandidateSha);
                created = true;
                await RequireCleanCheckoutAsync(repository!, directory, request.CandidateSha, token);
                result = await check!.RunAsync(directory, token);
                await RequireCleanCheckoutAsync(repository!, directory, request.CandidateSha, token);
            }
        }
        catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException)
        {
            result = new(Verdict.Inconclusive, error.GetType().Name);
        }

        // Failed publication must leave the worktree available for investigation.
        var report = await SaveReportAsync(root, id, request, result, token);
        if (request.Commands != null)
            projectCheck.Remove(directory);
        if (created)
        {
            try
            {
                await RequireCleanCheckoutAsync(repository!, directory, request.CandidateSha, token);
                await GitAsync(source, token, "worktree", "remove", directory);
            }
            catch (Exception error) when (error is IOException or Win32Exception or TimeoutException or UnauthorizedAccessException)
            {
                logger.LogWarning("Retained verification worktree {CheckId} for manual inspection.", id);
            }
        }
        return report;
    }

    private static async Task RequireCleanCheckoutAsync(LocalRepository repository, string directory, string sha,
        CancellationToken token)
    {
        await repository.ValidateWorktreeAsync(directory, token);
        if (await GitAsync(directory, token, "rev-parse", "HEAD") != sha ||
            await GitAsync(directory, token, "rev-parse", "--abbrev-ref", "HEAD") != "HEAD" ||
            await GitAsync(directory, token, "status", "--porcelain", "--ignored") != "")
            throw new IOException("Unexpected verification checkout.");
    }

    private async Task<VerificationReport> SaveReportAsync(string root, string id,
        VerificationRequest request, CheckResult result, CancellationToken token)
    {
        var path = Path.Combine(root, "evidence", id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request, request.Versions.RequirementsVersion, request.Versions.CheckerVersion, result
        });
        await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(bytes, token);
            file.Flush(flushToDisk: true);
        }
        var report = new VerificationReport(request.AttemptId, request.ProjectId, request.TaskId,
            request.ConfigurationVersionId, request.CandidateSha, request.Versions.RequirementsVersion,
            request.Versions.CheckerVersion, result.Verdict, result.Reason, DateTimeOffset.UtcNow, path,
            Convert.ToHexString(SHA256.HashData(bytes)));
        try
        {
            db.Reports.Add(report);
            var context = new EventContext(request.ProjectId, request.TaskId, request.TaskId, request.AttemptId,
                request.AttemptId, request.ConfigurationVersionId);
            EventWriter.StageForPublication(db, new CandidateChecked(report.CandidateSha, report.RequirementsVersion,
                report.CheckerVersion, report.Verdict), context);
            await db.SaveChangesAsync(token);
            return report;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    public async Task<ProjectCommandResult?> ReadFailureAsync(VerificationReport report, CancellationToken token)
    {
        if (report.Verdict != Verdict.Failed || !await EvidenceIntactAsync(report, token))
            return null;
        await using var file = File.OpenRead(report.EvidencePath);
        using var evidence = await JsonDocument.ParseAsync(file, cancellationToken: token);
        var result = evidence.RootElement.GetProperty("result").Deserialize<CheckResult>();
        return result?.Steps?.LastOrDefault(step => !step.Succeeded);
    }

    public async Task<bool> EvidenceIntactAsync(VerificationReport report, CancellationToken token)
    {
        try
        {
            await using var file = File.OpenRead(report.EvidencePath);
            return Convert.ToHexString(await SHA256.HashDataAsync(file, token)) == report.EvidenceSha256;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

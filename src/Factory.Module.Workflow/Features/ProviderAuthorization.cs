using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;
using Factory.Module.Workflow.Contracts;
using Factory.Module.Workflow.Persistence;
using static Factory.Module.Workflow.Persistence.AuthorizationResult;

namespace Factory.Module.Workflow.Features;

internal sealed class ProviderAuthorization(WorkflowDbContext db, IProjectRegistry projects, IMockBillingProbe probe)
{
    // The dispatcher already owns the task lock. Only a new registration takes this path.
    internal async Task<Guid?> CheckRegistrationAsync(WorkflowTask task, Continuation work,
        VerificationProfile? requiredProfile, CancellationToken token)
    {
        var check = await CheckAsync(task, work, null, requiredProfile, token);
        work.DispatchVersionId = check.ConfigurationVersionId;
        var allowed = Route(check.Result) != null;
        work.DeniedBecause = allowed ? null : check.Result;
        return allowed ? check.ConfigurationVersionId : null;
    }

    private static MockBillingRoute? Route(AuthorizationResult result) => result switch
    {
        Subscription => MockBillingRoute.Subscription,
        ApiKey => MockBillingRoute.ApiKey,
        _ => null
    };

    internal async Task<MockBillingRoute?> CheckLaunchAsync(WorkflowTask task, Continuation work, Guid attemptId,
        VerificationProfile? requiredProfile, CancellationToken token)
        => Route((await CheckAsync(task, work, attemptId, requiredProfile, token)).Result);

    private async Task<AuthorizationCheck> CheckAsync(WorkflowTask task, Continuation work, Guid? attemptId,
        VerificationProfile? requiredProfile, CancellationToken token)
    {
        var current = await projects.GetCurrentAsync(task.ProjectId, token);
        var policyDenial = CheckPolicy(work, current?.Settings);
        AuthorizationResult result;
        if (policyDenial is { } denial)
            result = denial;
        else if (requiredProfile != null && requiredProfile != current!.Settings.Verification)
            result = VerificationMismatch;
        else
        {
            var evidence = await ReadCredentialsAsync(work.Subscription, token);
            result = CheckCredentials(work.Subscription, current!.Settings.Billing, evidence);
        }
        var check = new AuthorizationCheck
        {
            RequestId = work.RequestId, AttemptId = attemptId, ConfigurationVersionId = current?.VersionId,
            Subscription = work.Subscription, Result = result,
            Stage = attemptId == null ? AuthorizationStage.Registration : AuthorizationStage.Launch
        };
        db.AuthorizationChecks.Add(check);

        if (policyDenial != null)
            task.Status = WorkflowStatus.Blocked;
        else if (Route(result) == null)
        {
            var kind = result is ConflictingCredentials or WrongSubscription or LoginMismatch
                or MissingCredentials or VerificationMismatch
                ? QuestionKind.Configuration : QuestionKind.Authorization;
            task.Ask(kind, $"{Explain(result)} Recheck or stop this task?", work.Number - 1, check.Id);
        }
        return check;
    }

    private static AuthorizationResult? CheckPolicy(Continuation work, ProjectSettings? settings)
    {
        if (settings == null)
            return ProjectInactive;
        if (work.Number > settings.AttemptLimit)
            return AttemptLimit;
        if (settings.Billing is not (BillingMode.Subscription or BillingMode.Api))
            return UnsupportedBilling;
        if (work.Subscription != MockSubscription.Primary &&
            !(work.Subscription == MockSubscription.Secondary && settings.AllowSecondaryMockSubscription))
            return SubscriptionRevoked;
        return null;
    }

    private async Task<MockBillingEvidence?> ReadCredentialsAsync(MockSubscription selected, CancellationToken token)
    {
        try
        {
            return await probe.ReadAsync(selected, token);
        }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            // Provider errors may contain account details. Do not persist or log the exception text.
            return null;
        }
    }

    private static AuthorizationResult CheckCredentials(MockSubscription selected, BillingMode billing, MockBillingEvidence? evidence)
    {
        if (evidence == null)
            return Unknown;
        if (evidence.Subscription != selected)
            return WrongSubscription;

        // Inspect both configured methods before considering the effective login. Never apply precedence.
        switch (evidence.SubscriptionConfigured, evidence.ApiKeyConfigured)
        {
            case (true, true): return ConflictingCredentials;
            case (false, false): return MissingCredentials;
            case (null, _) or (_, null): return Unknown;
        }
        if (evidence.Login == MockLogin.Unknown)
            return Unknown;
        if (billing == BillingMode.Api)
            return evidence.ApiKeyConfigured == true && evidence.Login == MockLogin.ApiKey ? ApiKey : LoginMismatch;
        // The owner controls usage credits and automatic purchases on the provider account.
        return evidence.SubscriptionConfigured == true && evidence.Login == MockLogin.Subscription
            ? Subscription : LoginMismatch;
    }

    private static string Explain(AuthorizationResult result) => result switch
    {
        WrongSubscription => "The login information belongs to another provider slot.",
        ConflictingCredentials => "Configuration error. Both a subscription and an API key are configured. Keep only the selected method.",
        LoginMismatch => "The configured credentials or active login do not match the project's billing mode.",
        VerificationMismatch => "The synthetic writer requires the two-file .NET verification profile.",
        MissingCredentials => "No billing method is configured for this account.",
        _ => "The selected login could not be confirmed."
    };
}

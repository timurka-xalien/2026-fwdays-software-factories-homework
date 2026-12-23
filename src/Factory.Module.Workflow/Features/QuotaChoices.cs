using Factory.Module.Execution.Contracts;
using Factory.Module.Projects.Contracts;

namespace Factory.Module.Workflow.Features;

internal static class QuotaChoices
{
    internal static MockSubscription? Alternative(MockSubscription used, ProjectSettings settings)
    {
        if (settings.Billing != BillingMode.Subscription)
            return null;
        return used switch
        {
            MockSubscription.Primary when settings.AllowSecondaryMockSubscription => MockSubscription.Secondary,
            MockSubscription.Secondary => MockSubscription.Primary,
            _ => null
        };
    }
}

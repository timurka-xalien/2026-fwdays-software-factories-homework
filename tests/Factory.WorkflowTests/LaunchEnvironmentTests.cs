using Factory.Module.Execution.Contracts;
using Factory.Module.Execution.Features.Cli;
using Xunit;

namespace Factory.WorkflowTests;

public class LaunchEnvironmentTests
{
    [Theory]
    [InlineData(MockBillingRoute.Subscription, "Subscription")]
    [InlineData(MockBillingRoute.ApiKey, "ApiKey")]
    public void The_stand_in_receives_only_the_method_and_required_OS_variables(MockBillingRoute route, string method)
    {
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(new[] { $"FACTORY_MOCK_ROUTE={method}" }, LinuxSpawn.EnvironmentFor(route));
            return;
        }
        var block = WindowsAgent.EnvironmentBlock(route);
        Assert.Equal(new[]
        {
            $"FACTORY_MOCK_ROUTE={method}",
            $"SystemRoot={Environment.GetFolderPath(Environment.SpecialFolder.Windows)}",
            "", ""
        }, block.Split('\0'));
    }
}

using Factory.Module.Projects;
using Factory.Module.Projects.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Factory.ProjectsTests;

public class ValidationTests
{
    [Fact]
    public async Task Reject_invalid_settings_before_writing()
    {
        await using var provider = new ServiceCollection().AddProjects(null).BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRegistry>();
        await Assert.ThrowsAsync<ArgumentException>(() => projects.RegisterAsync(" ", new ProjectSettings(1)));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => projects.RegisterAsync("Mock", new ProjectSettings(0)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            projects.RegisterAsync("Mock", new ProjectSettings(1, (BillingMode)99)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            projects.RegisterAsync("Mock", new ProjectSettings(1, Verification: (VerificationProfile)99)));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            projects.UpdateSettingsAsync(Guid.NewGuid(), Guid.NewGuid(),
                new ProjectSettings(1, OnQuotaExhaustion: (QuotaPolicy)99)));
    }
}

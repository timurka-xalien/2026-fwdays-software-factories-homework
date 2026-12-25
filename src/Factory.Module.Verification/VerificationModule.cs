using Factory.Infrastructure.Persistence;
using Factory.Module.Verification.Contracts;
using Factory.Module.Verification.Features;
using Factory.Module.Verification.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Verification;

public static class VerificationModule
{
    public static IServiceCollection AddVerification(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<VerificationDbContext>(connectionString, VerificationDbContext.Schema)
            .AddSingleton<ISyntheticCheck, SyntheticCheck>()
            .AddSingleton<ProjectCheck>()
            .AddSingleton<ICommitCheck>(services => services.GetRequiredService<ProjectCheck>())
            .AddScoped<ICandidateVerifier, CandidateVerifier>();
}

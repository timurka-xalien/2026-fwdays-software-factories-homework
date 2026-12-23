using Factory.Infrastructure.Persistence;
using Factory.Module.Verification.Persistence;
using Microsoft.Extensions.DependencyInjection;

namespace Factory.Module.Verification;

public static class VerificationModule
{
    public static IServiceCollection AddVerification(this IServiceCollection services, string? connectionString)
        => services.AddFactoryDbContext<VerificationDbContext>(connectionString, VerificationDbContext.Schema);
}
